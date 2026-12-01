using Backend.Veteriner.Application.Clients.IntegrationEvents;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Clients.Commands.Update;

public sealed class UpdateClientCommandHandler : IRequestHandler<UpdateClientCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Client> _clientsRead;
    private readonly IRepository<Client> _clientsWrite;
    private readonly IClientIntegrationEventOutbox _eventOutbox;
    private readonly TimeProvider _timeProvider;
    private readonly IClientContext _clientContext;

    public UpdateClientCommandHandler(
        ITenantContext tenantContext,
        IReadRepository<Tenant> tenants,
        IReadRepository<Client> clientsRead,
        IRepository<Client> clientsWrite,
        IClientIntegrationEventOutbox eventOutbox,
        TimeProvider timeProvider,
        IClientContext clientContext)
    {
        _tenantContext = tenantContext;
        _tenants = tenants;
        _clientsRead = clientsRead;
        _clientsWrite = clientsWrite;
        _eventOutbox = eventOutbox;
        _timeProvider = timeProvider;
        _clientContext = clientContext;
    }

    public async ValueTask<Result> Handle(UpdateClientCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null)
            return Result.Failure("Tenants.NotFound", "Tenant bulunamadı.");

        if (!tenant.IsActive)
            return Result.Failure(
                "Tenants.TenantInactive",
                "Pasif kiracı için müşteri güncellenemez.");

        var client = await _clientsRead.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, request.Id), ct);
        if (client is null)
            return Result.Failure("Clients.NotFound", "Müşteri bulunamadı.");

        if (client.IsWalkIn)
            return Result.Failure("Clients.WalkInReadOnly", "Peşin müşteri sistem kaydıdır; düzenlenemez.");

        var notDeleted = client.EnsureNotDeleted();
        if (!notDeleted.IsSuccess)
            return notDeleted;

        if (!ClientPhoneRule.IsSatisfiedOnUpdate(request.Phone, client.Phone))
            return Result.Failure(ClientPhoneRule.RequiredCode, ClientPhoneRule.RequiredMessage);

        var emailNorm = Client.NormalizeEmailForStorage(request.Email);
        string? phoneNorm = null;
        if (!string.IsNullOrWhiteSpace(request.Phone))
            TurkishMobilePhone.TryNormalize(request.Phone, out phoneNorm);

        const string duplicateMessage =
            "Bu kiracı altında aynı ad ve e-posta veya aynı ad ve telefon ile kayıtlı bir müşteri zaten var.";

        var fullNameKey = Client.NormalizeFullNameForDuplicateCheck(request.FullName);

        if (!string.IsNullOrEmpty(emailNorm))
        {
            var dupByNameEmail = await _clientsRead.FirstOrDefaultAsync(
                new ClientByTenantNormalizedFullNameAndEmailSpec(tenantId, fullNameKey, emailNorm), ct);
            if (dupByNameEmail is not null && dupByNameEmail.Id != request.Id)
            {
                return Result.Failure(
                    "Clients.DuplicateClient",
                    duplicateMessage);
            }
        }

        if (!string.IsNullOrEmpty(phoneNorm))
        {
            var dupByNamePhone = await _clientsRead.FirstOrDefaultAsync(
                new ClientByTenantNormalizedFullNameAndPhoneSpec(tenantId, fullNameKey, phoneNorm), ct);
            if (dupByNamePhone is not null && dupByNamePhone.Id != request.Id)
            {
                return Result.Failure(
                    "Clients.DuplicateClient",
                    duplicateMessage);
            }
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var preferences = client.ApplyContactPreferences(request.PreferredContactChannel, request.RemindersOptedOut);
        if (!preferences.IsSuccess)
            return preferences;

        if (request.InvoicingIdentity is { } invoicing)
        {
            var applied = invoicing.ApplyTo(client, utcNow);
            if (!applied.IsSuccess)
                return applied;
        }

        var notes = client.ApplyNotes(request.Notes);
        if (!notes.IsSuccess)
            return notes;

        if (request.WhatsAppRemindersAllowed is { } whatsAppAllowed)
            client.SetWhatsAppConsent(whatsAppAllowed, WhatsAppConsentSource.Staff, _clientContext.UserId, utcNow);

        client.UpdateDetails(request.FullName, request.Email, request.Phone, request.Address, utcNow);

        try
        {
            await _clientsWrite.UpdateAsync(client, ct);

            // Outbox emission aynı SaveChanges/transaction sınırında kalıcı olur (buffer interceptor ile drain edilir).
            await _eventOutbox.EnqueueAsync(
                ClientIntegrationEventTypes.Updated,
                new ClientUpdatedIntegrationEvent(
                    Guid.NewGuid(),
                    utcNow,
                    ClientProjectionSnapshotFactory.Create(client)),
                ct);

            await _clientsWrite.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Okuma ile yazma arasında kayıt değişti (ör. eşzamanlı KVKK rıza işareti; Clients.RowVersion).
            return Result.Failure(
                "Clients.ConcurrencyConflict",
                "Müşteri kaydı başka biri tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }

        return Result.Success();
    }
}

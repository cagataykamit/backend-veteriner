using Backend.Veteriner.Application.Clients.Contracts.Dtos;
using Backend.Veteriner.Application.Clients.IntegrationEvents;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;

namespace Backend.Veteriner.Application.Clients.Commands.Create;

public sealed class CreateClientCommandHandler : IRequestHandler<CreateClientCommand, Result<ClientCreatedDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<Client> _clientsRead;
    private readonly IRepository<Client> _clientsWrite;
    private readonly IClientIntegrationEventOutbox _eventOutbox;
    private readonly TimeProvider _timeProvider;
    private readonly IClientContext _clientContext;
    private readonly ITrialQuotaGuard _trialQuota;

    public CreateClientCommandHandler(
        ITenantContext tenantContext,
        IReadRepository<Tenant> tenants,
        IReadRepository<Client> clientsRead,
        IRepository<Client> clientsWrite,
        IClientIntegrationEventOutbox eventOutbox,
        TimeProvider timeProvider,
        ITrialQuotaGuard trialQuota,
        IClientContext clientContext)
    {
        _tenantContext = tenantContext;
        _tenants = tenants;
        _clientsRead = clientsRead;
        _clientsWrite = clientsWrite;
        _eventOutbox = eventOutbox;
        _timeProvider = timeProvider;
        _clientContext = clientContext;
        _trialQuota = trialQuota;
    }

    public async ValueTask<Result<ClientCreatedDto>> Handle(CreateClientCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ClientCreatedDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null)
            return Result<ClientCreatedDto>.Failure("Tenants.NotFound", "Tenant bulunamadı.");

        if (!tenant.IsActive)
            return Result<ClientCreatedDto>.Failure(
                "Tenants.TenantInactive",
                "Pasif kiracı için müşteri oluşturulamaz.");

        // Deneme kullanım kotası (TRIAL-006); hızlı kayıt da bu komuttan geçer. İçe aktarmanın açtığı kayıt kotaya bakmaz (kural TrialQuotaGuard).
        var quota = await _trialQuota.EnsureCanAddClientAsync(tenantId, ct, request.FromImport);
        if (!quota.IsSuccess)
            return Result<ClientCreatedDto>.Failure(quota.Error);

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
            if (dupByNameEmail is not null)
            {
                return Result<ClientCreatedDto>.Failure(
                    "Clients.DuplicateClient",
                    duplicateMessage);
            }
        }

        if (!string.IsNullOrEmpty(phoneNorm))
        {
            var dupByNamePhone = await _clientsRead.FirstOrDefaultAsync(
                new ClientByTenantNormalizedFullNameAndPhoneSpec(tenantId, fullNameKey, phoneNorm), ct);
            if (dupByNamePhone is not null)
            {
                return Result<ClientCreatedDto>.Failure(
                    "Clients.DuplicateClient",
                    duplicateMessage);
            }
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var client = new Client(tenantId, request.FullName, utcNow, request.Phone, request.Email, request.Address);
        var preferences = client.ApplyContactPreferences(request.PreferredContactChannel, request.RemindersOptedOut);
        if (!preferences.IsSuccess)
            return Result<ClientCreatedDto>.Failure(preferences.Error);

        if (request.InvoicingIdentity is { } invoicing)
        {
            var applied = invoicing.ApplyTo(client, utcNow);
            if (!applied.IsSuccess)
                return Result<ClientCreatedDto>.Failure(applied.Error);
        }

        var notes = client.ApplyNotes(request.Notes);
        if (!notes.IsSuccess)
            return Result<ClientCreatedDto>.Failure(notes.Error);

        if (request.WhatsAppRemindersAllowed is { } whatsAppAllowed)
            client.SetWhatsAppConsent(whatsAppAllowed, WhatsAppConsentSource.Staff, _clientContext.UserId, utcNow);

        await _clientsWrite.AddAsync(client, ct);

        // Outbox emission aynı SaveChanges/transaction sınırında kalıcı olur (buffer interceptor ile drain edilir).
        await _eventOutbox.EnqueueAsync(
            ClientIntegrationEventTypes.Created,
            new ClientCreatedIntegrationEvent(
                Guid.NewGuid(),
                utcNow,
                ClientProjectionSnapshotFactory.Create(client)),
            ct);

        await _clientsWrite.SaveChangesAsync(ct);

        var dto = new ClientCreatedDto(client.Id, client.TenantId, client.FullName, client.Email, client.Phone);
        return Result<ClientCreatedDto>.Success(dto);
    }
}

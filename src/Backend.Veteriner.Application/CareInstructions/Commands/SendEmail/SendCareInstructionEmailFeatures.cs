using System.Text;
using Backend.Veteriner.Application.CareInstructions.Specs;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.CareInstructions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.CareInstructions.Commands.SendEmail;

/// <summary>
/// POST /api/v1/care-instructions/{id}/send-email: bakım/taburcu talimatını hasta sahibinin kayıtlı e-postasına gönderir (süreç
/// denetimi bulgu 41). İşlemsel iletidir (hatırlatma tercihine bakılmaz); e-posta talimatın gönderim iziyle aynı commit'te outbox'a
/// yazılır. Alıcı adresi kayıtta ve denetimde tutulmaz.
/// </summary>
public sealed record SendCareInstructionEmailCommand(Guid Id) : IRequest<Result<CareInstructionEmailResultDto>>, IAuditableRequest
{
    public string AuditAction => "CareInstruction.SendEmail";
    public string? AuditTarget => $"CareInstructionId={Id}";
}

/// <param name="MaskedEmail">Gönderilen adresin maskeli hâli (ör. <c>a***@example.com</c>); panel bildirimi için.</param>
public sealed record CareInstructionEmailResultDto(DateTime SentAtUtc, string MaskedEmail);

public sealed class SendCareInstructionEmailCommandHandler
    : IRequestHandler<SendCareInstructionEmailCommand, Result<CareInstructionEmailResultDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IRepository<CareInstruction> _instructions;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IEmailSender _email;
    private readonly TimeProvider _timeProvider;

    public SendCareInstructionEmailCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicReadScopeResolver scope,
        IRepository<CareInstruction> instructions,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IReadRepository<Clinic> clinics,
        IEmailSender email,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _scope = scope;
        _instructions = instructions;
        _pets = pets;
        _clients = clients;
        _clinics = clinics;
        _email = email;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<CareInstructionEmailResultDto>> Handle(SendCareInstructionEmailCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<CareInstructionEmailResultDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");
        if (_clientContext.UserId is not { } userId)
            return Result<CareInstructionEmailResultDto>.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");

        var instruction = await _instructions.FirstOrDefaultAsync(new CareInstructionByIdSpec(tenantId, request.Id), ct);
        if (instruction is null || !(await _scope.ResolveAsync(tenantId, instruction.ClinicId, ct)).IsSuccess)
            return Result<CareInstructionEmailResultDto>.Failure("CareInstructions.NotFound", "Bakım talimatı bulunamadı.");

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, instruction.PetId), ct);
        var client = pet is null ? null : await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, pet.ClientId), ct);
        if (pet is null || client is null)
            return Result<CareInstructionEmailResultDto>.Failure("CareInstructions.NotFound", "Bakım talimatının hastası bulunamadı.");
        var deleted = client.EnsureNotDeleted();
        if (!deleted.IsSuccess)
            return Result<CareInstructionEmailResultDto>.Failure(deleted.Error);
        if (string.IsNullOrWhiteSpace(client.Email))
        {
            return Result<CareInstructionEmailResultDto>.Failure(
                "CareInstructions.ClientEmailMissing", "Müşterinin kayıtlı e-postası yok; önce müşteri kartına e-posta ekleyin ya da talimatı yazdırın.");
        }

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, instruction.ClinicId), ct);
        var message = CareInstructionEmails.Compose(clinic?.Name ?? string.Empty, clinic?.Phone, pet.Name, instruction.Text);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        instruction.MarkEmailed(userId, utcNow);
        await _email.SendAsync(client.Email, message.Subject, message.Body, ct);

        try
        {
            await _instructions.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<CareInstructionEmailResultDto>.Failure("CareInstructions.ConcurrencyConflict", "Talimat bu sırada değişti; yeniden açıp tekrar deneyin.");
        }

        return Result<CareInstructionEmailResultDto>.Success(new CareInstructionEmailResultDto(utcNow, CareInstructionEmails.Mask(client.Email)));
    }
}

/// <summary>Bakım talimatı e-postası (bulgu 41): klinik adı ve telefonu, hayvan adı, talimat metni.</summary>
public static class CareInstructionEmails
{
    public sealed record Message(string Subject, string Body);

    public static Message Compose(string clinicName, string? clinicPhone, string petName, string text)
    {
        var body = new StringBuilder()
            .AppendLine("Merhaba,")
            .AppendLine()
            .AppendLine($"{clinicName} ekibi {petName} için bakım talimatını gönderdi:")
            .AppendLine()
            .AppendLine(text.Trim())
            .AppendLine();
        if (!string.IsNullOrWhiteSpace(clinicPhone))
            body.AppendLine($"Sorunuz olursa kliniği arayabilirsiniz: {clinicPhone}").AppendLine();
        body.AppendLine(clinicName);
        return new Message($"{clinicName}: {petName} için bakım talimatı", body.ToString());
    }

    public static string Mask(string email)
    {
        var at = email.IndexOf('@');
        return at <= 1 ? $"***{email[Math.Max(at, 0)..]}" : $"{email[0]}***{email[at..]}";
    }
}

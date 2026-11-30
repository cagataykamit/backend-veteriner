using System.Globalization;
using Backend.Veteriner.Application.Appointments.Access;
using Backend.Veteriner.Application.Appointments.Specs;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Appointments.Commands.NotifyCancellation;

public sealed class NotifyAppointmentCancellationCommandHandler : IRequestHandler<NotifyAppointmentCancellationCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IRepository<Appointment> _appointments;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IEmailSender _email;

    public NotifyAppointmentCancellationCommandHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IRepository<Appointment> appointments,
        IReadRepository<Pet> pets,
        IReadRepository<Client> clients,
        IReadRepository<Clinic> clinics,
        IEmailSender email)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _appointments = appointments;
        _pets = pets;
        _clients = clients;
        _clinics = clinics;
        _email = email;
    }

    public async ValueTask<Result> Handle(NotifyAppointmentCancellationCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var appointment = await _appointments.FirstOrDefaultAsync(new AppointmentByIdSpec(tenantId, request.AppointmentId), ct);
        if (appointment is null || (_clinicContext.ClinicId is { } clinicId && appointment.ClinicId != clinicId))
            return Result.Failure("Appointments.NotFound", "Randevu bulunamadı veya kiracıya ait değil.");

        var clinicAccess = await AppointmentClinicWriteScope.EnsureWriteAccessAsync(_clinicScopeResolver, tenantId, appointment.ClinicId, ct);
        if (!clinicAccess.IsSuccess)
            return clinicAccess;

        if (appointment.Status != AppointmentStatus.Cancelled)
            return Result.Failure("Appointments.NotCancelled", "Yalnız iptal edilmiş randevu sahibine bildirilebilir.");

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, appointment.PetId), ct);
        var client = pet is null ? null : await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, pet.ClientId), ct);
        if (client is null || string.IsNullOrWhiteSpace(client.Email))
            return Result.Failure("Appointments.OwnerEmailMissing", "Müşterinin e-posta adresi yok; iptali telefonla bildirin.");

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, appointment.ClinicId), ct);
        var body = AppointmentCancellationEmail.Body(
            client.FullName,
            pet!.Name,
            clinic?.Name ?? string.Empty,
            OperationDayBounds.ToLocal(appointment.ScheduledAtUtc).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
            clinic?.Phone);

        await _email.SendAsync(client.Email.Trim(), AppointmentCancellationEmail.Subject, body, ct);
        await _appointments.SaveChangesAsync(ct); // tamponu (outbox) yazar
        return Result.Success();
    }
}

/// <summary>Randevu iptal bildirimi metni. Hizmet bilgilendirmesidir, tanıtım içermez; iç iptal gerekçesi yazılmaz.</summary>
public static class AppointmentCancellationEmail
{
    public const string Subject = "Randevunuz iptal edildi";

    public static string Body(string recipientName, string petName, string clinicName, string whenText, string? clinicPhone)
    {
        var contact = string.IsNullOrWhiteSpace(clinicPhone)
            ? "Yeni bir randevu için kliniğimizle iletişime geçebilirsiniz."
            : $"Yeni bir randevu için kliniğimizi arayabilirsiniz: {clinicPhone.Trim()}";

        return $"Sayın {recipientName},\n" +
               $"{petName} için {whenText} tarihindeki randevunuz iptal edildi.\n\n" +
               $"{contact}\n\n" +
               clinicName;
    }
}

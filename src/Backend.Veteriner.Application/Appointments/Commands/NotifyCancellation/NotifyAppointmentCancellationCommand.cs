using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Appointments.Commands.NotifyCancellation;

/// <summary>
/// İptal edilmiş randevuyu hasta sahibine e-postayla bildirir (süreç denetimi 68). Yalnız <c>Cancelled</c> randevuda; müşterinin
/// e-postası yoksa 400 <c>Appointments.OwnerEmailMissing</c>. Hizmet bilgilendirmesidir; hatırlatma tercihinden bağımsız gider.
/// </summary>
public sealed record NotifyAppointmentCancellationCommand(Guid AppointmentId) : IRequest<Result>, IAuditableRequest
{
    public string AuditAction => "Appointment.CancellationNotice";
    public string? AuditTarget => $"AppointmentId={AppointmentId}";
}

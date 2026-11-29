using Ardalis.Specification;
using Backend.Veteriner.Domain.Appointments;

namespace Backend.Veteriner.Application.Appointments.Specs;

/// <summary>
/// Hastanın klinikteki gelişi beklenen randevuları (planlı ya da gelmedi işaretli), verilen aralıkta. Randevusuz geliş hastanın
/// bugünkü randevusunu bununla tanır; geliş randevuya bağlanır ve gelmedi işareti kalkar. İzlenir: işaret geliş kaydıyla aynı
/// SaveChanges'te kaldırılır.
/// </summary>
public sealed class AppointmentsAwaitingArrivalForPetSpec : Specification<Appointment>
{
    public AppointmentsAwaitingArrivalForPetSpec(Guid tenantId, Guid clinicId, Guid petId, DateTime fromUtc, DateTime toUtc)
    {
        Query.Where(a =>
            a.TenantId == tenantId
            && a.ClinicId == clinicId
            && a.PetId == petId
            && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.NoShow)
            && a.ScheduledAtUtc >= fromUtc
            && a.ScheduledAtUtc < toUtc);
    }
}

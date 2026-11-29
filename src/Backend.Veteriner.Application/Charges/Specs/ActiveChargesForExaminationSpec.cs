using Ardalis.Specification;
using Backend.Veteriner.Domain.Charges;

namespace Backend.Veteriner.Application.Charges.Specs;

/// <summary>Muayeneye bağlı iptal edilmemiş ücretler (sayım için); kesinleştirme kontrolünün "ücret yazıldı mı" sorusu (ADR-055 K4).</summary>
public sealed class ActiveChargesForExaminationSpec : Specification<Charge>
{
    public ActiveChargesForExaminationSpec(Guid tenantId, Guid? clinicId, Guid examinationId)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && c.ExaminationId == examinationId && c.VoidedAtUtc == null);
        if (clinicId.HasValue)
            Query.Where(c => c.ClinicId == clinicId.Value);
    }
}

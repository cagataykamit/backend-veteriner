using Ardalis.Specification;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Application.Common.Specifications;

namespace Backend.Veteriner.Application.Payments.Specs;

/// <summary>Müşterinin klinik kapsamındaki tüm (iptal edilmemiş) ödemeleri; hesap ekstresi (M4) için.</summary>
public sealed class PaymentsForClientStatementSpec : Specification<Payment>
{
    public PaymentsForClientStatementSpec(
        Guid tenantId,
        Guid clientId,
        Guid? clinicId,
        IReadOnlyCollection<Guid>? accessibleClinicIds)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && p.ClientId == clientId);
        Query.ApplyClinicScope(clinicId, accessibleClinicIds);
    }
}

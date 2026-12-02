using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Application.Tenants.Activation;

/// <summary>
/// Deneme kohortunun ham satırları (TRIAL-008): dönemde deneme başlatan her kiracı için abonelik + aktivasyon işaretleri. İç hesaplar
/// (tanıtım/test, <see cref="Tenant.IsInternal"/>) kohorta girmez. Hesap <see cref="TrialActivationMetricsCalculator"/>'da; okuyucu yalnız
/// veri getirir.
/// </summary>
public interface ITrialActivationMetricsReader
{
    /// <summary>`fromUtc ≤ TrialStartsAtUtc &lt; toUtc` olan, iç hesap olmayan kiracıların abonelikleri; aktivasyon kaydı yoksa alanlar <c>null</c>.</summary>
    Task<IReadOnlyList<TrialCohortRow>> ListCohortAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct);
}

/// <param name="FirstPaidCollectionAtUtc">İlk doğrulanmış tahsilat (<see cref="BillingCheckoutSession.IsVerifiedCollection"/>); yoksa ücretli
/// plana geçmemiş. Tahsilatı olmayan etkin abonelik (ör. tanıtım hesabı, kurucu kliniğin ücretsiz dönemi) dönüşüm sayılmaz.</param>
public sealed record TrialCohortRow(
    Guid TenantId,
    DateTime TrialStartsAtUtc,
    DateTime? FirstPaidCollectionAtUtc,
    DateTime? ExampleClinicLoadedAtUtc,
    DateTime? FirstActionAtUtc,
    ActivationSignalKind? FirstActionKind);

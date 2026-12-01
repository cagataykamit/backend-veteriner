using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Tenants;

/// <summary>Kiracı kapatma ve kalıcı silme hataları (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md).</summary>
public static class TenantClosureErrors
{
    public static readonly Error NotFound = new("Tenants.NotFound", "Klinik hesabı bulunamadı.");
    public static readonly Error Protected = new("Tenants.Protected", "Platform hesabı kapatılamaz ve silinemez.");
    public static readonly Error AlreadyClosed = new("Tenants.AlreadyClosed", "Hesap zaten kapalı.");
    public static readonly Error NotClosed = new("Tenants.NotClosed", "Hesap açık.");
    public static readonly Error ActorMissing = new("Tenants.AccessDenied", "İşlemi yapan platform yöneticisi belirlenemedi.");
    public static readonly Error ConfirmationMismatch =
        new("Tenants.ConfirmationMismatch", "Yazdığınız ad klinik hesabının adıyla aynı değil.");

    public static readonly Error DeletionRequestNotFound =
        new("Tenants.DeletionRequestNotFound", "Silme talebi bulunamadı.");
    public static readonly Error DeletionRequestNotPending =
        new("Tenants.DeletionRequestNotPending", "Talep onay beklemiyor.");
    public static readonly Error DeletionRequestNotApproved =
        new("Tenants.DeletionRequestNotApproved", "Talep onaylı değil ya da yedeği alınmadı.");
    public static readonly Error DeletionRequestClosed =
        new("Tenants.DeletionRequestClosed", "Talep zaten iptal edilmiş ya da tamamlanmış.");
    public static readonly Error DeletionSecondApproverRequired = new(
        "Tenants.DeletionSecondApproverRequired",
        "Talebi başka bir platform yöneticisi onaylamalı.");

    public static Error DeletionApprovalTooEarly(DateTime earliestAtUtc) => new(
        "Tenants.DeletionApprovalTooEarly",
        "Tek yönetici kendi talebini bekleme süresi dolunca onaylayabilir.",
        new Dictionary<string, object?> { ["earliestAtUtc"] = earliestAtUtc });

    public static Error DeletionBlocked(IReadOnlyList<TenantDeletionBlocker> blockers, DateTime? earliestRequestAtUtc) => new(
        "Tenants.DeletionBlocked",
        "Kalıcı silme koşulları sağlanmıyor.",
        new Dictionary<string, object?>
        {
            ["blockers"] = blockers.Select(b => b.ToString()).ToArray(),
            ["earliestRequestAtUtc"] = earliestRequestAtUtc,
        });
}

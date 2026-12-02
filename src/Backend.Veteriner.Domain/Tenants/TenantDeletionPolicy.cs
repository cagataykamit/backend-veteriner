using System.Text;

namespace Backend.Veteriner.Domain.Tenants;

/// <summary>Kalıcı silmeyi engelleyen koşul (sözleşme §5). Ad API'de metin olarak döner.</summary>
public enum TenantDeletionBlocker
{
    Protected,
    NotClosed,
    ClosedTooRecently,
    RecentActivity,
    RequestAlreadyOpen,
}

/// <summary>Onay engeli; yalnız onay bekleyen talepte anlamlıdır.</summary>
public enum TenantDeletionApprovalBlocker
{
    SecondApproverRequired,
    ApprovalTooEarly,
}

/// <summary>Silme koşullarının değerlendirildiği anlık durum; uygulama katmanı ve DbMigrator aynı biçimde doldurur.</summary>
public sealed record TenantDeletionFacts(
    string TenantName,
    DateTime? ClosedAtUtc,
    DateTime? LastActivityAtUtc,
    bool HasOpenRequest);

public sealed record TenantDeletionEligibility(IReadOnlyList<TenantDeletionBlocker> Blockers, DateTime? EarliestRequestAtUtc)
{
    public bool IsEligible => Blockers.Count == 0;
}

public sealed record TenantDeletionApprovalDecision(
    bool CanApprove,
    TenantDeletionApprovalBlocker? Blocker,
    TenantDeletionApprovalMode? Mode,
    DateTime? EarliestAtUtc);

/// <summary>
/// Kiracı kapatma ve kalıcı silme kuralları — tek yer (ADR-058 K1–K5): süreler, ad onayı, silme engelleri ve onay yolu.
/// Uygulama komutları talep ve onayda, DbMigrator <c>purge-tenant</c> yürütmede aynı yöntemleri çağırır.
/// </summary>
public static class TenantDeletionPolicy
{
    /// <summary>Kapanıştan sonra silme talebi açılabilmesi için geçmesi gereken gün (sözleşmedeki 30 günlük dışa aktarma süresi).</summary>
    public const int ClosedDaysBeforeDeletion = 30;

    /// <summary>Kapanış sayacının dolduğu an: silme talebi bu andan önce açılamaz (diğer engeller ayrıca değerlendirilir).</summary>
    public static DateTime EarliestRequestAt(DateTime closedAtUtc) => closedAtUtc.AddDays(ClosedDaysBeforeDeletion);

    /// <summary>Bu kadar gün içinde personel etkinliği varsa talep açılamaz, onaylanamaz ve yürütülemez.</summary>
    public const int InactivityDays = 30;

    /// <summary>Tek platform yöneticisi varsa kendi talebini ancak bu kadar gün sonra onaylayabilir (K4).</summary>
    public const int SoleAdminWaitDays = 7;

    /// <summary>Onay bu kadar gün geçerlidir; sonra talep yürütülemez, yenisi açılır.</summary>
    public const int ApprovalValidDays = 30;

    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;

    /// <summary>
    /// Yazılan ad kiracı adıyla birebir aynı mı: baş/son boşluk ve Unicode birleşik/ayrık yazım (NFC/NFD) fark sayılmaz; büyük-küçük
    /// harf ve Türkçe karakter sayılır.
    /// </summary>
    public static bool NameConfirmed(string? tenantName, string? confirmation)
    {
        if (string.IsNullOrWhiteSpace(tenantName) || string.IsNullOrWhiteSpace(confirmation))
            return false;

        return string.Equals(
            tenantName.Trim().Normalize(NormalizationForm.FormC),
            confirmation.Trim().Normalize(NormalizationForm.FormC),
            StringComparison.Ordinal);
    }

    public static string NormalizeReason(string reason)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length < MinReasonLength || trimmed.Length > MaxReasonLength)
            throw new ArgumentException($"Neden {MinReasonLength}-{MaxReasonLength} karakter olmalıdır.", nameof(reason));
        return trimmed;
    }

    /// <summary>Kalıcı silme talebi açılabilir mi; sağlanmayan bütün koşullar birlikte döner.</summary>
    public static TenantDeletionEligibility Evaluate(TenantDeletionFacts facts, DateTime nowUtc)
    {
        var blockers = new List<TenantDeletionBlocker>();
        DateTime? earliest = null;

        if (Tenant.IsReservedName(facts.TenantName))
            blockers.Add(TenantDeletionBlocker.Protected);

        if (facts.ClosedAtUtc is not { } closedAt)
            blockers.Add(TenantDeletionBlocker.NotClosed);
        else if (nowUtc < EarliestRequestAt(closedAt))
        {
            blockers.Add(TenantDeletionBlocker.ClosedTooRecently);
            earliest = EarliestRequestAt(closedAt);
        }

        if (facts.LastActivityAtUtc is { } lastActivity && lastActivity > nowUtc.AddDays(-InactivityDays))
            blockers.Add(TenantDeletionBlocker.RecentActivity);

        if (facts.HasOpenRequest)
            blockers.Add(TenantDeletionBlocker.RequestAlreadyOpen);

        return new TenantDeletionEligibility(blockers, earliest);
    }

    /// <summary>
    /// Onay yolu (K4): talep edenden farklı platform yöneticisi her zaman onaylar; talep eden yalnız sistemde tek etkin platform
    /// yöneticisiyse ve talepten <see cref="SoleAdminWaitDays"/> gün geçtiyse onaylar.
    /// </summary>
    public static TenantDeletionApprovalDecision DecideApproval(
        Guid requestedByUserId, DateTime requestedAtUtc, Guid approverUserId, int activePlatformAdminCount, DateTime nowUtc)
    {
        if (approverUserId != requestedByUserId)
            return new(true, null, TenantDeletionApprovalMode.SecondAdmin, null);

        if (activePlatformAdminCount > 1)
            return new(false, TenantDeletionApprovalBlocker.SecondApproverRequired, null, null);

        var earliest = requestedAtUtc.AddDays(SoleAdminWaitDays);
        return nowUtc >= earliest
            ? new(true, null, TenantDeletionApprovalMode.SoleAdminAfterWait, earliest)
            : new(false, TenantDeletionApprovalBlocker.ApprovalTooEarly, null, earliest);
    }

    public static DateTime ApprovalExpiresAtUtc(DateTime approvedAtUtc) => approvedAtUtc.AddDays(ApprovalValidDays);
}

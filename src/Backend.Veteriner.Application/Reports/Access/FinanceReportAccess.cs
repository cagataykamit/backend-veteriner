using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;

namespace Backend.Veteriner.Application.Reports.Access;

/// <summary>
/// Para raporları (gün sonu tahsilatı ve kasa sayımı, ödeme hareketleri, borç raporu, rapor merkezi ve performans raporlarındaki
/// para alanları) yalnız parayı yöneten kullanıcıya açıktır: ödeme alma (<see cref="PermissionCatalog.Payments.Create"/>) ya da kasa
/// (<see cref="PermissionCatalog.CashRegisters.Read"/>) yetkisi (süreç denetimi bulgu 64). Veri izinleri (<c>Payments.Read</c>,
/// <c>Charges.Read</c>) ayrıca aranır. Kural tek yer: API politikası <c>Reports_Finance</c> ve uygulama içi denetimler bunu kullanır.
/// Hekim (Veteriner) varsayılan olarak ikisini de almadığı için para raporlarını görmez; Bugün ve hasta kartındaki ücret/ödeme
/// özeti <c>Payments.Read</c> ile açık kalır.
/// </summary>
public static class FinanceReportAccess
{
    public static readonly IReadOnlyList<string> MoneyHandlingPermissions =
    [
        PermissionCatalog.Payments.Create,
        PermissionCatalog.CashRegisters.Read,
    ];

    public static bool IsAllowed(ICurrentUserPermissionChecker permissions)
        => MoneyHandlingPermissions.Any(permissions.HasPermission);

    /// <summary>Dönemin tahsilatı (performans kasa bölümü, gelir-gider raporundaki tahsilat): ödeme okuma ve para yetkisi.</summary>
    public static bool CanSeeCollections(ICurrentUserPermissionChecker permissions)
        => permissions.HasPermission(PermissionCatalog.Payments.Read) && IsAllowed(permissions);
}

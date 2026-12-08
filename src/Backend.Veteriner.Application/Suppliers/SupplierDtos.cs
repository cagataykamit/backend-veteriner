using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.Suppliers;

namespace Backend.Veteriner.Application.Suppliers;

/// <summary>Tedarikçi hesap satırının türü (M5). Alış borcumuzu artırır, ödeme azaltır.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SupplierStatementLineKind
{
    /// <summary>Alış: mal kabul ya da elle girilen alış faturası.</summary>
    Purchase = 0,

    /// <summary>Tedarikçiye ödeme (tedarikçi seçilmiş gider).</summary>
    Payment = 1,
}

/// <summary>
/// Tedarikçi kartı ve liste satırı (docs/SUPPLIERS_API_CONTRACT.md). Bakiye alanları okuma kapsamındaki kliniklerin hareketlerinden,
/// bugünkü durumdur. <see cref="Balance"/> artı ise tedarikçiye borcumuz vardır.
/// </summary>
public sealed record SupplierDto(
    Guid Id,
    string Name,
    string? TaxIdentity,
    string? Phone,
    string? Email,
    string? Address,
    string? Notes,
    bool IsActive,
    DateTime CreatedAtUtc,
    string Currency,
    decimal Balance,
    decimal OverdueAmount,
    DateOnly? OldestOverdueDueDate,
    DateOnly? NextDueDate,
    DateOnly? LastMovementDate);

/// <summary>Sayfalı tedarikçi listesi; toplamlar filtreye uyan tüm tedarikçilerin (sayfadan bağımsız).</summary>
public sealed record SupplierListDto(
    IReadOnlyList<SupplierDto> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    decimal TotalBalance,
    decimal TotalOverdueAmount);

/// <summary>Alış (tedarikçi borcu) kaydı. <see cref="OpenAmount"/> bugünkü ödenmemiş kısımdır (ödemeler en eski alıştan kapatır).</summary>
public sealed record SupplierBillDto(
    Guid Id,
    Guid SupplierId,
    Guid ClinicId,
    DateOnly BillDate,
    DateOnly? DueDate,
    decimal Amount,
    string Currency,
    string? DocumentNumber,
    string? Description,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] SupplierBillSource Source,
    decimal OpenAmount,
    Guid CreatedByUserId,
    string? CreatedByName,
    DateTime CreatedAtUtc,
    bool IsVoided,
    DateTime? VoidedAtUtc,
    string? VoidReason);

/// <summary>
/// GET /suppliers/{id}/statement (M5). Tarih aralığındaki alış ve ödeme satırları, yürüyen bakiye ile. Bakiye artı ise tedarikçiye
/// borcumuz, eksi ise alacağımız vardır. Açılış bakiyesi <see cref="From"/> gününden önceki tüm hareketlerdir.
/// </summary>
public sealed record SupplierStatementDto(
    Guid SupplierId,
    string SupplierName,
    string? TaxIdentity,
    Guid? ClinicId,
    string Currency,
    DateOnly? From,
    DateOnly To,
    decimal OpeningBalance,
    decimal PurchaseTotal,
    decimal PaymentTotal,
    decimal ClosingBalance,
    IReadOnlyList<SupplierStatementLineDto> Lines);

/// <param name="ReferenceId">Alışta alış kimliği, ödemede gider kimliği.</param>
/// <param name="Date">Alış ya da ödeme günü (İstanbul).</param>
/// <param name="DueDate">Yalnız alışta; vadesizse null.</param>
/// <param name="PurchaseAmount">Alış tutarı; ödemede 0.</param>
/// <param name="PaymentAmount">Ödeme tutarı; alışta 0.</param>
/// <param name="Balance">Bu satırdan sonraki yürüyen bakiye.</param>
/// <param name="OpenAmount">Yalnız alışta: bugünkü ödenmemiş kısmı (dönemden bağımsız).</param>
public sealed record SupplierStatementLineDto(
    Guid ReferenceId,
    SupplierStatementLineKind Kind,
    DateOnly Date,
    string Description,
    string? DocumentNumber,
    DateOnly? DueDate,
    decimal PurchaseAmount,
    decimal PaymentAmount,
    decimal Balance,
    decimal? OpenAmount);

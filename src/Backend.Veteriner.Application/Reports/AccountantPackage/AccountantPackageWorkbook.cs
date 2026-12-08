using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Application.Reports.IncomeExpense;
using Backend.Veteriner.Application.Reports.Payments;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Domain.EDocuments;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Shared;
using ClosedXML.Excel;

namespace Backend.Veteriner.Application.Reports.AccountantPackage;

/// <summary>Özet sayfası satırı; tutar işaretli (iptal ve iade eksi), adet yoksa boş.</summary>
internal sealed record AccountantSummaryRow(string Section, string Item, int? Count, decimal? Amount);

/// <summary>Belge satırının bir KDV oranına düşen matrahı ve KDV'si.</summary>
internal sealed record AccountantVatPart(decimal Rate, decimal NetAmount, decimal VatAmount);

/// <summary>e-Belgeler sayfası satırı; tutarlar <see cref="EDocumentAmounts"/> ile (belgeye gönderilen matrah).</summary>
internal sealed record AccountantEDocumentRow(
    DateTime IssuedAtUtc,
    string? DocumentNumber,
    string? Ettn,
    EDocumentType Type,
    EDocumentStatus Status,
    DateTime? ClosedAtUtc,
    string BuyerName,
    EDocumentBuyerKind BuyerKind,
    string? BuyerIdentityMasked,
    IReadOnlyList<AccountantVatPart> VatParts,
    decimal WithholdingAmount,
    decimal TotalAmount)
{
    public decimal NetAmount => VatParts.Sum(p => p.NetAmount);
    public decimal VatAmount => VatParts.Sum(p => p.VatAmount);

    /// <summary>Geçerli belge: kesildi, iptali istendi ya da iptali reddedildi. İptal edilen ve alıcının reddettiği geçersizdir.</summary>
    public bool IsValid => Status is EDocumentStatus.Issued or EDocumentStatus.CancelRequested or EDocumentStatus.CancelRejected;

    public static AccountantEDocumentRow From(EDocument d)
    {
        var parts = d.Lines
            .Select(l => (l.VatRate, Net: EDocumentAmounts.NetLineAmount(l.GrossAmount, l.VatRate, d.WithholdingRate)))
            .GroupBy(l => l.VatRate)
            .OrderBy(g => g.Key)
            .Select(g => new AccountantVatPart(g.Key, g.Sum(l => l.Net), g.Sum(l => EDocumentAmounts.TaxAmount(l.Net, g.Key))))
            .ToList();
        var withholding = d.WithholdingRate is { } rate
            ? d.Lines.Sum(l => EDocumentAmounts.TaxAmount(EDocumentAmounts.NetLineAmount(l.GrossAmount, l.VatRate, rate), rate))
            : 0m;
        return new AccountantEDocumentRow(
            d.IssuedAtUtc!.Value, d.DocumentNumber, d.DocumentUuid, d.Type, d.Status,
            d.Status == EDocumentStatus.RejectedByBuyer ? d.BuyerRejectedAtUtc : d.CancelledAtUtc,
            d.Buyer.Name, d.Buyer.Kind, TurkishTaxIdentity.Mask(d.Buyer.IdentityNumber), parts, withholding, d.TotalAmount);
    }
}

/// <summary>Tahsilatlar sayfası satırı; <c>Amount</c> işaretli (tahsilat artı, iptal ve kredi iadesi eksi).</summary>
internal sealed record AccountantCollectionRow(
    DateTime AtUtc,
    DailyTransactionKind Kind,
    string ClientName,
    PaymentMethod Method,
    string? Account,
    decimal Amount,
    bool IsDirectSale,
    string? PerformedBy,
    string? Reason)
{
    /// <summary>Kasa özetiyle aynı kural: tahsilat tahsil edene, iptal ve iade işlemi yapana yazılır.</summary>
    public static AccountantCollectionRow From(CashEventRow e, string? account)
    {
        var kind = e.IsCreditRefund ? DailyTransactionKind.CreditRefund : e.Voided ? DailyTransactionKind.PaymentVoid : DailyTransactionKind.Payment;
        var outflow = kind != DailyTransactionKind.Payment;
        return new AccountantCollectionRow(
            e.OccurredAtUtc, kind, e.ClientName, e.PaymentMethod, account, outflow ? -e.Amount : e.Amount, e.IsDirectSale,
            outflow ? e.PerformedByName : e.CollectedByName, e.Reason);
    }
}

/// <summary>Hesabın devreden ve dönem toplamları (Özet'teki kasa ve banka bölümü).</summary>
internal sealed record AccountantAccountTotals(string Name, decimal OpeningBalance, CashRegisterTotalsDto Period);

/// <summary>Kasa özeti ve hareket satırları birlikte (aynı olaylardan).</summary>
internal sealed record AccountantCollections(CashSummaryReportDto Summary, IReadOnlyList<AccountantCollectionRow> Rows);

/// <summary>Kasa hareketleri raporu ve hesap başına toplamlar.</summary>
internal sealed record AccountantCash(CashRegisterReportDto Report, IReadOnlyList<AccountantAccountTotals> Accounts);

/// <summary>Tedarikçiler sayfası satırı (M5): devreden borç, dönem alışı ve ödemesi, dönem sonu borcu (artı borcumuz).</summary>
internal sealed record AccountantSupplierRow(
    string Name,
    string? TaxIdentity,
    decimal OpeningBalance,
    decimal PurchaseAmount,
    int PurchaseCount,
    decimal PaymentAmount,
    int PaymentCount,
    decimal ClosingBalance);

/// <summary>Dökümün verisi; bir bölüm <c>null</c> ise kullanıcının o bölümü okuma izni yoktur (sayfa eklenmez).</summary>
internal sealed record AccountantPackageData(
    string ClinicName,
    DateOnly From,
    DateOnly To,
    DateTime GeneratedAtUtc,
    IReadOnlyList<AccountantEDocumentRow>? EDocuments,
    AccountantCollections? Collections,
    IReadOnlyList<ExpenseDto>? Expenses,
    AccountantCash? Cash,
    IReadOnlyList<AccountantSupplierRow>? Suppliers = null);

/// <summary>
/// Muhasebeci dökümü (M6) çalışma kitabı: Özet + bölüm sayfaları. Sütunların tek tanımı burada; kasa sayfası kasa hareketleri raporunun
/// sütunlarıdır. Resmî defter değildir (Özet başlığında yazar).
/// </summary>
internal static class AccountantPackageWorkbook
{
    public const string SummarySheet = "Özet";
    public const string EDocumentsSheet = "e-Belgeler";
    public const string CollectionsSheet = "Tahsilatlar";
    public const string ExpensesSheet = "Giderler";
    public const string CashSheet = "Kasa ve Banka";
    public const string SuppliersSheet = "Tedarikçiler";

    public const string NoPermission = "Yetkiniz olmadığı için dökümde yok";

    private static readonly IReadOnlyList<RegisterColumn<AccountantSummaryRow>> SummaryColumns =
    [
        RegisterColumn<AccountantSummaryRow>.Text(null, "Bölüm", r => r.Section),
        RegisterColumn<AccountantSummaryRow>.Text(null, "Kalem", r => r.Item),
        RegisterColumn<AccountantSummaryRow>.Number(null, "Adet", r => r.Count),
        RegisterColumn<AccountantSummaryRow>.Money(null, "Tutar", r => r.Amount),
    ];

    private static readonly IReadOnlyList<RegisterColumn<AccountantEDocumentRow>> EDocumentColumns =
    [
        RegisterColumn<AccountantEDocumentRow>.Time(null, "Belge Tarihi", r => r.IssuedAtUtc),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "Belge No", r => r.DocumentNumber),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "ETTN", r => r.Ettn),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "Tür", r => TypeLabel(r.Type)),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "Durum", r => StatusLabel(r.Status)),
        RegisterColumn<AccountantEDocumentRow>.Time(null, "İptal / Red Tarihi", r => r.ClosedAtUtc),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "Alıcı", r => r.BuyerName),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "Alıcı Türü", r => r.BuyerKind == EDocumentBuyerKind.Corporate ? "Kurumsal" : "Bireysel"),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "VKN / TCKN", r => r.BuyerIdentityMasked),
        RegisterColumn<AccountantEDocumentRow>.Text(null, "KDV Oranı", r => string.Join(", ", r.VatParts.Select(p => RateLabel(p.Rate)))),
        RegisterColumn<AccountantEDocumentRow>.Money(null, "Matrah", r => r.NetAmount),
        RegisterColumn<AccountantEDocumentRow>.Money(null, "KDV", r => r.VatAmount),
        RegisterColumn<AccountantEDocumentRow>.Money(null, "Stopaj", r => r.WithholdingAmount == 0m ? null : r.WithholdingAmount),
        RegisterColumn<AccountantEDocumentRow>.Money(null, "Toplam", r => r.TotalAmount),
    ];

    private static readonly IReadOnlyList<RegisterColumn<AccountantCollectionRow>> CollectionColumns =
    [
        RegisterColumn<AccountantCollectionRow>.Time(null, "Tarih Saat", r => r.AtUtc),
        RegisterColumn<AccountantCollectionRow>.Text(null, "Hareket", r => DailyTransactionsReportColumns.KindLabel(r.Kind)),
        RegisterColumn<AccountantCollectionRow>.Text(null, "Müşteri", r => r.ClientName),
        RegisterColumn<AccountantCollectionRow>.Text(null, "Ödeme Yöntemi", r => PaymentMethodTurkishDisplay.ToLabel(r.Method)),
        RegisterColumn<AccountantCollectionRow>.Text(null, "Hesap", r => r.Account),
        RegisterColumn<AccountantCollectionRow>.Money(null, "Tutar", r => r.Amount),
        RegisterColumn<AccountantCollectionRow>.Text(null, "Kaynak", r => r.IsDirectSale ? "Doğrudan satış" : null),
        RegisterColumn<AccountantCollectionRow>.Text(null, "İşlemi Yapan", r => r.PerformedBy),
        RegisterColumn<AccountantCollectionRow>.Text(null, "Gerekçe", r => r.Reason),
    ];

    private static readonly IReadOnlyList<RegisterColumn<ExpenseDto>> ExpenseColumns =
    [
        RegisterColumn<ExpenseDto>.CalendarDate(null, "Tarih", r => r.ExpenseDate),
        RegisterColumn<ExpenseDto>.Text(null, "Tür", r => r.CategoryName),
        RegisterColumn<ExpenseDto>.Text(null, "Açıklama", r => r.Description),
        RegisterColumn<ExpenseDto>.Text(null, "Belge No", r => r.DocumentNumber),
        RegisterColumn<ExpenseDto>.Text(null, "Ödeme Yöntemi", r => PaymentMethodTurkishDisplay.ToLabel(r.Method)),
        RegisterColumn<ExpenseDto>.Text(null, "Hesap", r => r.CashRegisterName),
        RegisterColumn<ExpenseDto>.Money(null, "Tutar", r => r.Amount),
        RegisterColumn<ExpenseDto>.Number(null, "Belge Eki", r => r.FileCount == 0 ? null : r.FileCount),
        RegisterColumn<ExpenseDto>.Text(null, "Kaydeden", r => r.CreatedByName),
    ];

    private static readonly IReadOnlyList<RegisterColumn<AccountantSupplierRow>> SupplierColumns =
    [
        RegisterColumn<AccountantSupplierRow>.Text(null, "Tedarikçi", r => r.Name),
        RegisterColumn<AccountantSupplierRow>.Text(null, "VKN / TCKN", r => r.TaxIdentity),
        RegisterColumn<AccountantSupplierRow>.Money(null, "Devreden Borç", r => r.OpeningBalance),
        RegisterColumn<AccountantSupplierRow>.Money(null, "Dönem Alışı", r => r.PurchaseAmount),
        RegisterColumn<AccountantSupplierRow>.Money(null, "Dönem Ödemesi", r => r.PaymentAmount),
        RegisterColumn<AccountantSupplierRow>.Money(null, "Dönem Sonu Borç", r => r.ClosingBalance),
    ];

    public static string FileName(DateOnly from, DateOnly to) => $"muhasebeci-dokumu-{from:yyyyMMdd}-{to:yyyyMMdd}.xlsx";

    public static byte[] Write(AccountantPackageData data)
    {
        using var wb = new XLWorkbook();
        RegisterXlsxWriter.AddSheet(wb, SummarySheet, SummaryColumns, BuildSummary(data), Preamble(data));
        if (data.EDocuments is { } documents)
            RegisterXlsxWriter.AddSheet(wb, EDocumentsSheet, EDocumentColumns, documents);
        if (data.Collections is { } collections)
            RegisterXlsxWriter.AddSheet(wb, CollectionsSheet, CollectionColumns, collections.Rows);
        if (data.Expenses is { } expenses)
            RegisterXlsxWriter.AddSheet(wb, ExpensesSheet, ExpenseColumns, expenses);
        if (data.Suppliers is { Count: > 0 } suppliers)
            RegisterXlsxWriter.AddSheet(wb, SuppliersSheet, SupplierColumns, suppliers);
        if (data.Cash is { } cash)
        {
            RegisterXlsxWriter.AddSheet(
                wb, CashSheet, CashRegisterReportLoader.ExportSpec.Columns, CashRegisterReportLoader.ToExportRows(cash.Report));
        }

        return RegisterXlsxWriter.Save(wb);
    }

    public static IReadOnlyList<string> Preamble(AccountantPackageData data)
        =>
        [
            "Muhasebeci Dökümü",
            $"Klinik: {data.ClinicName}",
            $"Dönem: {data.From.ToString("dd.MM.yyyy", RegisterDisplay.Turkish)} – {data.To.ToString("dd.MM.yyyy", RegisterDisplay.Turkish)}",
            $"Hazırlanma: {OperationDayBounds.ToLocal(data.GeneratedAtUtc).ToString("dd.MM.yyyy HH:mm", RegisterDisplay.Turkish)}",
            "Bu dosya yönetim dökümüdür; resmî defter (yevmiye, mizan) yerine geçmez. e-Belgelerin resmî tutarı sağlayıcıdaki belgededir.",
        ];

    public static IReadOnlyList<AccountantSummaryRow> BuildSummary(AccountantPackageData data)
    {
        var rows = new List<AccountantSummaryRow>();
        AddEDocuments(rows, data.EDocuments);
        AddCollections(rows, data.Collections?.Summary);
        AddExpenses(rows, data.Expenses, data.From, data.To);
        AddSuppliers(rows, data.Suppliers);
        AddCash(rows, data.Cash?.Accounts);
        return rows;
    }

    private static void AddEDocuments(List<AccountantSummaryRow> rows, IReadOnlyList<AccountantEDocumentRow>? documents)
    {
        const string section = "e-Belgeler";
        if (documents is null)
        {
            rows.Add(new(section, NoPermission, null, null));
            return;
        }

        var valid = documents.Where(d => d.IsValid).ToList();
        rows.AddRange(valid
            .GroupBy(d => d.Type)
            .OrderBy(g => g.Key)
            .Select(g => new AccountantSummaryRow(section, TypeLabel(g.Key), g.Count(), g.Sum(d => d.TotalAmount))));
        rows.Add(new(section, "Geçerli belge toplamı", valid.Count, valid.Sum(d => d.TotalAmount)));

        foreach (var rate in valid.SelectMany(d => d.VatParts).GroupBy(p => p.Rate).OrderByDescending(g => g.Key))
        {
            rows.Add(new(section, $"Matrah (KDV {RateLabel(rate.Key)})", null, rate.Sum(p => p.NetAmount)));
            rows.Add(new(section, $"KDV {RateLabel(rate.Key)}", null, rate.Sum(p => p.VatAmount)));
        }

        var withholding = valid.Sum(d => d.WithholdingAmount);
        if (withholding != 0m)
            rows.Add(new(section, "Stopaj", null, withholding));

        var closed = documents.Where(d => !d.IsValid).ToList();
        if (closed.Count > 0)
            rows.Add(new(section, "İptal edilen / reddedilen (toplama girmez)", closed.Count, closed.Sum(d => d.TotalAmount)));
    }

    private static void AddCollections(List<AccountantSummaryRow> rows, CashSummaryReportDto? summary)
    {
        const string section = "Tahsilatlar";
        if (summary is null)
        {
            rows.Add(new(section, NoPermission, null, null));
            return;
        }

        rows.AddRange(summary.ByMethod.Select(m =>
            new AccountantSummaryRow(section, $"{PaymentMethodTurkishDisplay.ToLabel(m.PaymentMethod)} (net)", m.CollectedCount, m.NetAmount)));
        var t = summary.Totals;
        rows.Add(new(section, "Tahsilat", t.CollectedCount, t.CollectedAmount));
        rows.Add(new(section, "Tahsilat iptali", t.VoidedCount, -t.VoidedAmount));
        rows.Add(new(section, "Kredi iadesi", t.RefundedCreditCount, -t.RefundedCreditAmount));
        rows.Add(new(section, "Net tahsilat", null, t.NetAmount));
    }

    private static void AddExpenses(List<AccountantSummaryRow> rows, IReadOnlyList<ExpenseDto>? expenses, DateOnly from, DateOnly to)
    {
        const string section = "Giderler";
        if (expenses is null)
        {
            rows.Add(new(section, NoPermission, null, null));
            return;
        }

        // Gelir-gider raporuyla aynı hesap (türe ve yönteme göre).
        var period = IncomeExpenseLoader.Build(
            from, to, null,
            expenses.Select(e => new ExpenseReportRow(e.CategoryId, e.Method, e.Amount)).ToList(),
            expenses.DistinctBy(e => e.CategoryId).ToDictionary(e => e.CategoryId, e => e.CategoryName ?? "Bilinmiyor"));
        rows.AddRange(period.ByCategory.Select(c => new AccountantSummaryRow(section, c.Name, c.Count, c.Amount)));
        rows.AddRange(period.ByMethod.Select(m =>
            new AccountantSummaryRow(section, $"{PaymentMethodTurkishDisplay.ToLabel(m.Method)} ile ödenen", m.Count, m.Amount)));
        rows.Add(new(section, "Toplam gider", period.ExpenseCount, period.ExpenseAmount));
    }

    private static void AddSuppliers(List<AccountantSummaryRow> rows, IReadOnlyList<AccountantSupplierRow>? suppliers)
    {
        const string section = "Tedarikçiler";
        if (suppliers is null)
        {
            rows.Add(new(section, NoPermission, null, null));
            return;
        }

        // Tedarikçi cari kullanmayan klinikte bölüm yazılmaz (sayfa da eklenmez).
        if (suppliers.Count == 0)
            return;

        rows.Add(new(section, "Devreden borç", null, suppliers.Sum(s => s.OpeningBalance)));
        rows.Add(new(section, "Dönem alışı", suppliers.Sum(s => s.PurchaseCount), suppliers.Sum(s => s.PurchaseAmount)));
        rows.Add(new(section, "Dönem ödemesi (giderlerde de var)", suppliers.Sum(s => s.PaymentCount), suppliers.Sum(s => s.PaymentAmount)));
        rows.Add(new(section, "Dönem sonu borç", null, suppliers.Sum(s => s.ClosingBalance)));
    }

    private static void AddCash(List<AccountantSummaryRow> rows, IReadOnlyList<AccountantAccountTotals>? accounts)
    {
        const string section = "Kasa ve Banka";
        if (accounts is null)
        {
            rows.Add(new(section, NoPermission, null, null));
            return;
        }

        // Devreden, tahsilat ve dönem sonu her hesapta yazılır; giriş, çıkış ve aktarım yalnız hareket varsa (satır kalabalığı olmasın).
        foreach (var a in accounts)
        {
            var p = a.Period;
            rows.Add(new(section, $"{a.Name}: devreden", null, a.OpeningBalance));
            rows.Add(new(section, $"{a.Name}: tahsilat (net)", null, p.CashNetAmount));
            AddIfMoved(rows, section, $"{a.Name}: giriş", p.InAmount);
            AddIfMoved(rows, section, $"{a.Name}: çıkış", -p.OutAmount);
            AddIfMoved(rows, section, $"{a.Name}: aktarım (net)", p.TransferInAmount - p.TransferOutAmount);
            rows.Add(new(section, $"{a.Name}: dönem sonu", null, a.OpeningBalance + p.NetAmount));
        }

        static void AddIfMoved(List<AccountantSummaryRow> rows, string section, string item, decimal amount)
        {
            if (amount != 0m)
                rows.Add(new(section, item, null, amount));
        }
    }

    public static string TypeLabel(EDocumentType type) => type switch
    {
        EDocumentType.EInvoice => "e-Fatura",
        EDocumentType.EArchive => "e-Arşiv",
        EDocumentType.ESmm => "e-SMM",
        _ => type.ToString(),
    };

    public static string StatusLabel(EDocumentStatus status) => status switch
    {
        EDocumentStatus.Issued => "Geçerli",
        EDocumentStatus.CancelRequested => "İptal istendi",
        EDocumentStatus.CancelRejected => "Geçerli (iptal reddedildi)",
        EDocumentStatus.Cancelled => "İptal edildi",
        EDocumentStatus.RejectedByBuyer => "Alıcı reddetti",
        _ => status.ToString(),
    };

    private static string RateLabel(decimal rate) => "%" + rate.ToString("0.##", RegisterDisplay.Turkish);
}

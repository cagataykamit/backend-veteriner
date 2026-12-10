using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.Reports.AccountantPackage;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.EDocuments;
using Backend.Veteriner.Domain.Payments;
using AwesomeAssertions;
using ClosedXML.Excel;

namespace Backend.Veteriner.Application.Tests.Reports;

/// <summary>
/// M6 muhasebeci dökümü: e-belge matrah/KDV/stopaj, işaretli tahsilat, özet satırları (gelir-gider ve kasa özetiyle aynı hesap), izinsiz
/// bölüm, çok sayfalı çalışma kitabı ve başlık satırları.
/// </summary>
public sealed class AccountantPackageTests
{
    private static readonly DateOnly From = new(2026, 11, 1);
    private static readonly DateOnly To = new(2026, 11, 30);
    private static readonly DateTime At = new(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Rent = Guid.NewGuid();
    private static readonly Guid Power = Guid.NewGuid();

    [Fact]
    public void EDocument_Row_Should_Split_Net_And_Vat_By_Rate_And_Mask_Identity()
    {
        var row = AccountantEDocumentRow.From(Issued(EDocumentType.EArchive, null,
            Line(1_200m, 20m), Line(1_100m, 10m), Line(600m, 20m)));

        row.VatParts.Select(p => (p.Rate, p.NetAmount, p.VatAmount)).Should().Equal((10m, 1_000m, 100m), (20m, 1_500m, 300m));
        row.NetAmount.Should().Be(2_500m);
        row.VatAmount.Should().Be(400m);
        row.TotalAmount.Should().Be(2_900m);
        row.WithholdingAmount.Should().Be(0m);
        row.BuyerIdentityMasked.Should().NotContain("2345678", "VKN/TCKN panelle aynı maskelenir");
        row.IsValid.Should().BeTrue();
    }

    [Fact]
    public void EDocument_Row_Should_Compute_Withholding_On_Gross_For_Self_Employed_Receipt()
    {
        // Stopajlı e-SMM: ödenen = brüt × (1 + KDV − stopaj) → 1.000 brüt, 200 KDV, 200 stopaj.
        var row = AccountantEDocumentRow.From(Issued(EDocumentType.ESmm, 20m, Line(1_000m, 20m)));

        row.NetAmount.Should().Be(1_000m);
        row.VatAmount.Should().Be(200m);
        row.WithholdingAmount.Should().Be(200m);
    }

    [Fact]
    public void Summary_Should_Count_Only_Valid_Documents_And_List_Cancelled_Separately()
    {
        var valid = AccountantEDocumentRow.From(Issued(EDocumentType.EArchive, null, Line(1_200m, 20m)));
        var cancelled = Issued(EDocumentType.EArchive, null, Line(600m, 20m));
        cancelled.RequestCancel(Guid.NewGuid(), "Yanlış müşteri", At.AddHours(1)).IsSuccess.Should().BeTrue();
        cancelled.MarkCancelled(At.AddHours(2)).IsSuccess.Should().BeTrue();
        var cancelledRow = AccountantEDocumentRow.From(cancelled);
        cancelledRow.ClosedAtUtc.Should().Be(At.AddHours(2));

        var rows = AccountantPackageWorkbook.BuildSummary(Data(documents: [valid, cancelledRow]));

        rows.Should().ContainEquivalentOf(new AccountantSummaryRow("e-Belgeler", "e-Arşiv", 1, 1_200m));
        rows.Should().ContainEquivalentOf(new AccountantSummaryRow("e-Belgeler", "Matrah (KDV %20)", null, 1_000m));
        rows.Should().ContainEquivalentOf(new AccountantSummaryRow("e-Belgeler", "KDV %20", null, 200m));
        rows.Should().ContainEquivalentOf(new AccountantSummaryRow("e-Belgeler", "İptal edilen / reddedilen (toplama girmez)", 1, 600m));
    }

    [Fact]
    public void Collections_Should_Be_Signed_And_Summary_Should_Match_Cash_Summary()
    {
        var events = new List<CashEventRow>
        {
            Event(1_000m, PaymentMethod.Cash),
            Event(500m, PaymentMethod.Card),
            Event(200m, PaymentMethod.Cash, voided: true),
            Event(50m, PaymentMethod.Cash, refund: true),
        };
        var rows = events.Select(e => AccountantCollectionRow.From(e, "Ana kasa")).ToList();

        rows.Select(r => r.Amount).Should().Equal(1_000m, 500m, -200m, -50m);
        rows[2].Kind.Should().Be(DailyTransactionKind.PaymentVoid);
        rows[2].PerformedBy.Should().Be("İptal Eden", "iptal işlemi yapana yazılır (kasa özetiyle aynı)");
        rows[0].PerformedBy.Should().Be("Tahsil Eden");

        var summary = AccountantPackageWorkbook.BuildSummary(
            Data(collections: new AccountantCollections(CashSummaryBuilder.Build(From, To, events), rows)));

        summary.Should().ContainEquivalentOf(new AccountantSummaryRow("Tahsilatlar", "Nakit (net)", 1, 750m));
        summary.Should().ContainEquivalentOf(new AccountantSummaryRow("Tahsilatlar", "Tahsilat iptali", 1, -200m));
        summary.Should().ContainEquivalentOf(new AccountantSummaryRow("Tahsilatlar", "Net tahsilat", null, rows.Sum(r => r.Amount)));
    }

    [Fact]
    public void Expense_Summary_Should_Group_By_Category_And_Method()
    {
        var summary = AccountantPackageWorkbook.BuildSummary(Data(expenses:
        [
            Expense(Rent, "Kira", 1_000m, PaymentMethod.Transfer),
            Expense(Power, "Elektrik", 300m, PaymentMethod.Cash),
            Expense(Power, "Elektrik", 200m, PaymentMethod.Card),
        ]));

        var expenseRows = summary.Where(r => r.Section == "Giderler").ToList();
        expenseRows.Take(2).Select(r => (r.Item, r.Count, r.Amount)).Should().Equal(("Kira", 1, 1_000m), ("Elektrik", 2, 500m));
        expenseRows.Should().ContainEquivalentOf(new AccountantSummaryRow("Giderler", "Havale-EFT ile ödenen", 1, 1_000m));
        expenseRows.Last().Should().Be(new AccountantSummaryRow("Giderler", "Toplam gider", 3, 1_500m));
    }

    [Fact]
    public void Cash_Summary_Should_Always_Show_Opening_Collections_And_Closing_But_Movements_Only_When_Any()
    {
        var bank = CashRegisterTotalsDto.From(6_000m, [new CashMovementAmount(Domain.CashRegisters.CashMovementKind.Out, 2_500m)]);
        var summary = AccountantPackageWorkbook.BuildSummary(Data(cash: new AccountantCash(
            new CashRegisterReportDto(Guid.NewGuid(), null, null, From, To, "TRY", 0m, bank, 0m, []),
            [new AccountantAccountTotals("Ana kasa", 100m, CashRegisterTotalsDto.From(0m, [])), new AccountantAccountTotals("Banka", 1_000m, bank)])));

        summary.Where(r => r.Section == "Kasa ve Banka").Select(r => (r.Item, r.Amount ?? 0m)).Should().Equal(
            ("Ana kasa: devreden", 100m),
            ("Ana kasa: tahsilat (net)", 0m),
            ("Ana kasa: dönem sonu", 100m),
            ("Banka: devreden", 1_000m),
            ("Banka: tahsilat (net)", 6_000m),
            ("Banka: çıkış", -2_500m),
            ("Banka: dönem sonu", 4_500m));
    }

    [Fact]
    public void Section_Without_Permission_Should_Be_Marked_In_Summary_And_Have_No_Sheet()
    {
        var data = Data(expenses: [Expense(Rent, "Kira", 100m, PaymentMethod.Cash)]);

        AccountantPackageWorkbook.BuildSummary(data).Where(r => r.Item == AccountantPackageWorkbook.NoPermission)
            .Select(r => r.Section).Should().Equal("e-Belgeler", "Tahsilatlar", "Tedarikçiler", "Kasa ve Banka");

        using var wb = new XLWorkbook(new MemoryStream(AccountantPackageWorkbook.Write(data)));
        wb.Worksheets.Select(w => w.Name).Should().Equal(AccountantPackageWorkbook.SummarySheet, AccountantPackageWorkbook.ExpensesSheet);
    }

    [Fact]
    public void Workbook_Should_Have_All_Sheets_Preamble_And_Header_Below_It()
    {
        var events = new List<CashEventRow> { Event(1_000m, PaymentMethod.Cash), Event(200m, PaymentMethod.Cash, voided: true) };
        var cashReport = new CashRegisterReportDto(
            Guid.NewGuid(), null, null, From, To, "TRY", 100m, CashRegisterTotalsDto.From(800m, []), 900m, []);
        var data = Data(
            documents: [AccountantEDocumentRow.From(Issued(EDocumentType.EInvoice, null, Line(1_200m, 20m)))],
            collections: new AccountantCollections(
                CashSummaryBuilder.Build(From, To, events), events.Select(e => AccountantCollectionRow.From(e, "Ana kasa")).ToList()),
            expenses: [Expense(Rent, "Kira", 1_000m, PaymentMethod.Transfer)],
            cash: new AccountantCash(cashReport, [new AccountantAccountTotals("Ana kasa", 100m, CashRegisterTotalsDto.From(800m, []))]));

        using var wb = new XLWorkbook(new MemoryStream(AccountantPackageWorkbook.Write(data)));

        wb.Worksheets.Select(w => w.Name).Should().Equal("Özet", "e-Belgeler", "Tahsilatlar", "Giderler", "Kasa ve Banka");
        var summary = wb.Worksheet("Özet");
        summary.Cell(1, 1).GetString().Should().Be("Muhasebeci Dökümü");
        summary.Cell(2, 1).GetString().Should().Be("Klinik: Patili Klinik");
        summary.Cell(3, 1).GetString().Should().Be("Dönem: 01.11.2026 – 30.11.2026");
        summary.Cell(5, 1).GetString().Should().Contain("resmî defter");
        summary.Cell(7, 1).GetString().Should().Be("Bölüm", "başlık bilgi satırları ve bir boş satırın altında");
        summary.SheetView.SplitRow.Should().Be(7);

        var collections = wb.Worksheet("Tahsilatlar");
        collections.Cell(1, 6).GetString().Should().Be("Tutar");
        collections.Cell(3, 6).GetValue<decimal>().Should().Be(-200m);

        var documents = wb.Worksheet("e-Belgeler");
        documents.Cell(2, 4).GetString().Should().Be("e-Fatura");
        documents.Cell(2, 11).GetValue<decimal>().Should().Be(1_000m);
        documents.Cell(2, 12).GetValue<decimal>().Should().Be(200m);

        wb.Worksheet("Kasa ve Banka").Cell(2, 4).GetString().Should().Be("Devreden bakiye");
        AccountantPackageWorkbook.FileName(From, To).Should().Be("muhasebeci-dokumu-20261101-20261130.xlsx");
    }

    private static AccountantPackageData Data(
        IReadOnlyList<AccountantEDocumentRow>? documents = null,
        AccountantCollections? collections = null,
        IReadOnlyList<ExpenseDto>? expenses = null,
        AccountantCash? cash = null)
        => new("Patili Klinik", From, To, At, documents, collections, expenses, cash);

    private static EDocumentLineDraft Line(decimal gross, decimal vat)
        => new(Guid.NewGuid(), "Muayene", 1m, null, gross, vat, ChargeLineKind.Service);

    private static EDocument Issued(EDocumentType type, decimal? withholding, params EDocumentLineDraft[] lines)
    {
        // Kurumsal alıcı: e-SMM'de stopaj yalnız kurumsal alıcıya uygulanır.
        var buyer = EDocumentBuyer.Corporate("Örnek Ltd.", "1234567890", "Kadıköy", null, null, null, null).Value!;
        var document = EDocument.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, type, EDocumentEnvironment.Live, "nilvera",
            Guid.NewGuid(), "hash", null, buyer, lines, withholding, Guid.NewGuid(), At).Value!;
        document.BeginSending(At).IsSuccess.Should().BeTrue();
        document.MarkIssued("doc-1", "VET2026000000001", "uuid-1", null, At).IsSuccess.Should().BeTrue();
        return document;
    }

    private static CashEventRow Event(decimal amount, PaymentMethod method, bool voided = false, bool refund = false)
        => new(voided, At, Guid.NewGuid(), At, Guid.NewGuid(), "Ayşe Yılmaz", amount, method, false,
            Guid.NewGuid(), "Tahsil Eden", Guid.NewGuid(), voided || refund ? "İptal Eden" : null, voided ? "Yanlış tutar" : null,
            IsCreditRefund: refund);

    private static ExpenseDto Expense(Guid categoryId, string category, decimal amount, PaymentMethod method)
        => new(Guid.NewGuid(), Guid.NewGuid(), From, categoryId, category, amount, "TRY", method, null, null, null, null, null, 0,
            Guid.NewGuid(), "Yönetici", At, false, null, null, null);
}

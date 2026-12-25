using System.Net;
using System.Net.Http.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.GoodsReceipts.Contracts.Dtos;
using Backend.Veteriner.Application.Reports.SupplierPayables;
using Backend.Veteriner.Application.Suppliers;
using ClosedXML.Excel;
using AwesomeAssertions;

namespace Backend.IntegrationTests.Reports;

/// <summary>
/// Tedarikçi cari (M5; docs/SUPPLIERS_API_CONTRACT.md): mal kabul ve elle alış borç yazar, tedarikçi seçilen gider borcu en eski alıştan
/// kapatır (kısmi ödeme, borçtan fazla ödeme yok), ekstre ve dosyaları, tedarikçi borçları raporu, muhasebeci dökümü sayfası,
/// alış iptali kuralı, pasif tedarikçi, yetki ve kiracı izolasyonu. Temel pakette açık.
/// </summary>
public sealed partial class DailyTransactionsReportIntegrationTests
{
    private const string Suppliers = "/api/v1/suppliers";

    [Fact]
    public async Task Supplier_Bill_Retry_With_Same_RequestId_Should_Not_Double_The_Debt()
    {
        var env = await SeedTenantAsync();
        var manager = await env.NewHttpForAnotherUserAsync(ExpenseManagerPermissions);
        var supplier = await PostOkAsync<SupplierDto>(manager, Suppliers, new { name = $"Tekrar Ecza {Guid.NewGuid():N}"[..24] });
        var requestId = Guid.NewGuid();
        object Body(decimal amount) => new { clinicId = env.ClinicId, billDate = Today, amount, requestId };

        var first = await PostOkAsync<SupplierBillDto>(manager, $"{Suppliers}/{supplier.Id}/bills", Body(750m));
        var retry = await PostOkAsync<SupplierBillDto>(manager, $"{Suppliers}/{supplier.Id}/bills", Body(750m));

        retry.Id.Should().Be(first.Id);
        (await manager.GetFromJsonAsync<SupplierDto>($"{Suppliers}/{supplier.Id}"))!.Balance.Should().Be(750m);

        var different = await manager.PostAsJsonAsync($"{Suppliers}/{supplier.Id}/bills", Body(900m));
        different.StatusCode.Should().Be(HttpStatusCode.Conflict, await different.Content.ReadAsStringAsync());
    }
    private const string GoodsReceipts = "/api/v1/goods-receipts";
    private const string ValidTaxpayerNationalId = "10000000146";

    private static readonly string[] SupplierManagerPermissions =
    [
        .. ExpenseManagerPermissions,
        PermissionCatalog.StockMovements.Create,
    ];

    [Fact]
    public async Task Supplier_Account_Should_Track_Purchases_Partial_Payments_Statement_Report_And_Package()
    {
        var env = await SeedTenantAsync();
        var manager = await env.NewHttpForAnotherUserAsync(SupplierManagerPermissions);
        var material = await SeedExpenseCategoryAsync(env, "Malzeme ve ilaç alımı");

        var supplier = await PostOkAsync<SupplierDto>(manager, Suppliers, new
        {
            name = "Anadolu Veteriner Ecza", taxIdentity = ValidTaxpayerNationalId, phone = "0212 555 00 00", email = "Satis@Ecza.Example",
        });
        supplier.Email.Should().Be("satis@ecza.example");
        supplier.Balance.Should().Be(0m);
        (await manager.PostAsJsonAsync(Suppliers, new { name = "  ANADOLU veteriner ecza " }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "aynı ad (büyük-küçük harf ve boşluk duyarsız) ikinci kez açılmaz");
        (await manager.PostAsJsonAsync(Suppliers, new { name = "Hatalı VKN", taxIdentity = "1234567891" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "VKN sağlaması tutmuyor");

        // Mal kabul: tutar verilmezse satır maliyeti toplamı (10 × 50 = 500) borç olur; vadesi geçmiş.
        var requestId = Guid.NewGuid();
        var receiptBody = new
        {
            clinicId = env.ClinicId, requestId, invoiceNumber = "IRS-77", invoiceDate = Today.AddDays(-10), supplierId = supplier.Id,
            dueDate = Today.AddDays(-3), lines = new[] { new { productId = env.ProductId, quantity = 10m, unitCost = 50m } },
        };
        var receiptResponse = await manager.PostAsJsonAsync(GoodsReceipts, receiptBody);
        receiptResponse.StatusCode.Should().Be(HttpStatusCode.Created, await receiptResponse.Content.ReadAsStringAsync());
        var receipt = (await receiptResponse.Content.ReadFromJsonAsync<GoodsReceiptCreateResult>())!;
        receipt.SupplierBillId.Should().NotBeNull();

        var replay = await manager.PostAsJsonAsync(GoodsReceipts, receiptBody);
        replay.StatusCode.Should().Be(HttpStatusCode.OK, "aynı requestId tekrar isteği");
        (await replay.Content.ReadFromJsonAsync<GoodsReceiptCreateResult>())!.SupplierBillId.Should().Be(receipt.SupplierBillId, "ikinci borç yazılmaz");

        var manual = await PostOkAsync<SupplierBillDto>(manager, $"{Suppliers}/{supplier.Id}/bills", new
        {
            clinicId = env.ClinicId, billDate = Today, dueDate = Today.AddDays(10), amount = 300m, documentNumber = "F-12", description = "Cihaz bakımı",
        });
        manual.OpenAmount.Should().Be(300m);

        var card = (await manager.GetFromJsonAsync<SupplierDto>($"{Suppliers}/{supplier.Id}"))!;
        card.Balance.Should().Be(800m);
        card.OverdueAmount.Should().Be(500m);
        card.OldestOverdueDueDate.Should().Be(Today.AddDays(-3));
        card.NextDueDate.Should().Be(Today.AddDays(10));

        // Kısmi ödeme en eski alıştan kapatır: vadesi geçen 500'ün 200'ü ödendi.
        var payment = await PostOkAsync<ExpenseDto>(manager, Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = material.Id, amount = 200m, method = "Transfer", supplierId = supplier.Id,
        });
        payment.SupplierId.Should().Be(supplier.Id);
        payment.SupplierName.Should().Be("Anadolu Veteriner Ecza");
        card = (await manager.GetFromJsonAsync<SupplierDto>($"{Suppliers}/{supplier.Id}"))!;
        (card.Balance, card.OverdueAmount).Should().Be((600m, 300m));

        var over = await manager.PostAsJsonAsync(Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = material.Id, amount = 700m, method = "Cash", supplierId = supplier.Id,
        });
        over.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(over)).Should().Be("Suppliers.PaymentExceedsOutstanding");

        var statement = (await manager.GetFromJsonAsync<SupplierStatementDto>($"{Suppliers}/{supplier.Id}/statement"))!;
        statement.Lines.Select(l => (l.Kind, l.PurchaseAmount, l.PaymentAmount, l.Balance)).Should().Equal(
            (SupplierStatementLineKind.Purchase, 500m, 0m, 500m),
            (SupplierStatementLineKind.Purchase, 300m, 0m, 800m),
            (SupplierStatementLineKind.Payment, 0m, 200m, 600m));
        statement.Lines[0].DocumentNumber.Should().Be("IRS-77");
        statement.Lines[0].OpenAmount.Should().Be(300m);
        statement.ClosingBalance.Should().Be(600m);

        var fromToday = (await manager.GetFromJsonAsync<SupplierStatementDto>($"{Suppliers}/{supplier.Id}/statement?from={Today:yyyy-MM-dd}"))!;
        fromToday.OpeningBalance.Should().Be(500m, "mal kabul alışı dönem öncesinde");
        fromToday.Lines.Should().HaveCount(2);

        foreach (var (suffix, type) in new[] { ("statement/pdf", "pdf"), ("statement/export-xlsx", "spreadsheetml") })
        {
            var file = await manager.GetAsync($"{Suppliers}/{supplier.Id}/{suffix}");
            file.StatusCode.Should().Be(HttpStatusCode.OK, await file.Content.ReadAsStringAsync());
            file.Content.Headers.ContentType!.MediaType.Should().Contain(type);
        }

        var report = (await manager.GetFromJsonAsync<SupplierPayablesReportResultDto>("/api/v1/reports/supplier-payables"))!;
        var row = report.Items.Should().ContainSingle().Subject;
        (row.Balance, row.OverdueAmount, row.DaysOverdue).Should().Be((600m, 300m, 3));
        (report.TotalBalance, report.TotalOverdueAmount).Should().Be((600m, 300m));
        foreach (var suffix in new[] { "export", "export-xlsx", "export-pdf" })
            (await manager.GetAsync($"/api/v1/reports/supplier-payables/{suffix}?onlyOverdue=true")).StatusCode.Should().Be(HttpStatusCode.OK);

        var payments = (await manager.GetFromJsonAsync<ExpenseListDto>(
            $"{Expenses}?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&clinicId={env.ClinicId}&supplierId={supplier.Id}"))!;
        payments.TotalAmount.Should().Be(200m);

        var package = await manager.GetAsync(
            $"/api/v1/reports/accountant-package/export-xlsx?from={Today.AddDays(-30):yyyy-MM-dd}&to={Today:yyyy-MM-dd}&clinicId={env.ClinicId}");
        package.StatusCode.Should().Be(HttpStatusCode.OK, await package.Content.ReadAsStringAsync());
        using (var wb = new XLWorkbook(new MemoryStream(await package.Content.ReadAsByteArrayAsync())))
        {
            var sheet = wb.Worksheet("Tedarikçiler");
            var data = sheet.RowsUsed().Single(r => r.Cell(1).GetString() == "Anadolu Veteriner Ecza");
            data.Cell(2).GetString().Should().NotBe(ValidTaxpayerNationalId, "TCKN dökümde maskelenir");
            (data.Cell(4).GetValue<decimal>(), data.Cell(5).GetValue<decimal>(), data.Cell(6).GetValue<decimal>()).Should().Be((800m, 200m, 600m));
        }

        // Ödemesi yapılmış alış iptal edilemez; ödeme iptal edilince borç geri açılır ve alış iptal edilebilir.
        var rest = await PostOkAsync<ExpenseDto>(manager, Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = material.Id, amount = 600m, method = "Cash", supplierId = supplier.Id,
        });
        var blocked = await manager.PostAsJsonAsync($"{Suppliers}/bills/{manual.Id}/void", new { reason = "Yanlış tedarikçiye girildi" });
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(blocked)).Should().Be("SupplierBills.VoidBlockedByPayments");
        (await manager.PostAsJsonAsync($"{Expenses}/{rest.Id}/void", new { reason = "Ödeme yanlış girildi" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await manager.PostAsJsonAsync($"{Suppliers}/bills/{manual.Id}/void", new { reason = "Yanlış tedarikçiye girildi" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await manager.GetFromJsonAsync<SupplierDto>($"{Suppliers}/{supplier.Id}"))!.Balance.Should().Be(300m);

        var list = (await manager.GetFromJsonAsync<SupplierListDto>($"{Suppliers}?withBalanceOnly=true&search=ecza"))!;
        list.Items.Should().ContainSingle().Which.Balance.Should().Be(300m);
        list.TotalBalance.Should().Be(300m);
    }

    [Fact]
    public async Task Supplier_Account_Should_Enforce_Inactive_Permissions_And_Tenant_Isolation()
    {
        var env = await SeedTenantAsync();
        var manager = await env.NewHttpForAnotherUserAsync(SupplierManagerPermissions);
        var stockOnly = await env.NewHttpForAnotherUserAsync([PermissionCatalog.StockMovements.Create]);
        var material = await SeedExpenseCategoryAsync(env, "Malzeme ve ilaç alımı");
        var supplier = await PostOkAsync<SupplierDto>(manager, Suppliers, new { name = "Kuzey Medikal" });

        var lines = new[] { new { productId = env.ProductId, quantity = 1m, unitCost = 10m } };
        var forbidden = await stockOnly.PostAsJsonAsync(GoodsReceipts, new { clinicId = env.ClinicId, requestId = Guid.NewGuid(), supplierId = supplier.Id, lines });
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden, "borç yazmak gider yetkisi ister");
        (await stockOnly.PostAsJsonAsync(GoodsReceipts, new { clinicId = env.ClinicId, requestId = Guid.NewGuid(), supplierName = "Kuzey Medikal", lines }))
            .StatusCode.Should().Be(HttpStatusCode.Created, "serbest metin firma adı eskisi gibi");
        (await manager.PostAsJsonAsync(GoodsReceipts, new { clinicId = env.ClinicId, requestId = Guid.NewGuid(), payableAmount = 10m, lines }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "ödenecek tutar tedarikçisiz verilemez");
        (await stockOnly.GetAsync(Suppliers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await manager.PutAsJsonAsync($"{Suppliers}/{supplier.Id}", new { name = "Kuzey Medikal", isActive = false })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.PostAsJsonAsync($"{Suppliers}/{supplier.Id}/bills", new { clinicId = env.ClinicId, billDate = Today, amount = 50m }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "pasif tedarikçiye borç yazılmaz");
        (await manager.PostAsJsonAsync(Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = material.Id, amount = 10m, method = "Cash", supplierId = supplier.Id,
        })).StatusCode.Should().Be(HttpStatusCode.Conflict, "pasif tedarikçiye ödeme yazılmaz");
        (await manager.GetFromJsonAsync<SupplierListDto>(Suppliers))!.Items.Should().BeEmpty("varsayılan liste yalnız aktifler");
        (await manager.GetFromJsonAsync<SupplierListDto>($"{Suppliers}?status=All"))!.Items.Should().ContainSingle();

        (await manager.PostAsJsonAsync($"{Suppliers}/{supplier.Id}/bills", new { clinicId = env.ClinicId, billDate = Today.AddDays(1), amount = 50m }))
            .StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Conflict);

        var other = await SeedTenantAsync();
        var otherManager = await other.NewHttpForAnotherUserAsync(SupplierManagerPermissions);
        (await otherManager.GetAsync($"{Suppliers}/{supplier.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherManager.GetAsync($"{Suppliers}/{supplier.Id}/statement")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherManager.PostAsJsonAsync($"{Suppliers}/{supplier.Id}/bills", new { clinicId = other.ClinicId, billDate = Today, amount = 5m }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

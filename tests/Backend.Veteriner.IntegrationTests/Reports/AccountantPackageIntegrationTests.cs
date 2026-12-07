using System.Net;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.EDocuments;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Reports;

/// <summary>
/// Muhasebeci dökümü (M6; docs/ACCOUNTANT_PACKAGE_API_CONTRACT.md): tek Excel'de özet ve bölüm sayfaları; tahsilat işaretli (iptal eksi),
/// gider, dönemde kesilen canlı e-belgeler (iptal edilen durumuyla, test ortamı yok), kasa ve banka; izni olmayan bölüm sayfası yok;
/// gider okuma izni olmayan 403.
/// </summary>
public sealed partial class DailyTransactionsReportIntegrationTests
{
    private const string AccountantPackage = "/api/v1/reports/accountant-package/export-xlsx";

    private static readonly string[] AccountantPackagePermissions =
    [
        PermissionCatalog.Expenses.Read,
        PermissionCatalog.Expenses.Create,
        PermissionCatalog.EDocuments.Read,
        PermissionCatalog.CashRegisters.Read,
        PermissionCatalog.Payments.Read,
        PermissionCatalog.Payments.Create,
    ];

    [Fact]
    public async Task Accountant_Package_Should_Put_Period_Documents_Collections_Expenses_And_Cash_In_One_Workbook()
    {
        var env = await SeedTenantAsync();
        var manager = await env.NewHttpForAnotherUserAsync(AccountantPackagePermissions);
        var rent = await SeedExpenseCategoryAsync(env, "Kira");

        var client = await env.SeedClientAsync("Muhasebe Müşteri");
        await env.PayAsync(client, await env.SeedChargeAsync(client, 1_000m, EarlierToday(TimeSpan.FromMinutes(40))), 1_000m, PaymentMethod.Cash,
            EarlierToday(TimeSpan.FromMinutes(30)));
        var card = await env.PayAsync(client, await env.SeedChargeAsync(client, 400m, EarlierToday(TimeSpan.FromMinutes(25))), 400m, PaymentMethod.Card,
            EarlierToday(TimeSpan.FromMinutes(20)));
        await env.SendAsync(HttpMethod.Post, $"/api/v1/payments/{card}/void", new { reason = "Yanlış karttan çekildi" }, HttpStatusCode.NoContent);
        await PostOkAsync<ExpenseDto>(manager, "/api/v1/expenses", new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = rent.Id, amount = 300m, method = "Cash", documentNumber = "KR-11",
        });

        await SeedIssuedEDocumentAsync(env, client, EDocumentEnvironment.Live, 1_200m, cancel: false);
        await SeedIssuedEDocumentAsync(env, client, EDocumentEnvironment.Live, 600m, cancel: true);
        await SeedIssuedEDocumentAsync(env, client, EDocumentEnvironment.Test, 999m, cancel: false);

        var url = $"{AccountantPackage}?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&clinicId={env.ClinicId}";
        var response = await manager.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.Should().Contain("spreadsheetml");
        response.Content.Headers.ContentDisposition!.FileName.Should().Contain($"muhasebeci-dokumu-{Today:yyyyMMdd}-{Today:yyyyMMdd}.xlsx");

        using var wb = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        wb.Worksheets.Select(w => w.Name).Should().Equal("Özet", "e-Belgeler", "Tahsilatlar", "Giderler", "Kasa ve Banka");

        var documents = DataRows(wb.Worksheet("e-Belgeler"), 1);
        documents.Select(r => r.Cell(5).GetString()).Should().BeEquivalentTo(["Geçerli", "İptal edildi"], "test ortamı belgesi alınmaz");
        documents.Select(r => r.Cell(14).GetValue<decimal>()).Should().BeEquivalentTo([1_200m, 600m]);

        var collections = DataRows(wb.Worksheet("Tahsilatlar"), 1);
        collections.Select(r => r.Cell(6).GetValue<decimal>()).Should().BeEquivalentTo([1_000m, 400m, -400m]);
        collections.Sum(r => r.Cell(6).GetValue<decimal>()).Should().Be(1_000m, "işaretli tutarların toplamı net tahsilattır");
        collections.Single(r => r.Cell(4).GetString() == "Nakit").Cell(5).GetString().Should().Be("Ana kasa", "kasası boş nakit Ana kasanındır");

        var expenses = DataRows(wb.Worksheet("Giderler"), 1);
        expenses.Should().ContainSingle();
        expenses[0].Cell(4).GetString().Should().Be("KR-11");
        expenses[0].Cell(7).GetValue<decimal>().Should().Be(300m);

        var summary = DataRows(wb.Worksheet("Özet"), 7)
            .ToDictionary(r => $"{r.Cell(1).GetString()}|{r.Cell(2).GetString()}", r => r.Cell(4).IsEmpty() ? (decimal?)null : r.Cell(4).GetValue<decimal>());
        summary["Tahsilatlar|Net tahsilat"].Should().Be(1_000m);
        summary["Giderler|Toplam gider"].Should().Be(300m);
        summary["e-Belgeler|Geçerli belge toplamı"].Should().Be(1_200m);
        summary["e-Belgeler|KDV %20"].Should().Be(200m);
        summary["Kasa ve Banka|Ana kasa: dönem sonu"].Should().Be(700m, "nakit 1.000 tahsilat − 300 gider");

        var expensesOnly = await env.NewHttpForAnotherUserAsync([PermissionCatalog.Expenses.Read]);
        var limited = await expensesOnly.GetAsync(url);
        limited.StatusCode.Should().Be(HttpStatusCode.OK, await limited.Content.ReadAsStringAsync());
        using var limitedWb = new XLWorkbook(new MemoryStream(await limited.Content.ReadAsByteArrayAsync()));
        limitedWb.Worksheets.Select(w => w.Name).Should().Equal("Özet", "Giderler");

        var reception = await env.NewHttpForAnotherUserAsync(
            [PermissionCatalog.Payments.Read, PermissionCatalog.CashRegisters.Read, PermissionCatalog.EDocuments.Read]);
        (await reception.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "uç gider okuma izni ister (yalnız sahip ve yöneticiler)");

        var other = await SeedTenantAsync();
        var otherManager = await other.NewHttpForAnotherUserAsync(AccountantPackagePermissions);
        (await otherManager.GetAsync(url)).StatusCode.Should().NotBe(HttpStatusCode.OK, "başka kiracının kliniği okunmaz");
    }

    private static List<IXLRow> DataRows(IXLWorksheet ws, int headerRow)
        => ws.RowsUsed().Where(r => r.RowNumber() > headerRow).ToList();

    private async Task SeedIssuedEDocumentAsync(Env env, Guid clientId, EDocumentEnvironment environment, decimal gross, bool cancel)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow.AddMinutes(-10);
        var buyer = EDocumentBuyer.Corporate("Örnek Ltd.", "1234567890", "Kadıköy", null, null, null, null).Value!;
        var document = EDocument.Create(
            env.TenantId, env.ClinicId, clientId, null, null, EDocumentType.EArchive, environment, "nilvera", Guid.NewGuid(), "hash", null, buyer,
            [new EDocumentLineDraft(Guid.NewGuid(), "Muayene", 1m, null, gross, 20m, ChargeLineKind.Service)], null, env.UserId, now).Value!;
        document.BeginSending(now);
        document.MarkIssued($"doc-{Guid.NewGuid():N}", $"VET{Random.Shared.Next(100_000, 999_999)}", Guid.NewGuid().ToString(), gross, now);
        if (cancel)
        {
            document.RequestCancel(env.UserId, "Yanlış müşteriye kesildi", now.AddMinutes(1));
            document.MarkCancelled(now.AddMinutes(2));
        }

        db.EDocuments.Add(document);
        await db.SaveChangesAsync();
    }
}

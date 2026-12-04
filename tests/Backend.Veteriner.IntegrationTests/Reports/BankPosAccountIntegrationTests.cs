using System.Net;
using System.Net.Http.Json;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CashCounts;
using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.Payments.Contracts.Dtos;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Reports;

/// <summary>
/// Banka ve POS hesapları (M3; docs/CASH_REGISTERS_API_CONTRACT.md §1, §4): tür başına tek varsayılan, kart/havale tahsilatı ve gideri
/// hesaba yazılır (seçilmezse varsayılan), yöntem-tür uyumu, hesap bakiyesi ve POS'tan bankaya aktarım, sayım yalnız nakit kasada,
/// Temel pakette kart/havale hesapsız.
/// </summary>
public sealed partial class DailyTransactionsReportIntegrationTests
{
    // Partial sınıfın başka dosyadaki alanına dayanmaz (statik alan başlatma sırası dosyalar arasında belirsiz).
    private static readonly string[] AccountManagerPermissions =
    [
        PermissionCatalog.CashRegisters.Read,
        PermissionCatalog.CashRegisters.Manage,
        PermissionCatalog.CashMovements.Create,
        PermissionCatalog.CashMovements.Void,
        PermissionCatalog.CashCounts.Read,
        PermissionCatalog.CashCounts.Create,
        PermissionCatalog.Payments.Read,
        PermissionCatalog.Payments.Create,
        PermissionCatalog.Expenses.Read,
        PermissionCatalog.Expenses.Create,
    ];

    [Fact]
    public async Task Card_And_Transfer_Should_Be_Written_To_Default_Or_Chosen_Account_And_Feed_Its_Balance()
    {
        var env = await SeedTenantAsync();
        await SetPlanAsync(env.TenantId, SubscriptionPlanCode.Pro);
        var manager = await env.NewHttpForAnotherUserAsync(AccountManagerPermissions);

        var pos = await PostOkAsync<CashRegisterDto>(manager, Registers, new { clinicId = env.ClinicId, code = "pos1", name = "Banka POS", kind = "Pos" });
        pos.Kind.Should().Be(CashRegisterKind.Pos);
        pos.IsDefault.Should().BeTrue("türün ilk hesabı kendiliğinden varsayılan");
        var bank = await PostOkAsync<CashRegisterDto>(manager, Registers, new { clinicId = env.ClinicId, code = "bnk1", name = "Vadesiz hesap", kind = "Bank" });
        bank.IsDefault.Should().BeTrue();
        var savings = await PostOkAsync<CashRegisterDto>(manager, Registers, new { clinicId = env.ClinicId, code = "bnk2", name = "İkinci banka", kind = "Bank" });
        savings.IsDefault.Should().BeFalse("türün varsayılanı zaten var");
        (await manager.PostAsJsonAsync(Registers, new { clinicId = env.ClinicId, code = "k9", name = "Nakit", kind = "Cash", isDefault = true }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "nakdin varsayılanı Ana kasadır");

        var registers = (await manager.GetFromJsonAsync<List<CashRegisterDto>>($"{Registers}?clinicId={env.ClinicId}"))!;
        registers.Select(r => r.Kind).Should().Equal(CashRegisterKind.Cash, CashRegisterKind.Bank, CashRegisterKind.Bank, CashRegisterKind.Pos);

        var client = await env.SeedClientAsync("Hesap Müşteri");
        var card = await env.PayAsync(client, await env.SeedChargeAsync(client, 400m, EarlierToday(TimeSpan.FromMinutes(50))), 400m,
            PaymentMethod.Card, EarlierToday(TimeSpan.FromMinutes(45)));
        var transfer = await env.PayAsync(client, await env.SeedChargeAsync(client, 250m, EarlierToday(TimeSpan.FromMinutes(44))), 250m,
            PaymentMethod.Transfer, EarlierToday(TimeSpan.FromMinutes(43)));
        var chosenTransfer = await PayToRegisterAsync(env, client, 100m, PaymentMethod.Transfer, savings.Id);
        var mismatch = await PayToRegisterRawAsync(env, client, 50m, PaymentMethod.Card, bank.Id);
        mismatch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await mismatch.Content.ReadAsStringAsync()).Should().Contain(CashRegister.MethodMismatchCode);

        async Task<PaymentDetailDto> DetailAsync(Guid id) => (await manager.GetFromJsonAsync<PaymentDetailDto>($"/api/v1/payments/{id}"))!;
        (await DetailAsync(card)).CashRegisterName.Should().Be("Banka POS");
        (await DetailAsync(transfer)).CashRegisterId.Should().Be(bank.Id);
        (await DetailAsync(chosenTransfer)).CashRegisterId.Should().Be(savings.Id);

        // Varsayılan değişince önceki varsayılan kalkar; sonraki havale yeni varsayılana yazılır.
        var switched = await PutOkAsync<CashRegisterDto>(manager, $"{Registers}/{savings.Id}", new { code = "bnk2", name = "İkinci banka", isActive = true, isDefault = true });
        switched.IsDefault.Should().BeTrue();
        registers = (await manager.GetFromJsonAsync<List<CashRegisterDto>>($"{Registers}?clinicId={env.ClinicId}"))!;
        registers.Single(r => r.Id == bank.Id).IsDefault.Should().BeFalse();
        var afterSwitch = await env.PayAsync(client, await env.SeedChargeAsync(client, 30m, EarlierToday(TimeSpan.FromMinutes(5))), 30m,
            PaymentMethod.Transfer, EarlierToday(TimeSpan.FromMinutes(4)));
        (await DetailAsync(afterSwitch)).CashRegisterId.Should().Be(savings.Id);

        // Kartla gider POS'tan, havaleyle gider seçilen bankadan çıkar.
        var category = await SeedExpenseCategoryAsync(env, "Malzeme ve ilaç alımı");
        var cardExpense = await PostOkAsync<ExpenseDto>(manager, Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = category.Id, amount = 60m, method = "Card",
        });
        cardExpense.CashRegisterId.Should().Be(pos.Id);
        cardExpense.CashMovementId.Should().NotBeNull();
        (await manager.PostAsJsonAsync(Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = category.Id, amount = 10m, method = "Transfer", cashRegisterId = pos.Id,
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "havale gideri POS'tan ödenmez");

        // POS'tan bankaya aktarım (POS günü yatırdı): kasalar arası aktarım.
        await PostOkAsync<CashMovementDto>(manager, $"{Movements}/transfers", new
        {
            clinicId = env.ClinicId, sourceCashRegisterId = pos.Id, targetCashRegisterId = bank.Id, businessDate = Today, amount = 300m,
        });

        var range = $"from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&clinicId={env.ClinicId}";
        var posReport = (await manager.GetFromJsonAsync<CashRegisterReportDto>($"{Registers}/report?{range}&cashRegisterId={pos.Id}"))!;
        posReport.Totals.CashNetAmount.Should().Be(400m, "POS'a yazılan kart tahsilatı");
        posReport.ClosingBalance.Should().Be(40m, "400 kart − 60 kartla gider − 300 bankaya aktarım");
        posReport.Rows.Single(r => r.Kind == CashRegisterReportRowKind.Collection).PaymentMethod.Should().Be(PaymentMethod.Card);
        var bankReport = (await manager.GetFromJsonAsync<CashRegisterReportDto>($"{Registers}/report?{range}&cashRegisterId={bank.Id}"))!;
        bankReport.ClosingBalance.Should().Be(550m, "250 havale + 300 POS aktarımı");
        var all = (await manager.GetFromJsonAsync<CashRegisterReportDto>($"{Registers}/report?{range}"))!;
        all.ClosingBalance.Should().Be(400m + 250m + 100m + 30m - 60m, "tüm hesaplar; aktarım klinik toplamını değiştirmez");

        // Sayım yalnız nakit kasada.
        (await manager.PostAsJsonAsync("/api/v1/cash-counts", new
        {
            clinicId = env.ClinicId, cashRegisterId = pos.Id, businessDate = Today, openingAmount = 0m, countedAmount = 40m, expectedCashAmount = 40m,
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Gün sonu kasa özetinin yöntem satırları değişmedi (hesaptan bağımsız).
        var summary = await env.GetAsync<CashSummaryReportDto>($"{Cash}?{range}");
        summary.ByMethod.Single(m => m.PaymentMethod == PaymentMethod.Card).NetAmount.Should().Be(400m);

        // Pasife alınan varsayılan hesap varsayılanlıktan çıkar; sonraki kart hesapsız kalır.
        var inactive = await PutOkAsync<CashRegisterDto>(manager, $"{Registers}/{pos.Id}", new { code = "pos1", name = "Banka POS", isActive = false });
        inactive.IsDefault.Should().BeFalse();
        var orphan = await env.PayAsync(client, await env.SeedChargeAsync(client, 20m, EarlierToday(TimeSpan.FromMinutes(3))), 20m,
            PaymentMethod.Card, EarlierToday(TimeSpan.FromMinutes(2)));
        (await DetailAsync(orphan)).CashRegisterId.Should().BeNull();
    }

    [Fact]
    public async Task Basic_Plan_Should_Leave_Card_And_Transfer_Without_Account()
    {
        var env = await SeedTenantAsync();
        await SetPlanAsync(env.TenantId, SubscriptionPlanCode.Pro);
        var manager = await env.NewHttpForAnotherUserAsync(AccountManagerPermissions);
        var pos = await PostOkAsync<CashRegisterDto>(manager, Registers, new { clinicId = env.ClinicId, code = "pos1", name = "POS", kind = "Pos" });
        await SetPlanAsync(env.TenantId, SubscriptionPlanCode.Basic);

        var client = await env.SeedClientAsync("Temel Müşteri");
        var card = await env.PayAsync(client, await env.SeedChargeAsync(client, 120m, EarlierToday(TimeSpan.FromMinutes(30))), 120m,
            PaymentMethod.Card, EarlierToday(TimeSpan.FromMinutes(25)));
        (await PayToRegisterRawAsync(env, client, 50m, PaymentMethod.Card, pos.Id)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "hesap seçimi kasa yönetimi paketinde");

        var category = await SeedExpenseCategoryAsync(env, "Kira");
        var expense = await PostOkAsync<ExpenseDto>(manager, Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = category.Id, amount = 500m, method = "Card",
        });
        expense.CashMovementId.Should().BeNull("Temel pakette kart gideri hesapsız");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Payments.SingleAsync(p => p.Id == card)).CashRegisterId.Should().BeNull("Temel'de varsayılan POS'a yazılmaz");
    }

    private static async Task<T> PutOkAsync<T>(HttpClient http, string url, object body)
    {
        var response = await http.PutAsJsonAsync(url, body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}

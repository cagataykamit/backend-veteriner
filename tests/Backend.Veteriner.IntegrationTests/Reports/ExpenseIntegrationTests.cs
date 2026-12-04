using System.Net;
using System.Net.Http.Json;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CashRegisters;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Expenses;
using Backend.Veteriner.Application.Reports.IncomeExpense;
using Backend.Veteriner.Application.Reports.Performance;
using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Reports;

/// <summary>
/// Gider kaydı ve gelir-gider raporu (M1/M2; docs/EXPENSES_API_CONTRACT.md): Temel pakette açık, nakit gider Ana kasadan çıkış yazar
/// ve yalnız giderle iptal edilir, liste toplamı ve filtre, rapor (tahsilat − gider = net, türe göre), performans bölümü, dışa aktarma,
/// yetki ve kiracı izolasyonu.
/// </summary>
public sealed partial class DailyTransactionsReportIntegrationTests
{
    private const string Expenses = "/api/v1/expenses";
    private const string IncomeExpense = "/api/v1/reports/income-expense";

    private static readonly string[] ExpenseManagerPermissions =
    [
        PermissionCatalog.Expenses.Read,
        PermissionCatalog.Expenses.Create,
        PermissionCatalog.Expenses.Void,
        PermissionCatalog.CashRegisters.Read,
        PermissionCatalog.Payments.Read,
        PermissionCatalog.Payments.Create,
        PermissionCatalog.Visits.Correct,
    ];

    [Fact]
    public async Task Expenses_Should_Work_On_Basic_Plan_And_Cash_Expense_Should_Move_Main_Register()
    {
        var env = await SeedTenantAsync();
        var manager = await env.NewHttpForAnotherUserAsync(ExpenseManagerPermissions);
        var rent = await SeedExpenseCategoryAsync(env, "Kira");
        var power = await SeedExpenseCategoryAsync(env, "Elektrik, su, doğalgaz");

        var client = await env.SeedClientAsync("Gider Tahsilat");
        await env.PayAsync(client, await env.SeedChargeAsync(client, 2_000m, EarlierToday(TimeSpan.FromMinutes(30))), 2_000m, PaymentMethod.Cash,
            EarlierToday(TimeSpan.FromMinutes(20)));

        var cash = await PostOkAsync<ExpenseDto>(manager, Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = power.Id, amount = 300m, method = "Cash",
            description = "Elektrik faturası", documentNumber = "EF-1",
        });
        cash.CashRegisterName.Should().Be(CashRegister.MainName, "Temel pakette Ana kasa kendiliğinden açılır");
        cash.CashMovementId.Should().NotBeNull();
        cash.CategoryName.Should().Be("Elektrik, su, doğalgaz");

        var transfer = await PostOkAsync<ExpenseDto>(manager, Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = rent.Id, amount = 1_000m, method = "Transfer",
        });
        transfer.CashMovementId.Should().BeNull("Temel pakette havale hesaba yazılmaz (M3)");

        var range = $"from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&clinicId={env.ClinicId}";
        var list = (await manager.GetFromJsonAsync<ExpenseListDto>($"{Expenses}?{range}"))!;
        list.TotalItems.Should().Be(2);
        list.TotalAmount.Should().Be(1_300m);
        (await manager.GetFromJsonAsync<ExpenseListDto>($"{Expenses}?{range}&method=Transfer"))!.TotalAmount.Should().Be(1_000m);
        (await manager.GetFromJsonAsync<ExpenseListDto>($"{Expenses}?{range}&categoryId={power.Id}"))!.Items.Should().ContainSingle();

        var movements = (await manager.GetFromJsonAsync<PagedResult<CashMovementDto>>($"/api/v1/cash-movements?{range}"))!;
        var outflow = movements.Items.Should().ContainSingle().Subject;
        outflow.ExpenseId.Should().Be(cash.Id);
        outflow.Amount.Should().Be(300m);
        (await manager.PostAsJsonAsync($"/api/v1/cash-movements/{outflow.Id}/void", new { reason = "Kasadan iptal denemesi" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "Temel pakette kasa hareketi iptali paket kilidinde; gidere bağlı çıkışın 409 kuralı alan testinde");

        var report = (await manager.GetFromJsonAsync<IncomeExpenseReportDto>($"{IncomeExpense}?{range}"))!;
        report.Current.CollectedAmount.Should().Be(2_000m);
        report.Current.ExpenseAmount.Should().Be(1_300m);
        report.Current.NetAmount.Should().Be(700m);
        report.Current.ByCategory.Select(c => (c.Name, c.Amount)).Should().Equal(("Kira", 1_000m), ("Elektrik, su, doğalgaz", 300m));
        report.Current.ByMethod.Single(m => m.Method == PaymentMethod.Cash).Amount.Should().Be(300m);
        report.Previous.Should().NotBeNull();
        report.Previous!.ExpenseAmount.Should().Be(0m);

        var performance = (await manager.GetFromJsonAsync<PerformanceSummaryDto>($"/api/v1/reports/performance-summary?{range}"))!;
        performance.Current.IncomeExpense!.NetAmount.Should().Be(700m, "performans bölümü aynı hesaptan");

        (await manager.PostAsJsonAsync($"{Expenses}/{cash.Id}/void", new { reason = "Yanlış fatura girildi" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await manager.PostAsJsonAsync($"{Expenses}/{cash.Id}/void", new { reason = "Yanlış fatura girildi" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        var voided = (await manager.GetFromJsonAsync<ExpenseDto>($"{Expenses}/{cash.Id}"))!;
        voided.IsVoided.Should().BeTrue();
        voided.VoidReason.Should().Be("Yanlış fatura girildi");
        (await manager.GetFromJsonAsync<PagedResult<CashMovementDto>>($"/api/v1/cash-movements?{range}"))!.Items.Should().BeEmpty("çıkış giderle iptal edildi");
        (await manager.GetFromJsonAsync<IncomeExpenseReportDto>($"{IncomeExpense}?{range}"))!.Current.ExpenseAmount.Should().Be(1_000m);
        (await manager.GetFromJsonAsync<ExpenseListDto>($"{Expenses}?{range}&includeVoided=true"))!.TotalItems.Should().Be(2);

        using var file = new MultipartFormDataContent { { new ByteArrayContent("%PDF-1.4"u8.ToArray()), "file", "fatura.pdf" } };
        (await manager.PostAsync($"{Expenses}/{cash.Id}/files", file)).StatusCode.Should().Be(HttpStatusCode.Conflict, "iptal edilen gidere belge eklenmez");

        foreach (var (suffix, type) in new[] { ("export-xlsx", "spreadsheetml"), ("export-pdf", "pdf") })
        {
            var response = await manager.GetAsync($"{IncomeExpense}/{suffix}?{range}");
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            response.Content.Headers.ContentType!.MediaType.Should().Contain(type);
        }
    }

    [Fact]
    public async Task Expenses_Should_Enforce_Rules_Permissions_And_Tenant_Isolation()
    {
        var env = await SeedTenantAsync();
        var manager = await env.NewHttpForAnotherUserAsync(ExpenseManagerPermissions);
        var reception = await env.NewHttpForAnotherUserAsync([PermissionCatalog.CashRegisters.Read, PermissionCatalog.CashMovements.Create]);
        var rent = await SeedExpenseCategoryAsync(env, "Kira");
        var range = $"from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&clinicId={env.ClinicId}";

        (await manager.PostAsJsonAsync(Expenses, new { clinicId = env.ClinicId, expenseDate = Today.AddDays(1), categoryId = rent.Id, amount = 10m, method = "Card" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "ileri tarihli gider girilemez");
        (await manager.PostAsJsonAsync(Expenses, new
        {
            clinicId = env.ClinicId, expenseDate = Today, categoryId = rent.Id, amount = 10m, method = "Card", cashRegisterId = Guid.NewGuid(),
        })).StatusCode.Should().Be(HttpStatusCode.NotFound, "kliniğin olmayan hesabı (M3: kart POS hesabına yazılır)");

        var expense = await PostOkAsync<ExpenseDto>(manager, Expenses, new { clinicId = env.ClinicId, expenseDate = Today, categoryId = rent.Id, amount = 10m, method = "Card" });

        (await reception.GetAsync($"{Expenses}?{range}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reception.PostAsJsonAsync(Expenses, new { clinicId = env.ClinicId, expenseDate = Today, categoryId = rent.Id, amount = 10m, method = "Card" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await reception.GetAsync($"{IncomeExpense}?{range}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var other = await SeedTenantAsync();
        var otherManager = await other.NewHttpForAnotherUserAsync(ExpenseManagerPermissions);
        (await otherManager.GetAsync($"{Expenses}/{expense.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherManager.PostAsJsonAsync($"{Expenses}/{expense.Id}/void", new { reason = "Başka kiracı denemesi" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherManager.GetFromJsonAsync<ExpenseListDto>($"{Expenses}?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&clinicId={other.ClinicId}"))!
            .Items.Should().BeEmpty();
        (await otherManager.PostAsJsonAsync(Expenses, new { clinicId = other.ClinicId, expenseDate = Today, categoryId = rent.Id, amount = 10m, method = "Card" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "başka kiracının türü bulunmaz");
    }

    [Fact]
    public async Task Expense_Categories_Should_Be_Managed_On_Basic_Plan_By_Expense_Users()
    {
        var env = await SeedTenantAsync();
        var manager = await env.NewHttpForAnotherUserAsync([PermissionCatalog.Expenses.Read, PermissionCatalog.Expenses.Create]);
        var reader = await env.NewHttpForAnotherUserAsync([PermissionCatalog.Expenses.Read]);
        const string categories = "/api/v1/cash-movements/categories";

        var created = await PostOkAsync<CashMovementCategoryDto>(manager, categories, new { name = "Laboratuvar dış hizmet" });
        var renamed = await manager.PutAsJsonAsync($"{categories}/{created.Id}", new { name = "Dış laboratuvar", isActive = true });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, "Temel pakette gider giren türü düzenler; kasa yönetimi izni ve paketi gerekmez");
        (await reader.GetFromJsonAsync<List<CashMovementCategoryDto>>(categories))!.Select(c => c.Name).Should().Contain("Dış laboratuvar");
        (await reader.PostAsJsonAsync(categories, new { name = "Yetkisiz tür" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Category_Seeder_Should_Give_Defaults_Only_To_Tenants_Without_Categories()
    {
        var empty = await SeedTenantAsync();
        var customised = await SeedTenantAsync();
        await SeedExpenseCategoryAsync(customised, "Kendi türümüz");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Paylaşılan test veritabanında diğer kiracılara kalıcı tür yazılmasın: adım işlem içinde çalışır, sonra geri alınır.
        await using var transaction = await db.Database.BeginTransactionAsync();
        var platformCategories = () => db.CashMovementCategories.IgnoreQueryFilters()
            .CountAsync(c => db.Tenants.IgnoreQueryFilters().Any(t => t.Id == c.TenantId && t.Name == Tenant.PlatformTenantName));
        var platformBefore = await platformCategories();
        await CashMovementCategorySeeder.SeedAsync(db);
        await CashMovementCategorySeeder.SeedAsync(db);

        var names = await db.CashMovementCategories.IgnoreQueryFilters().Where(c => c.TenantId == empty.TenantId).Select(c => c.Name).ToListAsync();
        names.Should().BeEquivalentTo(CashMovementCategory.DefaultNames, "ikinci çalıştırma tekrar eklemez");
        (await db.CashMovementCategories.IgnoreQueryFilters().Where(c => c.TenantId == customised.TenantId).Select(c => c.Name).ToListAsync())
            .Should().Equal("Kendi türümüz");
        (await platformCategories()).Should().Be(platformBefore, "platform kiracısı boş tutulur");
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Expense_Category_Backfill_Should_Add_New_Names_Only_To_Tenants_With_Categories()
    {
        var empty = await SeedTenantAsync();
        var existing = await SeedTenantAsync();
        await SeedExpenseCategoryAsync(existing, "Masraf");
        await SeedExpenseCategoryAsync(existing, "Kira");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(ExpenseCategoryBackfill.Sql);
        await db.Database.ExecuteSqlRawAsync(ExpenseCategoryBackfill.Sql);

        var names = await db.CashMovementCategories.IgnoreQueryFilters().Where(c => c.TenantId == existing.TenantId).Select(c => c.Name).ToListAsync();
        names.Should().BeEquivalentTo(["Masraf", "Kira", "Maaş", "Elektrik, su, doğalgaz", "İnternet ve telefon", "Malzeme ve ilaç alımı", "Vergi ve SGK"],
            "aynı adlı tür tekrar eklenmez");
        (await db.CashMovementCategories.IgnoreQueryFilters().AnyAsync(c => c.TenantId == empty.TenantId))
            .Should().BeFalse("türü olmayan kiracı tam listeyi seed adımından alır");
        await transaction.RollbackAsync();
    }

    private async Task<CashMovementCategoryDto> SeedExpenseCategoryAsync(Env env, string name)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var category = CashMovementCategory.Create(env.TenantId, name, DateTime.UtcNow).Value!;
        db.CashMovementCategories.Add(category);
        await db.SaveChangesAsync();
        return new CashMovementCategoryDto(category.Id, category.Name, category.IsActive);
    }
}

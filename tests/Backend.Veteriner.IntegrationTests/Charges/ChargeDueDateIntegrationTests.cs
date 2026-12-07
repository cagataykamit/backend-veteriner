using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Charges.Commands.CreateBatch;
using Backend.Veteriner.Application.Charges.Commands.SetDueDate;
using Backend.Veteriner.Application.Charges.Contracts.Dtos;
using Backend.Veteriner.Application.Clients.Contracts.Dtos;
using Backend.Veteriner.Application.Clients.Statements;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Reports.OverdueCharges;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Charges;

/// <summary>
/// Borç vadesi (M7, docs/CHARGE_DUE_DATE_API_CONTRACT.md) uçtan uca: HTTP + gerçek SQL Server (LocalDB, izole test veritabanı).
/// Oluşturmada ve toplu oluşturmada vade, <c>PUT /charges/due-date</c>, bakiye ve ekstre alanları, vadesi geçen borçlar raporu
/// (sıra, toplam, süzgeç, CSV) ve yetki. Her test kendi kiracısını kurar.
/// </summary>
[Collection("pilot-smoke-api")]
public sealed class ChargeDueDateIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string ReportUrl = "/api/v1/reports/overdue-charges";

    private static readonly string[] AdminPermissions =
    [
        PermissionCatalog.Payments.Read,
        PermissionCatalog.Payments.Create,
        PermissionCatalog.Charges.Read,
        PermissionCatalog.Charges.Create,
    ];

    private static int _phoneSeed = 6_000_000;

    private readonly CustomWebApplicationFactory _factory;

    public ChargeDueDateIntegrationTests(CustomWebApplicationFactory factory) => _factory = factory;

    private static DateOnly Today => OperationDayBounds.ToLocalDate(DateTime.UtcNow);

    [Fact]
    public async Task Create_And_Batch_Should_Store_Due_Date_And_Reject_Past_Date_Without_Saving()
    {
        var env = await SeedTenantAsync();
        var client = await env.SeedClientAsync("Aylin Acar");
        var due = Today.AddDays(30);

        var single = await env.Http.PostAsJsonAsync("/api/v1/charges", new
        {
            env.ClinicId, ClientId = client, Description = "Ameliyat", Quantity = 1, UnitPrice = 4000, DueDate = due,
        });
        single.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = (await single.Content.ReadFromJsonAsync<ChargeCreateResultDto>())!.Charge;
        created.DueDate.Should().Be(due);
        (await env.Http.GetFromJsonAsync<ChargeDto>($"/api/v1/charges/{created.Id}"))!.DueDate.Should().Be(due);

        var batch = await env.Http.PostAsJsonAsync("/api/v1/charges/batch", new
        {
            env.ClinicId, ClientId = client, RequestId = Guid.NewGuid(), DueDate = due,
            Lines = new[] { new { Description = "Yatış", Quantity = 2, UnitPrice = 500 }, new { Description = "İlaç", Quantity = 1, UnitPrice = 120 } },
        });
        batch.StatusCode.Should().Be(HttpStatusCode.OK);
        (await batch.Content.ReadFromJsonAsync<ChargeBatchCreateResultDto>())!.Charges.Select(c => c.DueDate).Should().AllBeEquivalentTo(due);

        var past = await env.Http.PostAsJsonAsync("/api/v1/charges/batch", new
        {
            env.ClinicId, ClientId = client, RequestId = Guid.NewGuid(), DueDate = Today.AddDays(-1),
            Lines = new[] { new { Description = "Kontrol", Quantity = 1, UnitPrice = 300 } },
        });
        past.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(past)).Should().Be("Charges.DueDateInvalid");
        (await env.CountChargesAsync(client)).Should().Be(3, "reddedilen toplu istekte hiçbir satır kaydedilmez");
    }

    [Fact]
    public async Task SetDueDate_Should_Set_And_Clear_And_Reject_Mixed_Clients_Paid_Charge_Unknown_Id_And_Missing_Permission()
    {
        var env = await SeedTenantAsync();
        var a = await env.SeedClientAsync("Aylin Acar");
        var b = await env.SeedClientAsync("Berk Bal");
        var a1 = await env.SeedChargeAsync(a, 1000m);
        var a2 = await env.SeedChargeAsync(a, 200m);
        var b1 = await env.SeedChargeAsync(b, 90m);
        var due = Today.AddDays(14);

        var set = await env.SetDueDateAsync([a1, a2], due);
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        (await set.Content.ReadFromJsonAsync<ChargesDueDateResultDto>())!.Charges.Select(c => (c.Id, c.DueDate))
            .Should().Equal((a1, due), (a2, due));
        var balanceCharges = (await env.GetBalanceAsync(a)).Pets.SelectMany(p => p.Visits).SelectMany(v => v.Charges).ToList();
        balanceCharges.Select(c => c.DueDate).Should().AllBeEquivalentTo(due);

        var mixed = await env.SetDueDateAsync([a1, b1], due);
        mixed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(mixed)).Should().Be("Charges.DueDateClientMismatch");
        (await env.GetChargeAsync(b1)).DueDate.Should().BeNull();

        await env.PayAsync(a, a2, 200m);
        var paid = await env.SetDueDateAsync([a1, a2], due.AddDays(1));
        paid.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(paid)).Should().Be("Charges.DueDateNotOpen");
        (await env.GetChargeAsync(a1)).DueDate.Should().Be(due, "biri reddedilince hiçbiri kaydedilmez");

        var cleared = await env.SetDueDateAsync([a1, a2], null);
        cleared.StatusCode.Should().Be(HttpStatusCode.OK, "kaldırma ödenmiş ücrette de serbesttir");
        (await env.GetChargeAsync(a1)).DueDate.Should().BeNull();

        (await env.SetDueDateAsync([Guid.NewGuid()], due)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var other = await SeedTenantAsync();
        (await other.SetDueDateAsync([a1], due)).StatusCode.Should().Be(HttpStatusCode.NotFound, "başka kiracının ücreti görünmez");

        var reader = await env.NewHttpForAnotherUserAsync([PermissionCatalog.Charges.Read]);
        (await reader.PutAsJsonAsync("/api/v1/charges/due-date", new { ChargeIds = new[] { a1 }, DueDate = due }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Overdue_Report_Balance_And_Statement_Should_Use_The_Same_Rule()
    {
        var env = await SeedTenantAsync();
        var a = await env.SeedClientAsync("Aylin Acar");
        var b = await env.SeedClientAsync("Berk Bal");
        var c = await env.SeedClientAsync("Ceren Can");

        await env.SeedChargeAsync(a, 1000m, dueDate: Today.AddDays(-10));
        await env.SeedChargeAsync(a, 200m, dueDate: Today.AddDays(-3));
        await env.SeedChargeAsync(a, 300m, dueDate: Today);
        await env.SeedChargeAsync(a, 50m);
        var b1 = await env.SeedChargeAsync(b, 90m, dueDate: Today.AddDays(-1));
        await env.PayAsync(b, b1, 40m);
        var c1 = await env.SeedChargeAsync(c, 500m, dueDate: Today.AddDays(-20));
        await env.PayAsync(c, c1, 500m);

        var report = await env.GetReportAsync();
        report.TotalCount.Should().Be(2);
        report.TotalOverdueAmount.Should().Be(1250m);
        report.Items.Select(i => i.ClientId).Should().Equal(a, b);
        var first = report.Items[0];
        first.OverdueAmount.Should().Be(1200m);
        first.OverdueChargeCount.Should().Be(2);
        first.OldestDueDate.Should().Be(Today.AddDays(-10));
        first.DaysOverdue.Should().Be(10);
        report.Items[1].OverdueAmount.Should().Be(50m, "kısmi ödeme gecikmiş tutardan düşer");
        report.Items[1].DaysOverdue.Should().Be(1);

        (await env.GetReportAsync("minDaysOverdue=5")).Items.Select(i => i.ClientId).Should().Equal(a);
        (await env.GetReportAsync("search=" + Uri.EscapeDataString("berk"))).Items.Select(i => i.ClientId).Should().Equal(b);
        (await env.GetReportAsync("page=2&pageSize=1")).Items.Select(i => i.ClientId).Should().Equal(b);

        var balance = await env.GetBalanceAsync(a);
        balance.OverdueAmount.Should().Be(first.OverdueAmount);
        balance.OldestOverdueDueDate.Should().Be(first.OldestDueDate);
        (await env.GetBalanceAsync(c)).OverdueAmount.Should().Be(0m);

        var statement = (await env.Http.GetFromJsonAsync<ClientStatementDto>($"/api/v1/clients/{a}/statement"))!;
        statement.Lines.Where(l => l.Kind == ClientStatementLineKind.Charge).Select(l => l.DueDate)
            .Should().BeEquivalentTo(new DateOnly?[] { Today.AddDays(-10), Today.AddDays(-3), Today, null });

        var csv = await env.Http.GetAsync($"{ReportUrl}/export");
        csv.StatusCode.Should().Be(HttpStatusCode.OK);
        csv.Content.Headers.ContentDisposition!.FileNameStar.Should().StartWith("vadesi-gecen-borclar-").And.EndWith(".csv");
        var lines = Encoding.UTF8.GetString(await csv.Content.ReadAsByteArrayAsync()).TrimStart('﻿')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines[0].Should().StartWith("Müşteri;Telefon;Vadesi Geçen Tutar;Para Birimi;Vadesi Geçen Ücret Sayısı;En Eski Vade;Gecikme (Gün)");
        lines.Should().HaveCount(3);
        lines[1].Should().StartWith("Aylin Acar;").And.Contain("1200,00").And.Contain(Today.AddDays(-10).ToString("dd.MM.yyyy"));
        (await env.Http.GetAsync($"{ReportUrl}/export-xlsx")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Overdue_Report_Should_Validate_Filter_And_Require_Finance_Access()
    {
        var env = await SeedTenantAsync();

        var invalid = await env.Http.GetAsync($"{ReportUrl}?minDaysOverdue=0");
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(invalid)).Should().Be("OverdueCharges.MinDaysOverdueInvalid");

        var vet = await env.NewHttpForAnotherUserAsync([PermissionCatalog.Charges.Read]);
        (await vet.GetAsync(ReportUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "para raporu ödeme alma ya da kasa yetkisi ister");
        (await _factory.CreateClient().GetAsync(ReportUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- Kurulum ----

    private async Task<Env> SeedTenantAsync()
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);

        Guid tenantId;
        Guid clinicId;
        Guid userId;
        string email;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = new Tenant($"Vade-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
            db.Tenants.Add(tenant);
            db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Basic, DateTime.UtcNow, 14));
            var clinic = new Clinic(tenant.Id, $"Vade-{Guid.NewGuid():N}"[..14], "Izmir");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();

            (userId, email) = await Env.SeedUserAsync(db, hasher, tenant.Id, clinic.Id);
            tenantId = tenant.Id;
            clinicId = clinic.Id;
        }

        var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, email, AdminPermissions);
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new Env(_factory.Services, hasher, _factory.CreateClient, http, tenantId, clinicId, userId);
    }

    private sealed class Env(
        IServiceProvider services, IPasswordHasher hasher, Func<HttpClient> createClient, HttpClient http, Guid tenantId, Guid clinicId, Guid userId)
    {
        public HttpClient Http { get; } = http;
        public Guid TenantId { get; } = tenantId;
        public Guid ClinicId { get; } = clinicId;

        public static async Task<(Guid UserId, string Email)> SeedUserAsync(AppDbContext db, IPasswordHasher hasher, Guid tenantId, Guid clinicId)
        {
            var claim = await db.OperationClaims.SingleAsync(c => c.Name == "ClinicAdmin");
            var email = $"vade-user-{Guid.NewGuid():N}@example.com";
            var user = new User(email, hasher.Hash("123456"), DateTime.UtcNow);
            db.Users.Add(user);
            await db.SaveChangesAsync();

            db.UserOperationClaims.Add(new UserOperationClaim(user.Id, claim.Id));
            db.UserTenants.Add(new UserTenant(user.Id, tenantId, DateTime.UtcNow));
            db.UserClinics.Add(new UserClinic(user.Id, clinicId, DateTime.UtcNow));
            await db.SaveChangesAsync();
            return (user.Id, email);
        }

        public async Task<HttpClient> NewHttpForAnotherUserAsync(string[] permissions)
        {
            string email;
            await using (var scope = services.CreateSystemScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                (_, email) = await SeedUserAsync(db, hasher, TenantId, ClinicId);
            }

            var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(services, email, permissions);
            var client = createClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public Task<HttpResponseMessage> SetDueDateAsync(Guid[] chargeIds, DateOnly? dueDate)
            => Http.PutAsJsonAsync("/api/v1/charges/due-date", new { ChargeIds = chargeIds, DueDate = dueDate });

        public async Task<ChargeDto> GetChargeAsync(Guid id) => (await Http.GetFromJsonAsync<ChargeDto>($"/api/v1/charges/{id}"))!;

        public async Task<OverdueChargesReportResultDto> GetReportAsync(string? query = null)
        {
            var response = await Http.GetAsync(query is null ? ReportUrl : $"{ReportUrl}?{query}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await response.Content.ReadFromJsonAsync<OverdueChargesReportResultDto>())!;
        }

        public async Task<ClientBalanceDto> GetBalanceAsync(Guid clientId)
            => (await Http.GetFromJsonAsync<ClientBalanceDto>($"/api/v1/clients/{clientId}/balance"))!;

        public async Task PayAsync(Guid clientId, Guid chargeId, decimal amount)
        {
            var response = await Http.PostAsJsonAsync("/api/v1/payments", new
            {
                ClinicId,
                ClientId = clientId,
                Amount = amount,
                Currency = "TRY",
                Method = PaymentMethod.Cash,
                PaidAtUtc = DateTime.UtcNow.AddMinutes(-1),
                RequestId = Guid.NewGuid(),
                Allocations = new[] { new { ChargeId = chargeId, Amount = amount } },
            });
            response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        public async Task<Guid> SeedClientAsync(string name)
        {
            await using var scope = services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var client = new Client(TenantId, name, DateTime.UtcNow, $"90555{Interlocked.Increment(ref _phoneSeed):D7}");
            db.Clients.Add(client);
            await db.SaveChangesAsync();
            return client.Id;
        }

        /// <summary>Geçmiş vade domain'de verilemez (M7 K2); gecikmiş borç kurmak için sütun doğrudan yazılır.</summary>
        public async Task<Guid> SeedChargeAsync(Guid clientId, decimal amount, DateOnly? dueDate = null)
        {
            await using var scope = services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var charge = Charge.Create(TenantId, ClinicId, clientId, null, null, null, "Seed ucret", 1m, amount, userId, DateTime.UtcNow, null).Value!;
            db.Charges.Add(charge);
            if (dueDate.HasValue)
                db.Entry(charge).Property(c => c.DueDate).CurrentValue = dueDate;
            await db.SaveChangesAsync();
            return charge.Id;
        }

        public async Task<int> CountChargesAsync(Guid clientId)
        {
            await using var scope = services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.Charges.CountAsync(c => c.TenantId == TenantId && c.ClientId == clientId);
        }
    }
}

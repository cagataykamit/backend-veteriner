using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clients.Contracts.Dtos;
using Backend.Veteriner.Application.Clients.Queries.GetWhatsAppLink;
using Backend.Veteriner.Application.Clients.Statements;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Outbox;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Clients;

/// <summary>
/// Müşteri hesap ekstresi (M4) uçtan uca: HTTP + gerçek SQL Server (LocalDB). Yürüyen bakiye ve bakiye ucuyla eşitlik, açılış
/// bakiyesi, PDF, ekli e-postanın outbox'a yazılması, WhatsApp bakiye özeti, yetki ve kiracı yalıtımı.
/// </summary>
[Collection("pilot-smoke-api")]
public sealed class ClientStatementIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] StatementPermissions =
    [
        PermissionCatalog.Payments.Read,
        PermissionCatalog.Payments.Create,
        PermissionCatalog.Charges.Read,
        PermissionCatalog.Clients.Read,
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly CustomWebApplicationFactory _factory;

    public ClientStatementIntegrationTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Statement_Should_Run_Balance_And_Close_On_Balance_Outstanding()
    {
        var ctx = await SeedAsync();
        var chargeId = await ctx.SeedChargeAsync(1000m, DateTime.UtcNow.AddMinutes(-10));
        (await ctx.PayAsync(400m, chargeId)).StatusCode.Should().Be(HttpStatusCode.Created);
        await ctx.SeedChargeAsync(250m, DateTime.UtcNow.AddMinutes(-1));

        var statement = await ctx.GetStatementAsync(string.Empty);

        statement.From.Should().BeNull();
        statement.OpeningBalance.Should().Be(0m);
        statement.Lines.Select(l => (l.Kind, l.Debit, l.Credit, l.Balance)).Should().Equal(
            (ClientStatementLineKind.Charge, 1000m, 0m, 1000m),
            (ClientStatementLineKind.Payment, 0m, 400m, 600m),
            (ClientStatementLineKind.Charge, 250m, 0m, 850m));
        statement.DebitTotal.Should().Be(1250m);
        statement.CreditTotal.Should().Be(400m);
        statement.ClosingBalance.Should().Be(850m);

        var balance = (await ctx.Http.GetFromJsonAsync<ClientBalanceDto>($"/api/v1/clients/{ctx.ClientId}/balance"))!;
        statement.ClosingBalance.Should().Be(balance.OutstandingAmount - balance.CreditBalance - balance.UnallocatedPayments.TotalAmount);
    }

    [Fact]
    public async Task Statement_From_Tomorrow_Should_Carry_Everything_As_Opening_Balance()
    {
        var ctx = await SeedAsync();
        await ctx.SeedChargeAsync(300m, DateTime.UtcNow.AddMinutes(-5));
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2));

        var statement = await ctx.GetStatementAsync($"?from={tomorrow:yyyy-MM-dd}&to={tomorrow:yyyy-MM-dd}");

        statement.OpeningBalance.Should().Be(300m);
        statement.Lines.Should().BeEmpty();
        statement.ClosingBalance.Should().Be(300m);
    }

    [Fact]
    public async Task Statement_From_After_To_Should_Return_400()
    {
        var ctx = await SeedAsync();

        var response = await ctx.Http.GetAsync($"/api/v1/clients/{ctx.ClientId}/statement?from=2026-05-02&to=2026-05-01");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ClientStatements.Validation");
    }

    [Fact]
    public async Task Pdf_Should_Return_A_Pdf_File()
    {
        var ctx = await SeedAsync();
        await ctx.SeedChargeAsync(120m, DateTime.UtcNow.AddMinutes(-5));

        var response = await ctx.Http.GetAsync($"/api/v1/clients/{ctx.ClientId}/statement/pdf?from=2026-01-01");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        response.Content.Headers.ContentDisposition!.FileName.Should().Contain("hesap-ekstresi-2026-01-01-");
        var bytes = await response.Content.ReadAsByteArrayAsync();
        System.Text.Encoding.ASCII.GetString(bytes, 0, 5).Should().Be("%PDF-");
    }

    [Fact]
    public async Task Send_Email_Should_Enqueue_Email_With_Pdf_Attachment()
    {
        var ctx = await SeedAsync(clientEmail: $"stmt-{Guid.NewGuid():N}@example.com");
        await ctx.SeedChargeAsync(75m, DateTime.UtcNow.AddMinutes(-5));

        var response = await ctx.Http.PostAsJsonAsync($"/api/v1/clients/{ctx.ClientId}/statement/send-email", new { From = "2026-01-01" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await response.Content.ReadFromJsonAsync<ClientStatementEmailResultDto>())!;
        result.MaskedEmail.Should().Contain("***@example.com");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payload = await db.OutboxMessages.AsNoTracking()
            .Where(m => m.Type == "Email" && m.Payload.Contains(ctx.ClientEmail!))
            .Select(m => m.Payload)
            .SingleAsync();
        var email = JsonSerializer.Deserialize<EmailOutboxPayload>(payload, Json)!;
        var attachment = email.Attachments.Should().ContainSingle().Subject;
        attachment.ContentType.Should().Be("application/pdf");
        attachment.FileName.Should().StartWith("hesap-ekstresi-2026-01-01-");
        System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(attachment.ContentBase64), 0, 5).Should().Be("%PDF-");
        email.Body.Should().Contain("75,00 TL borç");
    }

    [Fact]
    public async Task Send_Email_Without_Client_Email_Should_Return_400()
    {
        var ctx = await SeedAsync();

        var response = await ctx.Http.PostAsJsonAsync($"/api/v1/clients/{ctx.ClientId}/statement/send-email", new { });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ClientStatements.ClientEmailMissing");
    }

    [Fact]
    public async Task WhatsApp_Balance_Summary_Should_Carry_Current_Balance()
    {
        var ctx = await SeedAsync();
        await ctx.SeedChargeAsync(1250m, DateTime.UtcNow.AddMinutes(-5));

        var link = (await ctx.Http.GetFromJsonAsync<ClientWhatsAppLinkDto>(
            $"/api/v1/clients/{ctx.ClientId}/whatsapp-link?kind={WhatsAppLinkKind.BalanceSummary}"))!;

        link.Text.Should().Contain("1.250,00 TL borç");
        link.Url.Should().StartWith("https://wa.me/905551110077?text=");
    }

    [Fact]
    public async Task Without_Payments_Read_Should_Return_403_For_Statement_And_Balance_Summary()
    {
        var ctx = await SeedAsync();
        var http = await ctx.NewHttpForAnotherUserAsync([PermissionCatalog.Charges.Read, PermissionCatalog.Clients.Read]);

        (await http.GetAsync($"/api/v1/clients/{ctx.ClientId}/statement")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await http.GetAsync($"/api/v1/clients/{ctx.ClientId}/statement/pdf")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await http.GetAsync($"/api/v1/clients/{ctx.ClientId}/whatsapp-link?kind=BalanceSummary"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Other_Tenant_Client_Should_Return_404()
    {
        var ctx = await SeedAsync();
        var foreignClientId = await ctx.SeedForeignTenantClientAsync();

        (await ctx.Http.GetAsync($"/api/v1/clients/{foreignClientId}/statement")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---- Kurulum ----

    private async Task<StatementTestContext> SeedAsync(string? clientEmail = null)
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
            var tenant = await db.Tenants.SingleAsync(t => t.Name == DataSeeder.DefaultTenantName);
            var clinic = new Clinic(tenant.Id, $"Stm-{Guid.NewGuid():N}"[..14], "Izmir");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();

            (userId, email) = await StatementTestContext.SeedUserAsync(db, hasher, tenant.Id, clinic.Id);
            tenantId = tenant.Id;
            clinicId = clinic.Id;
        }

        var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, email, StatementPermissions);
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var ctx = new StatementTestContext(_factory.Services, hasher, _factory.CreateClient, http, tenantId, clinicId, userId)
        {
            ClientEmail = clientEmail,
        };
        ctx.ClientId = await ctx.SeedClientAsync();
        return ctx;
    }

    private sealed class StatementTestContext
    {
        private readonly IServiceProvider _services;
        private readonly IPasswordHasher _hasher;
        private readonly Func<HttpClient> _createClient;

        public StatementTestContext(
            IServiceProvider services, IPasswordHasher hasher, Func<HttpClient> createClient, HttpClient http, Guid tenantId, Guid clinicId, Guid userId)
        {
            _services = services;
            _hasher = hasher;
            _createClient = createClient;
            Http = http;
            TenantId = tenantId;
            ClinicId = clinicId;
            UserId = userId;
        }

        public HttpClient Http { get; }
        public Guid TenantId { get; }
        public Guid ClinicId { get; }
        public Guid UserId { get; }
        public Guid ClientId { get; set; }
        public string? ClientEmail { get; init; }

        public static async Task<(Guid UserId, string Email)> SeedUserAsync(AppDbContext db, IPasswordHasher hasher, Guid tenantId, Guid clinicId)
        {
            var claim = await db.OperationClaims.SingleAsync(c => c.Name == "ClinicAdmin");
            var email = $"stm-user-{Guid.NewGuid():N}@example.com";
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
            await using (var scope = _services.CreateSystemScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                (_, email) = await SeedUserAsync(db, _hasher, TenantId, ClinicId);
            }

            var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_services, email, permissions);
            var http = _createClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return http;
        }

        public async Task<ClientStatementDto> GetStatementAsync(string query)
            => (await Http.GetFromJsonAsync<ClientStatementDto>($"/api/v1/clients/{ClientId}/statement{query}"))!;

        public Task<HttpResponseMessage> PayAsync(decimal amount, Guid chargeId)
            => Http.PostAsJsonAsync("/api/v1/payments", new
            {
                ClinicId,
                ClientId,
                Amount = amount,
                Currency = "TRY",
                Method = PaymentMethod.Cash,
                PaidAtUtc = DateTime.UtcNow.AddMinutes(-2),
                RequestId = Guid.NewGuid(),
                Allocations = new[] { new { ChargeId = chargeId, Amount = amount } },
            });

        public async Task<Guid> SeedClientAsync()
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var client = new Client(TenantId, $"SClient-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110077", ClientEmail);
            db.Clients.Add(client);
            await db.SaveChangesAsync();
            return client.Id;
        }

        public async Task<Guid> SeedChargeAsync(decimal amount, DateTime createdAtUtc)
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var charge = Charge.Create(
                    TenantId, ClinicId, ClientId, null, null, null, "Seed ucret", 1m, amount, UserId, createdAtUtc, null)
                .Value!;
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            return charge.Id;
        }

        public async Task<Guid> SeedForeignTenantClientAsync()
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = new Tenant($"Foreign-{Guid.NewGuid():N}"[..16], DateTime.UtcNow);
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
            var client = new Client(tenant.Id, $"FClient-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110099");
            db.Clients.Add(client);
            await db.SaveChangesAsync();
            return client.Id;
        }
    }
}

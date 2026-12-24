using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Constants;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Tenants;

/// <summary>
/// Kiracı listesi ve başka kiracının kaydı platform yüzeyidir (docs/BACKEND-CONTRACT-STANDARD.md §26.3): işletme yöneticisi
/// <c>Tenants.Read</c> iznine sahip olsa da platformdaki öteki işletmeleri göremez.
/// </summary>
public sealed class TenantDirectoryAccessIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public TenantDirectoryAccessIntegrationTests(CustomWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Tenant_Directory_Should_Be_Visible_Only_To_Platform_Admin()
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var own = new Tenant($"Dizin-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
        var other = new Tenant($"Dizin-{Guid.NewGuid():N}"[..18], DateTime.UtcNow);
        db.AddRange(own, other);
        await db.SaveChangesAsync();

        var tenantAdmin = Client(await IntegrationTestAuthHelper.SeedTenantWideAdminAndIssueTokenAsync(
            db, jwt, hasher, own.Id, [PermissionCatalog.Tenants.Read]));
        (await tenantAdmin.GetAsync("/api/v1/tenants?pageSize=200")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await tenantAdmin.GetAsync($"/api/v1/tenants/{other.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (platformToken, _, _) = jwt.Create(
            Guid.NewGuid(), $"destek-{Guid.NewGuid():N}@example.com", Array.Empty<string>(),
            [new Claim(VeterinerClaims.PlatformAdmin, bool.TrueString)]);
        var platformAdmin = Client(platformToken);
        (await platformAdmin.GetAsync("/api/v1/tenants")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await platformAdmin.GetAsync($"/api/v1/tenants/{other.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private HttpClient Client(string token)
    {
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }
}

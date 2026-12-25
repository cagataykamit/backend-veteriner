using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Infrastructure.Persistence;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Tenants;

/// <summary>
/// Tam test 2026-11-22 kararı: klinik yöneticisi (ClinicAdmin) kendi kliniğine personel davet eder; başka kliniğe ve işletme yöneticisi
/// (Admin) rolüyle davet edemez, kurum ayarlarını değiştiremez (<see cref="TenantMemberManagementAccess"/>).
/// </summary>
public sealed class ClinicAdminInviteIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public ClinicAdminInviteIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task ClinicAdmin_Should_Invite_Only_To_Own_Clinic_And_Not_As_Tenant_Admin()
    {
        Guid tenantId, ownClinicId, otherClinicId, vetClaimId, adminClaimId;
        var email = $"clinic-admin-{Guid.NewGuid():N}@example.com";
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var now = DateTime.UtcNow;
            var tenant = new Tenant($"KY Kiracı {Guid.NewGuid():N}"[..24], now);
            var own = new Clinic(tenant.Id, "Merkez", "İzmir");
            var other = new Clinic(tenant.Id, "Şube", "Bursa");
            var user = new User(email, hasher.Hash("123456"), now);
            db.AddRange(tenant, own, other, user);
            db.UserTenants.Add(new UserTenant(user.Id, tenant.Id, now));
            db.UserClinics.Add(new UserClinic(user.Id, own.Id, now));
            db.UserOperationClaims.Add(new UserOperationClaim(user.Id, (await db.OperationClaims.SingleAsync(c => c.Name == "ClinicAdmin")).Id));
            db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Premium, now, 14));
            await db.SaveChangesAsync();
            (tenantId, ownClinicId, otherClinicId) = (tenant.Id, own.Id, other.Id);
            vetClaimId = (await db.OperationClaims.SingleAsync(c => c.Name == "Veteriner")).Id;
            adminClaimId = (await db.OperationClaims.SingleAsync(c => c.Name == "Admin")).Id;
        }

        var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, email, [PermissionCatalog.Tenants.InviteCreate]);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Task<HttpResponseMessage> InviteAsync(Guid clinicId, Guid claimId) => _client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/invites", new { email = $"ky-{Guid.NewGuid():N}@example.com", clinicId, operationClaimId = claimId });

        (await InviteAsync(ownClinicId, vetClaimId)).StatusCode.Should().Be(HttpStatusCode.OK);

        var otherClinic = await InviteAsync(otherClinicId, vetClaimId);
        otherClinic.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await IntegrationTestProblemDetails.ReadCodeAsync(otherClinic)).Should().Be(TenantMemberManagementAccess.ClinicAccessDeniedCode);

        var asAdmin = await InviteAsync(ownClinicId, adminClaimId);
        asAdmin.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await IntegrationTestProblemDetails.ReadCodeAsync(asAdmin)).Should().Be(TenantMemberManagementAccess.RoleNotAssignableCode);

        var roles = await _client.GetFromJsonAsync<List<AssignableRole>>($"/api/v1/tenants/{tenantId}/assignable-operation-claims");
        roles!.Select(r => r.OperationClaimName).Should().NotContain("Admin").And.Contain("Veteriner");

        var settings = await _client.PutAsJsonAsync($"/api/v1/tenants/{tenantId}/settings", new { name = $"Yeni Ad {Guid.NewGuid():N}"[..20] });
        settings.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ClinicAdmin_Should_Not_Manage_Members_Of_Other_Clinics()
    {
        Guid tenantId, vetClaimId, secretaryClaimId, ownVetId, otherVetId, sharedVetId;
        var email = $"clinic-admin-{Guid.NewGuid():N}@example.com";
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var now = DateTime.UtcNow;
            var tenant = new Tenant($"KY Üye {Guid.NewGuid():N}"[..24], now);
            var own = new Clinic(tenant.Id, "Merkez", "İzmir");
            var other = new Clinic(tenant.Id, "Şube", "Bursa");
            db.AddRange(tenant, own, other);
            db.TenantSubscriptions.Add(TenantSubscription.StartTrial(tenant.Id, SubscriptionPlanCode.Premium, now, 14));
            vetClaimId = (await db.OperationClaims.SingleAsync(c => c.Name == "Veteriner")).Id;
            secretaryClaimId = (await db.OperationClaims.SingleAsync(c => c.Name == "Sekreter")).Id;
            var clinicAdminClaimId = (await db.OperationClaims.SingleAsync(c => c.Name == "ClinicAdmin")).Id;

            Guid AddMember(string mail, Guid claimId, params Guid[] clinicIds)
            {
                var user = new User(mail, hasher.Hash("123456"), now);
                db.Users.Add(user);
                db.UserTenants.Add(new UserTenant(user.Id, tenant.Id, now));
                db.UserOperationClaims.Add(new UserOperationClaim(user.Id, claimId));
                foreach (var clinicId in clinicIds)
                    db.UserClinics.Add(new UserClinic(user.Id, clinicId, now));
                return user.Id;
            }

            AddMember(email, clinicAdminClaimId, own.Id);
            ownVetId = AddMember($"vet-{Guid.NewGuid():N}@example.com", vetClaimId, own.Id);
            otherVetId = AddMember($"vet-{Guid.NewGuid():N}@example.com", vetClaimId, other.Id);
            sharedVetId = AddMember($"vet-{Guid.NewGuid():N}@example.com", vetClaimId, own.Id, other.Id);
            await db.SaveChangesAsync();
            tenantId = tenant.Id;
        }

        var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(_factory.Services, email, [PermissionCatalog.Tenants.InviteCreate]);
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        string Member(Guid id) => $"/api/v1/tenants/{tenantId}/members/{id}";

        // Rol ve üyelik kişiye bağlıdır: başka klinikte de çalışan üyede işlem o kliniği de etkiler.
        foreach (var memberId in new[] { otherVetId, sharedVetId })
        {
            foreach (var response in new[]
                     {
                         await http.PostAsync($"{Member(memberId)}/roles/{secretaryClaimId}", null),
                         await http.DeleteAsync($"{Member(memberId)}/roles/{vetClaimId}"),
                         await http.DeleteAsync(Member(memberId)),
                     })
            {
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
                (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be(TenantMemberManagementAccess.ClinicAccessDeniedCode);
            }
        }

        (await http.PostAsync($"{Member(ownVetId)}/roles/{secretaryClaimId}", null)).IsSuccessStatusCode.Should().BeTrue();
        (await http.DeleteAsync($"{Member(ownVetId)}/roles/{vetClaimId}")).IsSuccessStatusCode.Should().BeTrue();
    }

    private sealed record AssignableRole(Guid OperationClaimId, string OperationClaimName);
}

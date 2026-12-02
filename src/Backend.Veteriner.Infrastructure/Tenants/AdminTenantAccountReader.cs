using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Tenants.Accounts;
using Backend.Veteriner.Application.Tenants.Closure;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Tenants;

/// <summary>
/// Klinik hesaplarının kayıt bilgisi (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md §9): kiracı, abonelik, aktivasyon, ilk doğrulanmış
/// tahsilat, sahip, ilk klinik, faturalama profili, kayıt kimliği ve indirim kodu. Kiracılar arası okuma (sistem kapsamı); her tablo için tek sorgu, birleştirme
/// bellekte. Yalnız okur; durum ve filtre kuralı Application'dadır.
/// </summary>
public sealed class AdminTenantAccountReader : IAdminTenantAccountReader
{
    private readonly AppDbContext _db;
    private readonly ITenantScope _tenantScope;
    private readonly ITenantClosureFacts _facts;

    public AdminTenantAccountReader(AppDbContext db, ITenantScope tenantScope, ITenantClosureFacts facts)
    {
        _db = db;
        _tenantScope = tenantScope;
        _facts = facts;
    }

    public async Task<IReadOnlyList<AdminTenantAccountRow>> ListAsync(Guid? tenantId, CancellationToken ct)
    {
        var admins = await _facts.GetPlatformAdminUserIdsAsync(ct);

        using var system = _tenantScope.AsSystem();
        var tenants = await _db.Tenants.AsNoTracking()
            .Where(t => t.Name != Tenant.PlatformTenantName && (tenantId == null || t.Id == tenantId))
            .ToListAsync(ct);
        if (tenants.Count == 0)
            return [];

        var ids = tenants.Select(t => t.Id).ToList();

        var subscriptions = (await _db.TenantSubscriptions.AsNoTracking().Where(s => ids.Contains(s.TenantId)).ToListAsync(ct))
            .GroupBy(s => s.TenantId).ToDictionary(g => g.Key, g => g.First());
        var activations = (await _db.TenantActivations.AsNoTracking().Where(a => ids.Contains(a.TenantId)).ToListAsync(ct))
            .ToDictionary(a => a.TenantId);
        var collections = (await _db.BillingCheckoutSessions.AsNoTracking()
                .Where(BillingCheckoutSession.IsVerifiedCollection)
                .Where(c => ids.Contains(c.TenantId))
                .GroupBy(c => c.TenantId)
                .Select(g => new { TenantId = g.Key, FirstAtUtc = g.Min(c => c.CompletedAtUtc) })
                .ToListAsync(ct))
            .ToDictionary(c => c.TenantId, c => c.FirstAtUtc);

        // Sahip: kiracıya ilk katılan üye (kaydı açan kişi); platform yöneticileri hariç.
        var owners = (await (
                    from ut in _db.UserTenants.AsNoTracking()
                    where ids.Contains(ut.TenantId) && !admins.Contains(ut.UserId)
                    join u in _db.Users.AsNoTracking() on ut.UserId equals u.Id
                    select new { ut.TenantId, ut.CreatedAtUtc, u.Email, u.DisplayName })
                .ToListAsync(ct))
            .GroupBy(x => x.TenantId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.CreatedAtUtc).First());

        // İlk klinik: kliniğin ilk üyelik kaydı en eski olan (kayıtta açılan klinik); klinik tablosunda oluşturma anı yoktur.
        var clinics = (await (
                    from c in _db.Clinics.AsNoTracking()
                    where ids.Contains(c.TenantId)
                    select new
                    {
                        c.TenantId,
                        c.City,
                        c.Phone,
                        FirstMemberAtUtc = _db.UserClinics.Where(uc => uc.ClinicId == c.Id).Min(uc => (DateTime?)uc.CreatedAtUtc),
                    })
                .ToListAsync(ct))
            .GroupBy(x => x.TenantId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.FirstMemberAtUtc ?? DateTime.MaxValue).First());

        var profiles = (await _db.TenantBillingProfiles.AsNoTracking()
                .Where(p => ids.Contains(p.TenantId))
                .Select(p => new { p.TenantId, p.CompanyPhone, p.TaxNumber })
                .ToListAsync(ct))
            .GroupBy(p => p.TenantId).ToDictionary(g => g.Key, g => g.First());
        var signupTaxNumbers = (await _db.TrialSignupIdentities.AsNoTracking()
                .Where(i => ids.Contains(i.TrialTenantId) && i.TaxIdentityNumber != null)
                .Select(i => new { i.TrialTenantId, i.TaxIdentityNumber })
                .ToListAsync(ct))
            .GroupBy(i => i.TrialTenantId).ToDictionary(g => g.Key, g => g.First().TaxIdentityNumber);
        var codes = (await _db.Set<DiscountRedemption>().AsNoTracking()
                .Where(r => ids.Contains(r.TenantId))
                .Select(r => new { r.TenantId, r.Code })
                .ToListAsync(ct))
            .GroupBy(r => r.TenantId).ToDictionary(g => g.Key, g => g.First().Code);

        return tenants
            .Select(t =>
            {
                var owner = owners.GetValueOrDefault(t.Id);
                var clinic = clinics.GetValueOrDefault(t.Id);
                var profile = profiles.GetValueOrDefault(t.Id);
                return new AdminTenantAccountRow(
                    t,
                    subscriptions.GetValueOrDefault(t.Id),
                    activations.GetValueOrDefault(t.Id),
                    collections.GetValueOrDefault(t.Id),
                    Clean(owner?.DisplayName),
                    owner?.Email,
                    Clean(profile?.CompanyPhone) ?? Clean(clinic?.Phone),
                    Clean(clinic?.City),
                    Clean(profile?.TaxNumber) ?? Clean(signupTaxNumbers.GetValueOrDefault(t.Id)),
                    codes.GetValueOrDefault(t.Id));
            })
            .ToList();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

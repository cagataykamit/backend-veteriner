using System.Globalization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Tenants.Owners;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.ClinicSites;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.ClinicSites;

/// <summary>Liste filtresi (§4.1): hakkı biten, yayında, taslak.</summary>
public enum AdminClinicSiteState
{
    All,
    Exhausted,
    Published,
    Draft
}

public sealed record AdminClinicSiteListItemDto(
    Guid SiteId,
    Guid TenantId,
    string TenantName,
    Guid ClinicId,
    string ClinicName,
    string Slug,
    IReadOnlyList<string> PreviousSlugs,
    int AddressChangesUsed,
    int AddressChangesTotal,
    int AddressChangesGranted,
    int AddressChangesRemaining,
    bool IsPublished,
    bool IsTemporarilyClosed,
    TenantOwnerDto? Owner,
    DateTime? LastAddressChangeAtUtc,
    DateTime UpdatedAtUtc);

/// <summary>
/// Destek: klinik sitesi olan bütün klinikler, adresleri ve değiştirme hakları (ADR-045 K10; CLINIC_SITE_API_CONTRACT.md §4.1). Yalnız
/// platform yöneticisi, kiracılar arası. Arama metni hedefe yazılmaz (istek yükünde durur).
/// </summary>
public sealed record GetAdminClinicSitesQuery(string? Search, AdminClinicSiteState State, int Page, int PageSize)
    : IRequest<Result<PagedResult<AdminClinicSiteListItemDto>>>, IAuditableRequest
{
    public const int MaxPageSize = 200;

    public string AuditAction => "ClinicSites.Admin.List";
    public string? AuditTarget => $"State={State};Search={(string.IsNullOrWhiteSpace(Search) ? "no" : "yes")}";
}

public sealed class GetAdminClinicSitesQueryValidator : AbstractValidator<GetAdminClinicSitesQuery>
{
    public GetAdminClinicSitesQueryValidator()
    {
        RuleFor(x => x.State).IsInEnum();
        RuleFor(x => x.Search).MaximumLength(200);
    }
}

/// <summary>
/// Site sayısı küçüktür (klinik başına bir site): satırlar projeksiyonla bir kez okunur, arama ve filtre bellekte yapılır. Kalan hak
/// kuralı <see cref="ClinicSite.RemainingAddressChanges"/>, sahip tanımı <see cref="ITenantOwnerDirectory"/>.
/// </summary>
public sealed class GetAdminClinicSitesQueryHandler
    : IRequestHandler<GetAdminClinicSitesQuery, Result<PagedResult<AdminClinicSiteListItemDto>>>
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly StringComparer TurkishOrder = StringComparer.Create(Turkish, ignoreCase: true);

    /// <summary>Panelde gösterilen bağlantının yolu; yapıştırılan bağlantıda bu kısımdan sonrası aranır.</summary>
    private const string PublicPathMarker = "/k/";

    private readonly IReadRepository<ClinicSite> _sites;
    private readonly IReadRepository<ClinicSiteAddress> _addresses;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly ITenantOwnerDirectory _owners;

    public GetAdminClinicSitesQueryHandler(
        IReadRepository<ClinicSite> sites,
        IReadRepository<ClinicSiteAddress> addresses,
        IReadRepository<Clinic> clinics,
        IReadRepository<Tenant> tenants,
        ITenantOwnerDirectory owners)
    {
        _sites = sites;
        _addresses = addresses;
        _clinics = clinics;
        _tenants = tenants;
        _owners = owners;
    }

    public async ValueTask<Result<PagedResult<AdminClinicSiteListItemDto>>> Handle(GetAdminClinicSitesQuery request, CancellationToken ct)
    {
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, GetAdminClinicSitesQuery.MaxPageSize);

        var sites = await _sites.ListAsync(new AdminClinicSiteRowsSpec(), ct);
        if (sites.Count == 0)
            return Result<PagedResult<AdminClinicSiteListItemDto>>.Success(PagedResult<AdminClinicSiteListItemDto>.Create([], 0, page, pageSize));

        var siteIds = sites.Select(s => s.Id).ToList();
        var tenantIds = sites.Select(s => s.TenantId).Distinct().ToList();
        var retired = (await _addresses.ListAsync(new RetiredClinicSiteAddressesSpec(siteIds), ct)).ToLookup(a => a.SiteId);
        var clinicNames = (await _clinics.ListAsync(new ClinicNamesByIdsSpec(sites.Select(s => s.ClinicId).Distinct().ToList()), ct))
            .ToDictionary(c => c.Id, c => c.Name);
        var tenantNames = (await _tenants.ListAsync(new TenantNamesByIdsSpec(tenantIds), ct)).ToDictionary(t => t.Id, t => t.Name);
        var owners = await _owners.GetOwnersAsync(tenantIds, ct);

        var term = SearchTerm(request.Search);
        var items = sites
            .Select(s => ToDto(s, retired[s.Id], clinicNames, tenantNames, owners))
            .Where(i => Matches(i, request.State) && (term is null || Matches(i, term)))
            .OrderBy(i => i.TenantName, TurkishOrder)
            .ThenBy(i => i.ClinicName, TurkishOrder)
            .ThenBy(i => i.Slug, StringComparer.Ordinal)
            .ToList();

        var pageItems = items.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Result<PagedResult<AdminClinicSiteListItemDto>>.Success(PagedResult<AdminClinicSiteListItemDto>.Create(pageItems, items.Count, page, pageSize));
    }

    private static AdminClinicSiteListItemDto ToDto(
        AdminClinicSiteRow s,
        IEnumerable<RetiredAddressRow> retired,
        IReadOnlyDictionary<Guid, string> clinicNames,
        IReadOnlyDictionary<Guid, string> tenantNames,
        IReadOnlyDictionary<Guid, TenantOwnerDto> owners)
    {
        var previous = retired.OrderByDescending(a => a.RetiredAtUtc).ToList();
        return new AdminClinicSiteListItemDto(
            s.Id,
            s.TenantId,
            tenantNames.GetValueOrDefault(s.TenantId, string.Empty),
            s.ClinicId,
            clinicNames.GetValueOrDefault(s.ClinicId, string.Empty),
            s.Slug,
            previous.Select(a => a.Slug).ToList(),
            s.AddressChangesUsed,
            ClinicSite.TotalAddressChanges(s.AddressChangesGranted),
            s.AddressChangesGranted,
            ClinicSite.RemainingAddressChanges(s.AddressChangesUsed, s.AddressChangesGranted),
            s.PublishedVersionNumber is not null,
            s.IsTemporarilyClosed,
            owners.GetValueOrDefault(s.TenantId),
            previous.FirstOrDefault()?.RetiredAtUtc,
            s.UpdatedAtUtc ?? s.CreatedAtUtc);
    }

    private static bool Matches(AdminClinicSiteListItemDto i, AdminClinicSiteState state) => state switch
    {
        AdminClinicSiteState.Exhausted => i.IsPublished && i.AddressChangesRemaining == 0,
        AdminClinicSiteState.Published => i.IsPublished,
        AdminClinicSiteState.Draft => !i.IsPublished,
        _ => true
    };

    /// <summary>
    /// Adlar Türkçe kuralla (İ/i, I/ı); adres ve e-posta ASCII'dir, kültürden bağımsız karşılaştırılır. Türkçe kuralda "I" "ı"
    /// sayıldığından büyük harfle yazılan "ADMIN@…" aksi halde "admin@…" ile eşleşmezdi.
    /// </summary>
    private static bool Matches(AdminClinicSiteListItemDto i, string term)
        => ContainsName(i.TenantName, term)
           || ContainsName(i.ClinicName, term)
           || ContainsName(i.Owner?.Name, term)
           || ContainsAscii(i.Slug, term)
           || i.PreviousSlugs.Any(p => ContainsAscii(p, term))
           || ContainsAscii(i.Owner?.Email, term);

    private static bool ContainsName(string? value, string term)
        => value is not null && Turkish.CompareInfo.IndexOf(value, term, CompareOptions.IgnoreCase) >= 0;

    private static bool ContainsAscii(string? value, string term)
        => value is not null && value.Contains(term, StringComparison.OrdinalIgnoreCase);

    private static string? SearchTerm(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return null;

        var term = search.Trim();
        var marker = term.IndexOf(PublicPathMarker, StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
            term = term[(marker + PublicPathMarker.Length)..].Trim('/', ' ');

        return term.Length == 0 ? null : term;
    }
}

internal sealed record AdminClinicSiteRow(
    Guid Id,
    Guid TenantId,
    Guid ClinicId,
    string Slug,
    int? PublishedVersionNumber,
    bool IsTemporarilyClosed,
    int AddressChangesUsed,
    int AddressChangesGranted,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

/// <summary>Taslak yapılandırması okunmaz; yalnız listedeki alanlar.</summary>
internal sealed class AdminClinicSiteRowsSpec : Specification<ClinicSite, AdminClinicSiteRow>
{
    public AdminClinicSiteRowsSpec()
    {
        Query.AsNoTracking();
        Query.Select(s => new AdminClinicSiteRow(
            s.Id, s.TenantId, s.ClinicId, s.Slug, s.PublishedVersionNumber, s.IsTemporarilyClosed,
            s.AddressChangesUsed, s.AddressChangesGranted, s.CreatedAtUtc, s.UpdatedAtUtc));
    }
}

internal sealed record RetiredAddressRow(Guid SiteId, string Slug, DateTime RetiredAtUtc);

internal sealed class RetiredClinicSiteAddressesSpec : Specification<ClinicSiteAddress, RetiredAddressRow>
{
    public RetiredClinicSiteAddressesSpec(IReadOnlyCollection<Guid> siteIds)
    {
        Query.AsNoTracking();
        Query.Where(a => siteIds.Contains(a.SiteId) && a.RetiredAtUtc != null);
        Query.Select(a => new RetiredAddressRow(a.SiteId, a.Slug, a.RetiredAtUtc!.Value));
    }
}

internal sealed class ClinicNamesByIdsSpec : Specification<Clinic, IdName>
{
    public ClinicNamesByIdsSpec(IReadOnlyCollection<Guid> ids)
    {
        Query.AsNoTracking();
        Query.Where(c => ids.Contains(c.Id));
        Query.Select(c => new IdName(c.Id, c.Name));
    }
}

internal sealed class TenantNamesByIdsSpec : Specification<Tenant, IdName>
{
    public TenantNamesByIdsSpec(IReadOnlyCollection<Guid> ids)
    {
        Query.AsNoTracking();
        Query.Where(t => ids.Contains(t.Id));
        Query.Select(t => new IdName(t.Id, t.Name));
    }
}

internal sealed record IdName(Guid Id, string Name);

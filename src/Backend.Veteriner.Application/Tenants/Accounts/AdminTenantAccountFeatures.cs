using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Csv;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Tenants.Activation;
using Backend.Veteriner.Application.Tenants.Closure;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Mediator;

namespace Backend.Veteriner.Application.Tenants.Accounts;

// Platform yöneticisi: klinik hesapları listesi, kayıt bilgileri, VKN/TCKN okuma, CSV ve iç hesap işareti
// (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md §9). Kiracılar arası okuma yalnız platform yöneticisinindir; uçlar sistem kapsamında
// çalışır (PlatformTenantScope). Liste, ayrıntı, numara okuma, dışa aktarma ve iç hesap değişikliği denetim kaydına yazılır.

/// <summary>Abonelik durumu (§9.1): liste filtresi ve ekrandaki etiket. Hesabın açık/kapalı olması ayrı filtredir (<see cref="TenantAccountScope"/>).</summary>
public enum TenantAccountState
{
    Trial,

    /// <summary>Etkin abonelik ve doğrulanmış tahsilat (<see cref="BillingCheckoutSession.IsVerifiedCollection"/>).</summary>
    Paid,

    /// <summary>Etkin abonelik, tahsilat yok (ör. kurucu kliniğin ücretsiz dönemi, tanıtım hesabı).</summary>
    Complimentary,

    Expired,
}

/// <summary>Ana filtre (§9.2): açık hesaplar varsayılandır.</summary>
public enum TenantAccountScope
{
    Open,
    Closed,
    All,
}

/// <summary>Abonelik durumunun tek kuralı (§9.1); etkin abonelik durumu abonelik uçlarıyla aynı hesaplanır.</summary>
public static class TenantAccountStates
{
    /// <param name="firstPaidCollectionAtUtc">İlk doğrulanmış tahsilat; deneme ölçümlerindeki dönüşüm tanımıyla aynı kaynak.</param>
    public static TenantAccountState Classify(TenantSubscription? subscription, DateTime? firstPaidCollectionAtUtc, DateTime utcNow)
    {
        if (subscription is null)
            return TenantAccountState.Expired;

        return TenantSubscriptionEffectiveWriteEvaluator.GetEffectiveStatus(subscription, utcNow) switch
        {
            TenantSubscriptionStatus.Trialing => TenantAccountState.Trial,
            TenantSubscriptionStatus.Active when firstPaidCollectionAtUtc.HasValue => TenantAccountState.Paid,
            TenantSubscriptionStatus.Active => TenantAccountState.Complimentary,
            _ => TenantAccountState.Expired,
        };
    }

    /// <summary>Kapalı hesap: ayrıntıdaki <c>status = Closed</c> ile aynı kural (kapatılmış ya da kapanış anı olmadan pasif eski kayıt).</summary>
    public static bool IsClosed(Tenant tenant) => !tenant.IsActive;
}

/// <summary>Liste ve CSV filtresi (§9.2).</summary>
public sealed record AdminTenantFilter(TenantAccountScope Scope, TenantAccountState? State, string? Search, bool ExcludeInternal)
{
    /// <summary>Boş <paramref name="status"/> açık hesaplar, boş <paramref name="state"/> filtresizdir; geçersiz değer hata.</summary>
    public static Result<AdminTenantFilter> Parse(string? status, string? state, string? search, bool excludeInternal)
    {
        var scope = TenantAccountScope.Open;
        if (!string.IsNullOrWhiteSpace(status)
            && !(Enum.TryParse(status.Trim(), ignoreCase: true, out scope) && Enum.IsDefined(scope)))
        {
            return Result<AdminTenantFilter>.Failure("TenantAccounts.InvalidStatus", "Hesap filtresi Open, Closed ya da All olmalı.");
        }

        TenantAccountState? parsedState = null;
        if (!string.IsNullOrWhiteSpace(state))
        {
            if (!(Enum.TryParse<TenantAccountState>(state.Trim(), ignoreCase: true, out var value) && Enum.IsDefined(value)))
            {
                return Result<AdminTenantFilter>.Failure(
                    "TenantAccounts.InvalidState", "Abonelik durumu Trial, Paid, Complimentary ya da Expired olmalı.");
            }

            parsedState = value;
        }

        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        return Result<AdminTenantFilter>.Success(new AdminTenantFilter(scope, parsedState, term, excludeInternal));
    }

    /// <summary>Denetim hedefi; arama metni yazılmaz (kişi adı ya da e-posta olabilir), yalnız var/yok.</summary>
    public static string AuditTarget(string? status, string? state, string? search, bool excludeInternal)
        => $"Status={Or(status, nameof(TenantAccountScope.Open))};State={Or(state, "All")};"
           + $"Internal={(excludeInternal ? "Exclude" : "Include")};Search={(string.IsNullOrWhiteSpace(search) ? "no" : "yes")}";

    private static string Or(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

/// <summary>Bir klinik hesabının ham kayıt bilgisi (okuyucu yalnız veri getirir; kural burada değil).</summary>
/// <param name="FirstPaidCollectionAtUtc">İlk doğrulanmış tahsilat (<see cref="BillingCheckoutSession.IsVerifiedCollection"/>).</param>
/// <param name="Phone">Faturalama profilindeki şirket telefonu, yoksa ilk kliniğin telefonu.</param>
/// <param name="City">İlk kliniğin ili (kayıtta alınır).</param>
/// <param name="TaxIdentityNumber">Faturalama profilindeki vergi numarası, yoksa kayıttaki VKN/TCKN; maskesiz.</param>
public sealed record AdminTenantAccountRow(
    Tenant Tenant,
    TenantSubscription? Subscription,
    TenantActivation? Activation,
    DateTime? FirstPaidCollectionAtUtc,
    string? OwnerName,
    string? OwnerEmail,
    string? Phone,
    string? City,
    string? TaxIdentityNumber,
    string? DiscountCode);

/// <summary>Kiracılar arası kayıt bilgisi okuması (Infrastructure; sistem kapsamında).</summary>
public interface IAdminTenantAccountReader
{
    /// <summary>Platform kiracısı hariç bütün klinik hesapları; <paramref name="tenantId"/> verilirse yalnız o.</summary>
    Task<IReadOnlyList<AdminTenantAccountRow>> ListAsync(Guid? tenantId, CancellationToken ct);
}

public sealed record AdminTenantAccount(AdminTenantAccountRow Row, TenantAccountState State);

/// <param name="OpenCount">Açık/kapalı dışındaki filtrelerle açık hesap sayısı (ana filtredeki sayı); kapalı için aynı.</param>
public sealed record AdminTenantAccountList(IReadOnlyList<AdminTenantAccount> Items, int OpenCount, int ClosedCount);

/// <summary>
/// Liste ve CSV'nin tek kaynağı (§9.2, §9.5): açık/kapalı, abonelik durumu, iç hesap ve arama (kurum, sahip adı, e-posta) filtresi;
/// kayıt tarihine göre yeniden eskiye.
/// </summary>
public sealed class AdminTenantAccounts
{
    private static readonly CompareInfo Turkish = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;

    private readonly IAdminTenantAccountReader _reader;
    private readonly TimeProvider _timeProvider;

    public AdminTenantAccounts(IAdminTenantAccountReader reader, TimeProvider timeProvider)
    {
        _reader = reader;
        _timeProvider = timeProvider;
    }

    public async Task<AdminTenantAccountList> ListAsync(AdminTenantFilter filter, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var rows = await _reader.ListAsync(tenantId: null, ct);

        var matching = rows
            .Select(r => new AdminTenantAccount(r, TenantAccountStates.Classify(r.Subscription, r.FirstPaidCollectionAtUtc, now)))
            .Where(a => filter.State is null || a.State == filter.State)
            .Where(a => !filter.ExcludeInternal || !a.Row.Tenant.IsInternal)
            .Where(a => filter.Search is null || Matches(a.Row, filter.Search))
            .ToList();
        var closed = matching.Count(a => TenantAccountStates.IsClosed(a.Row.Tenant));

        var items = matching
            .Where(a => filter.Scope switch
            {
                TenantAccountScope.Open => !TenantAccountStates.IsClosed(a.Row.Tenant),
                TenantAccountScope.Closed => TenantAccountStates.IsClosed(a.Row.Tenant),
                _ => true,
            })
            .OrderByDescending(a => a.Row.Tenant.CreatedAtUtc)
            .ThenBy(a => a.Row.Tenant.Id)
            .ToList();

        return new AdminTenantAccountList(items, matching.Count - closed, closed);
    }

    private static bool Matches(AdminTenantAccountRow row, string term)
        => Contains(row.Tenant.Name, term) || Contains(row.OwnerName, term) || Contains(row.OwnerEmail, term);

    private static bool Contains(string? value, string term)
        => value is not null && Turkish.IndexOf(value, term, CompareOptions.IgnoreCase) >= 0;
}

public sealed record AdminTenantOwnerDto(string? Name, string? Email);

/// <param name="DeletionRequestableAtUtc">Kapalı hesapta kalıcı silme talebinin açılabileceği en erken an (kapanış + 30 gün); açıkta <c>null</c>.</param>
public sealed record AdminTenantListItemDto(
    Guid Id,
    string Name,
    string Status,
    DateTime CreatedAtUtc,
    DateTime? ClosedAtUtc,
    DateTime? DeletionRequestableAtUtc,
    string? OpenDeletionStatus,
    string AccountState,
    bool IsInternal,
    string? PlanCode,
    DateTime? TrialEndsAtUtc,
    AdminTenantOwnerDto? Owner,
    string? Phone,
    string? City,
    string? DiscountCode,
    bool ExampleClinicLoaded,
    DateTime? LastActivityAtUtc);

public sealed record AdminTenantCountsDto(int Open, int Closed);

/// <summary>Sayfalı liste ve ana filtredeki sayılar (§9.2).</summary>
public sealed record AdminTenantListDto(
    IReadOnlyList<AdminTenantListItemDto> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    AdminTenantCountsDto Counts);

public sealed record AdminTenantExampleClinicDto(DateTime? LoadedAtUtc, bool Present);

/// <param name="Quick">İlk iş kaydı deneme başlangıcından 10 dk içinde (deneme ölçümleriyle aynı tanım).</param>
/// <param name="Converted">Doğrulanmış tahsilat var (deneme ölçümlerindeki "ücretli plana geçti").</param>
public sealed record AdminTenantActivationDto(DateTime? FirstActionAtUtc, string? FirstActionKind, bool Activated, bool Quick, bool Converted);

/// <summary>Ayrıntıdaki "Kayıt bilgileri" (§9.3).</summary>
public sealed record AdminTenantRegistrationDto(
    string AccountState,
    string? PlanCode,
    DateTime? TrialStartsAtUtc,
    DateTime? TrialEndsAtUtc,
    DateTime? FirstPaidCollectionAtUtc,
    AdminTenantOwnerDto? Owner,
    string? Phone,
    string? City,
    string? TaxIdentityMasked,
    bool HasTaxIdentity,
    string? DiscountCode,
    AdminTenantExampleClinicDto ExampleClinic,
    AdminTenantActivationDto Activation);

public static class AdminTenantAccountMapper
{
    /// <summary>Son etkinlik sözlüğünde olmayan kiracının etkinliği yoktur (varsayılan tarih değil, <c>null</c>).</summary>
    public static DateTime? LastActivity(IReadOnlyDictionary<Guid, DateTime> activity, Guid tenantId)
        => activity.TryGetValue(tenantId, out var last) ? last : null;

    public static AdminTenantOwnerDto? Owner(AdminTenantAccountRow row)
        => row.OwnerEmail is null && row.OwnerName is null ? null : new AdminTenantOwnerDto(row.OwnerName, row.OwnerEmail);

    public static AdminTenantListItemDto ToListItem(AdminTenantAccount account, string? openDeletionStatus, DateTime? lastActivityAtUtc)
    {
        var row = account.Row;
        return new AdminTenantListItemDto(
            row.Tenant.Id,
            row.Tenant.Name,
            TenantClosureNames.Status(row.Tenant),
            row.Tenant.CreatedAtUtc,
            row.Tenant.ClosedAtUtc,
            row.Tenant.ClosedAtUtc is { } closedAt ? TenantDeletionPolicy.EarliestRequestAt(closedAt) : null,
            openDeletionStatus,
            account.State.ToString(),
            row.Tenant.IsInternal,
            row.Subscription?.PlanCode.ToString(),
            row.Subscription?.TrialEndsAtUtc,
            Owner(row),
            row.Phone,
            row.City,
            row.DiscountCode,
            row.Activation?.ExampleClinicLoadedAtUtc is not null,
            lastActivityAtUtc);
    }

    public static AdminTenantRegistrationDto ToRegistration(AdminTenantAccountRow row, DateTime utcNow, bool exampleDataPresent)
    {
        var subscription = row.Subscription;
        var activation = row.Activation;
        var trialStart = subscription?.TrialStartsAtUtc;

        // Deneme ölçümlerindeki tanım (TrialActivationMetricsCalculator); deneme başlangıcı yoksa "10 dk içinde" sayılmaz.
        var cohort = new TrialCohortRow(
            row.Tenant.Id,
            trialStart ?? row.Tenant.CreatedAtUtc,
            row.FirstPaidCollectionAtUtc,
            activation?.ExampleClinicLoadedAtUtc,
            activation?.FirstActionAtUtc,
            activation?.FirstActionKind);
        var activated = TrialActivationMetricsCalculator.IsActivated(cohort);

        return new AdminTenantRegistrationDto(
            TenantAccountStates.Classify(subscription, row.FirstPaidCollectionAtUtc, utcNow).ToString(),
            subscription?.PlanCode.ToString(),
            trialStart,
            subscription?.TrialEndsAtUtc,
            row.FirstPaidCollectionAtUtc,
            Owner(row),
            row.Phone,
            row.City,
            TurkishTaxIdentity.Mask(row.TaxIdentityNumber),
            !string.IsNullOrWhiteSpace(row.TaxIdentityNumber),
            row.DiscountCode,
            new AdminTenantExampleClinicDto(activation?.ExampleClinicLoadedAtUtc, exampleDataPresent),
            new AdminTenantActivationDto(
                activation?.FirstActionAtUtc,
                activation?.FirstActionKind?.ToString(),
                activated,
                activated && trialStart.HasValue && TrialActivationMetricsCalculator.IsQuickActivation(cohort),
                TrialActivationMetricsCalculator.IsConverted(cohort)));
    }
}

/// <summary>§9.2. Arama metni denetim yüküne yazılmaz (kişi adı ya da e-posta olabilir); hedefte yalnız var/yok.</summary>
public sealed record GetAdminTenantsQuery(
    [property: JsonIgnore] string? Search,
    string? Status,
    string? State,
    bool ExcludeInternal,
    int Page,
    int PageSize) : IRequest<Result<AdminTenantListDto>>, IAuditableRequest
{
    public string AuditAction => "AdminTenants.List";
    public string? AuditTarget => AdminTenantFilter.AuditTarget(Status, State, Search, ExcludeInternal);
}

public sealed class GetAdminTenantsQueryHandler : IRequestHandler<GetAdminTenantsQuery, Result<AdminTenantListDto>>
{
    private readonly AdminTenantAccounts _accounts;
    private readonly IReadRepository<TenantDeletionRequest> _requests;
    private readonly ITenantClosureFacts _facts;
    private readonly TimeProvider _timeProvider;

    public GetAdminTenantsQueryHandler(
        AdminTenantAccounts accounts, IReadRepository<TenantDeletionRequest> requests, ITenantClosureFacts facts, TimeProvider timeProvider)
    {
        _accounts = accounts;
        _requests = requests;
        _facts = facts;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<AdminTenantListDto>> Handle(GetAdminTenantsQuery request, CancellationToken ct)
    {
        var filter = AdminTenantFilter.Parse(request.Status, request.State, request.Search, request.ExcludeInternal);
        if (!filter.IsSuccess)
            return Result<AdminTenantListDto>.Failure(filter.Error);

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);
        var list = await _accounts.ListAsync(filter.Value!, ct);
        var rows = list.Items.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        var ids = rows.Select(a => a.Row.Tenant.Id).ToArray();

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var requests = ids.Length == 0 ? [] : await _requests.ListAsync(new TenantDeletionRequestsByTenantsSpec(ids), ct);
        var activity = await _facts.GetLastActivityByTenantAsync(ids, ct);

        var items = rows
            .Select(a => AdminTenantAccountMapper.ToListItem(
                a,
                requests.FirstOrDefault(r => r.TargetTenantId == a.Row.Tenant.Id && r.IsOpenAt(now))?.Status.ToString(),
                AdminTenantAccountMapper.LastActivity(activity, a.Row.Tenant.Id)))
            .ToList();

        var paged = PagedResult<AdminTenantListItemDto>.Create(items, list.Items.Count, page, pageSize);
        return Result<AdminTenantListDto>.Success(new AdminTenantListDto(
            paged.Items, paged.Page, paged.PageSize, paged.TotalItems, paged.TotalPages,
            new AdminTenantCountsDto(list.OpenCount, list.ClosedCount)));
    }
}

public sealed record AdminTenantTaxIdentityDto(string? TaxIdentityNumber);

/// <summary>§9.4: tam VKN/TCKN; her okuma denetim kaydına yazılır, numara istek kaydında yoktur.</summary>
public sealed record GetAdminTenantTaxIdentityQuery(Guid TenantId) : IRequest<Result<AdminTenantTaxIdentityDto>>, IAuditableRequest
{
    public string AuditAction => "AdminTenants.TaxIdentity.Read";
    public string? AuditTarget => $"TenantId={TenantId}";
}

public sealed class GetAdminTenantTaxIdentityQueryHandler : IRequestHandler<GetAdminTenantTaxIdentityQuery, Result<AdminTenantTaxIdentityDto>>
{
    private readonly IAdminTenantAccountReader _reader;

    public GetAdminTenantTaxIdentityQueryHandler(IAdminTenantAccountReader reader) => _reader = reader;

    public async ValueTask<Result<AdminTenantTaxIdentityDto>> Handle(GetAdminTenantTaxIdentityQuery request, CancellationToken ct)
    {
        var row = (await _reader.ListAsync(request.TenantId, ct)).FirstOrDefault();
        return row is null
            ? Result<AdminTenantTaxIdentityDto>.Failure(TenantClosureErrors.NotFound)
            : Result<AdminTenantTaxIdentityDto>.Success(new AdminTenantTaxIdentityDto(row.TaxIdentityNumber));
    }
}

/// <summary>§9.6: iç hesap (tanıtım/test) işareti; değişiklik denetim kaydına yazılır. Kapalı hesapta da değiştirilebilir.</summary>
public sealed record SetTenantInternalCommand(Guid TenantId, bool IsInternal)
    : IRequest<Result<AdminTenantDetailDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "AdminTenants.Internal.Set";
    public string? AuditTarget => $"TenantId={TenantId};IsInternal={IsInternal}";
}

public sealed class SetTenantInternalCommandHandler : IRequestHandler<SetTenantInternalCommand, Result<AdminTenantDetailDto>>
{
    private readonly TenantClosureWrites _w;

    public SetTenantInternalCommandHandler(TenantClosureWrites w) => _w = w;

    public async ValueTask<Result<AdminTenantDetailDto>> Handle(SetTenantInternalCommand request, CancellationToken ct)
    {
        var found = await _w.FindAsync(request.TenantId, ct);
        if (!found.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(found.Error);

        if (found.Value!.SetInternal(request.IsInternal))
            await _w.Tenants.SaveChangesAsync(ct);
        return await _w.Reader.ReadAsync(request.TenantId, ct);
    }
}

public sealed record AdminTenantsExportDto(byte[] ContentUtf8Bom, string FileDownloadName);

/// <summary>§9.5: listedeki filtreyle CSV; her indirme denetim kaydına yazılır. Vergi numarası dışa aktarmaya girmez.</summary>
public sealed record ExportAdminTenantsQuery(
    [property: JsonIgnore] string? Search,
    string? Status,
    string? State,
    bool ExcludeInternal) : IRequest<Result<AdminTenantsExportDto>>, IAuditableRequest
{
    public string AuditAction => "AdminTenants.Export";
    public string? AuditTarget => AdminTenantFilter.AuditTarget(Status, State, Search, ExcludeInternal);
}

public sealed class ExportAdminTenantsQueryHandler : IRequestHandler<ExportAdminTenantsQuery, Result<AdminTenantsExportDto>>
{
    public const string FileName = "vetinity-klinik-hesaplari.csv";

    private const char Delimiter = ';';
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly string[] Headers =
    [
        "Kurum", "Kayıt tarihi", "Hesap", "Kapanış tarihi", "Paket", "Durum", "Deneme bitişi", "Sahip", "E-posta", "Telefon", "İl",
        "İndirim kodu", "Örnek klinik", "Son etkinlik", "İç hesap",
    ];

    private readonly AdminTenantAccounts _accounts;
    private readonly ITenantClosureFacts _facts;

    public ExportAdminTenantsQueryHandler(AdminTenantAccounts accounts, ITenantClosureFacts facts)
    {
        _accounts = accounts;
        _facts = facts;
    }

    public async ValueTask<Result<AdminTenantsExportDto>> Handle(ExportAdminTenantsQuery request, CancellationToken ct)
    {
        var filter = AdminTenantFilter.Parse(request.Status, request.State, request.Search, request.ExcludeInternal);
        if (!filter.IsSuccess)
            return Result<AdminTenantsExportDto>.Failure(filter.Error);

        var accounts = (await _accounts.ListAsync(filter.Value!, ct)).Items;
        var activity = await _facts.GetLastActivityByTenantAsync(accounts.Select(a => a.Row.Tenant.Id).ToArray(), ct);

        var sb = new StringBuilder();
        sb.Append('﻿');
        sb.AppendCsvLine(string.Join(Delimiter, Headers));

        foreach (var account in accounts)
        {
            var row = account.Row;
            sb.AppendCsvRow(
            [
                row.Tenant.Name,
                Date(row.Tenant.CreatedAtUtc),
                TenantAccountStates.IsClosed(row.Tenant) ? "Kapalı" : "Açık",
                row.Tenant.ClosedAtUtc is { } closedAt ? Date(closedAt) : string.Empty,
                row.Subscription is { } subscription ? SubscriptionPlanCatalog.TurkishName(subscription.PlanCode) : string.Empty,
                StateText(account.State),
                row.Subscription?.TrialEndsAtUtc is { } trialEnd ? Date(trialEnd) : string.Empty,
                row.OwnerName ?? string.Empty,
                row.OwnerEmail ?? string.Empty,
                row.Phone ?? string.Empty,
                row.City ?? string.Empty,
                row.DiscountCode ?? string.Empty,
                row.Activation?.ExampleClinicLoadedAtUtc is not null ? "Evet" : "Hayır",
                AdminTenantAccountMapper.LastActivity(activity, row.Tenant.Id) is { } last ? Date(last) : string.Empty,
                row.Tenant.IsInternal ? "Evet" : "Hayır",
            ], Delimiter);
        }

        return Result<AdminTenantsExportDto>.Success(new AdminTenantsExportDto(Encoding.UTF8.GetBytes(sb.ToString()), FileName));
    }

    private static string StateText(TenantAccountState state) => state switch
    {
        TenantAccountState.Trial => "Denemede",
        TenantAccountState.Paid => "Ücretli",
        TenantAccountState.Complimentary => "Ücretsiz",
        _ => "Süresi doldu",
    };

    private static string Date(DateTime utc) => OperationDayBounds.ToLocal(utc).ToString("dd.MM.yyyy", Turkish);
}

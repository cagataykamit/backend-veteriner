using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Tenants.Specs;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Users;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Tenants.Closure;

// Kiracı kapatma ve kalıcı silme talebi (ADR-058; TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md). Uçlar platform yöneticisinindir ve
// sistem kapsamında çalışır (PlatformTenantScope). Süreler, ad onayı, engeller ve onay yolu TenantDeletionPolicy'dedir; kalıcı silmenin
// kendisi DbMigrator purge-tenant --request ile yürür ve aynı kapıyı (TenantDeletionGate) kullanır.

/// <summary>Silme kararı için kiracılar arası okumalar (Infrastructure; sistem kapsamında).</summary>
public interface ITenantClosureFacts
{
    /// <summary>Kiracı üyesi personelin son girişi ya da başarılı denetim kaydı; platform yöneticileri sayılmaz.</summary>
    Task<DateTime?> GetLastActivityAtUtcAsync(Guid tenantId, CancellationToken ct);

    Task<IReadOnlyCollection<Guid>> GetPlatformAdminUserIdsAsync(CancellationToken ct);

    /// <summary>Kiracının açık personel oturumlarını (yenileme belirteçleri) iptal eder; iptal edilen sayıyı döner.</summary>
    Task<int> RevokeTenantSessionsAsync(Guid tenantId, DateTime utcNow, CancellationToken ct);
}

public sealed record AdminTenantListItemDto(
    Guid Id, string Name, string Status, DateTime CreatedAtUtc, DateTime? ClosedAtUtc, string? OpenDeletionStatus);

public sealed record AdminTenantClosureDto(DateTime ClosedAtUtc, string? ClosedByName, string? Reason);

public sealed record TenantDeletionEligibilityDto(bool CanRequest, IReadOnlyList<string> Blockers, DateTime? EarliestRequestAtUtc);

public sealed record TenantDeletionApprovalDto(DateTime ApprovedAtUtc, string ApprovedByName, string Mode, DateTime ExpiresAtUtc, bool IsExpired);

public sealed record TenantDeletionApprovalRuleDto(bool CanApprove, string? Blocker, DateTime? EarliestAtUtc);

public sealed record TenantDeletionCancellationDto(DateTime CancelledAtUtc, string CancelledByName, string? Reason);

public sealed record TenantDeletionBackupDto(DateTime TakenAtUtc, string? Directory);

public sealed record TenantDeletionCompletionDto(DateTime CompletedAtUtc, string CompletedByName, long DeletedRowCount);

public sealed record TenantDeletionRequestDto(
    Guid Id,
    Guid TenantId,
    string TenantName,
    string Status,
    string Reason,
    DateTime RequestedAtUtc,
    string RequestedByName,
    DateTime TenantClosedAtUtc,
    TenantDeletionApprovalDto? Approval,
    TenantDeletionApprovalRuleDto? ApprovalRule,
    TenantDeletionCancellationDto? Cancellation,
    TenantDeletionBackupDto? Backup,
    TenantDeletionCompletionDto? Completion,
    string? ExecuteCommand);

public sealed record AdminTenantDetailDto(
    Guid Id,
    string Name,
    string Status,
    DateTime CreatedAtUtc,
    AdminTenantClosureDto? Closure,
    DateTime? LastActivityAtUtc,
    int MemberCount,
    int ClinicCount,
    TenantDeletionEligibilityDto DeletionEligibility,
    TenantDeletionRequestDto? OpenRequest,
    IReadOnlyList<TenantDeletionRequestDto> History);

/// <summary>
/// Silme koşullarının tek değerlendirme yolu: kiracının anlık durumunu toplar ve <see cref="TenantDeletionPolicy"/>'ye verir. Talep,
/// onay, ayrıntı ekranı ve DbMigrator yürütmesi aynı yöntemi çağırır. Çağıran sistem kapsamında olmalıdır.
/// </summary>
public sealed class TenantDeletionGate
{
    private readonly IReadRepository<TenantDeletionRequest> _requests;
    private readonly ITenantClosureFacts _facts;

    public TenantDeletionGate(IReadRepository<TenantDeletionRequest> requests, ITenantClosureFacts facts)
    {
        _requests = requests;
        _facts = facts;
    }

    /// <param name="ignoreRequestId">Onaylanan ya da yürütülen talebin kendisi "açık talep" sayılmaz.</param>
    public async Task<(TenantDeletionEligibility Eligibility, DateTime? LastActivityAtUtc)> EvaluateAsync(
        Tenant tenant, Guid? ignoreRequestId, DateTime nowUtc, CancellationToken ct)
    {
        var lastActivity = await _facts.GetLastActivityAtUtcAsync(tenant.Id, ct);
        var requests = await _requests.ListAsync(new TenantDeletionRequestsByTenantSpec(tenant.Id), ct);
        var hasOpen = requests.Any(r => r.Id != ignoreRequestId && r.IsOpenAt(nowUtc));
        var eligibility = TenantDeletionPolicy.Evaluate(
            new TenantDeletionFacts(tenant.Name, tenant.ClosedAtUtc, lastActivity, hasOpen), nowUtc);
        return (eligibility, lastActivity);
    }

    public static Error Blocked(TenantDeletionEligibility eligibility)
        => TenantClosureErrors.DeletionBlocked(eligibility.Blockers, eligibility.EarliestRequestAtUtc);
}

/// <summary>Ayrıntı yanıtını kurar; yazma uçları da işlemden sonra güncel durumu bununla döner.</summary>
public sealed class AdminTenantDetailReader
{
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<TenantDeletionRequest> _requests;
    private readonly IReadRepository<UserTenant> _members;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<User> _users;
    private readonly ITenantClosureFacts _facts;
    private readonly TenantDeletionGate _gate;
    private readonly IClientContext _client;
    private readonly TimeProvider _timeProvider;

    public AdminTenantDetailReader(
        IReadRepository<Tenant> tenants,
        IReadRepository<TenantDeletionRequest> requests,
        IReadRepository<UserTenant> members,
        IReadRepository<Clinic> clinics,
        IReadRepository<User> users,
        ITenantClosureFacts facts,
        TenantDeletionGate gate,
        IClientContext client,
        TimeProvider timeProvider)
    {
        _tenants = tenants;
        _requests = requests;
        _members = members;
        _clinics = clinics;
        _users = users;
        _facts = facts;
        _gate = gate;
        _client = client;
        _timeProvider = timeProvider;
    }

    public async Task<Result<AdminTenantDetailDto>> ReadAsync(Guid tenantId, CancellationToken ct)
    {
        var tenant = await _tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null || Tenant.IsReservedName(tenant.Name))
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.NotFound);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var requests = await _requests.ListAsync(new TenantDeletionRequestsByTenantSpec(tenantId), ct);
        var open = requests.FirstOrDefault(r => r.IsOpenAt(now));
        var (eligibility, lastActivity) = await _gate.EvaluateAsync(tenant, ignoreRequestId: null, now, ct);

        AdminTenantClosureDto? closure = null;
        if (tenant.ClosedAtUtc is { } closedAt)
        {
            var closedBy = tenant.ClosedByUserId is { } byId
                ? await _users.FirstOrDefaultAsync(new TenantClosureUserSpec(byId), ct)
                : null;
            closure = new AdminTenantClosureDto(closedAt, TenantClosureNames.Of(closedBy), tenant.ClosedReason);
        }

        TenantDeletionRequestDto? openDto = null;
        if (open is not null)
        {
            var viewerId = _client.UserId;
            var viewer = viewerId is { } vid ? await _users.FirstOrDefaultAsync(new TenantClosureUserSpec(vid), ct) : null;
            TenantDeletionApprovalRuleDto? rule = null;
            if (open.Status == TenantDeletionRequestStatus.PendingApproval && viewerId is { } approverId)
            {
                var admins = await _facts.GetPlatformAdminUserIdsAsync(ct);
                var decision = TenantDeletionPolicy.DecideApproval(open.RequestedByUserId, open.RequestedAtUtc, approverId, admins.Count, now);
                rule = new TenantDeletionApprovalRuleDto(decision.CanApprove, decision.Blocker?.ToString(), decision.EarliestAtUtc);
            }

            openDto = TenantDeletionRequestMapper.ToDto(open, now, rule, viewer?.Email);
        }

        var history = requests
            .Where(r => r.Id != open?.Id)
            .Select(r => TenantDeletionRequestMapper.ToDto(r, now, null, null))
            .ToList();

        return Result<AdminTenantDetailDto>.Success(new AdminTenantDetailDto(
            tenant.Id,
            tenant.Name,
            TenantClosureNames.Status(tenant),
            tenant.CreatedAtUtc,
            closure,
            lastActivity,
            await _members.CountAsync(new UserTenantsByTenantCountSpec(tenantId), ct),
            await _clinics.CountAsync(new ClinicsByTenantFilteredSpec(tenantId, isActive: null), ct),
            new TenantDeletionEligibilityDto(
                eligibility.IsEligible, eligibility.Blockers.Select(b => b.ToString()).ToList(), eligibility.EarliestRequestAtUtc),
            openDto,
            history));
    }
}

internal static class TenantClosureNames
{
    public static string Status(Tenant tenant) => tenant.IsActive ? "Active" : "Closed";

    public static string Of(User? user) => user?.DisplayName ?? user?.Email ?? "Platform yöneticisi";
}

public static class TenantDeletionRequestMapper
{
    public static TenantDeletionRequestDto ToDto(
        TenantDeletionRequest r, DateTime nowUtc, TenantDeletionApprovalRuleDto? approvalRule, string? viewerEmail)
    {
        var approval = r.ApprovedAtUtc is { } approvedAt
            ? new TenantDeletionApprovalDto(
                approvedAt, r.ApprovedByName ?? string.Empty, r.ApprovalMode?.ToString() ?? string.Empty,
                TenantDeletionPolicy.ApprovalExpiresAtUtc(approvedAt), r.IsApprovalExpiredAt(nowUtc))
            : null;
        var executable = r.Status == TenantDeletionRequestStatus.Approved && !r.IsApprovalExpiredAt(nowUtc);

        return new TenantDeletionRequestDto(
            r.Id,
            r.TargetTenantId,
            r.TenantName,
            r.Status.ToString(),
            r.Reason,
            r.RequestedAtUtc,
            r.RequestedByName,
            r.TenantClosedAtUtc,
            approval,
            approvalRule,
            r.CancelledAtUtc is { } cancelledAt ? new TenantDeletionCancellationDto(cancelledAt, r.CancelledByName ?? string.Empty, r.CancelReason) : null,
            r.BackupTakenAtUtc is { } backupAt ? new TenantDeletionBackupDto(backupAt, r.BackupDirectory) : null,
            r.CompletedAtUtc is { } completedAt
                ? new TenantDeletionCompletionDto(completedAt, r.CompletedByName ?? string.Empty, r.DeletedRowCount ?? 0)
                : null,
            executable ? ExecuteCommand(r, viewerEmail) : null);
    }

    /// <summary>Sunucuda çalıştırılacak komutun bağımsız değişkenleri (sözleşme §6); parola ya da bağlantı bilgisi içermez.</summary>
    public static string ExecuteCommand(TenantDeletionRequest r, string? byEmail)
        => $"purge-tenant --request {r.Id} --confirm \"{r.TenantName.Replace("\"", "\\\"")}\" --by {byEmail ?? "<e-posta>"}";
}

// ---------------------------------------------------------------- Okuma

public sealed record GetAdminTenantsQuery(string? Search, int Page, int PageSize) : IRequest<Result<PagedResult<AdminTenantListItemDto>>>;

public sealed class GetAdminTenantsQueryHandler : IRequestHandler<GetAdminTenantsQuery, Result<PagedResult<AdminTenantListItemDto>>>
{
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IReadRepository<TenantDeletionRequest> _requests;
    private readonly TimeProvider _timeProvider;

    public GetAdminTenantsQueryHandler(
        IReadRepository<Tenant> tenants, IReadRepository<TenantDeletionRequest> requests, TimeProvider timeProvider)
    {
        _tenants = tenants;
        _requests = requests;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<PagedResult<AdminTenantListItemDto>>> Handle(GetAdminTenantsQuery request, CancellationToken ct)
    {
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);
        var search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim();

        var total = await _tenants.CountAsync(new AdminTenantsSpec(search), ct);
        var rows = await _tenants.ListAsync(new AdminTenantsSpec(search, page, pageSize), ct);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var requests = rows.Count == 0
            ? []
            : await _requests.ListAsync(new TenantDeletionRequestsByTenantsSpec(rows.Select(t => t.Id).ToArray()), ct);

        var items = rows
            .Select(t => new AdminTenantListItemDto(
                t.Id, t.Name, TenantClosureNames.Status(t), t.CreatedAtUtc, t.ClosedAtUtc,
                requests.FirstOrDefault(r => r.TargetTenantId == t.Id && r.IsOpenAt(now))?.Status.ToString()))
            .ToList();

        return Result<PagedResult<AdminTenantListItemDto>>.Success(PagedResult<AdminTenantListItemDto>.Create(items, total, page, pageSize));
    }
}

public sealed record GetAdminTenantDetailQuery(Guid TenantId) : IRequest<Result<AdminTenantDetailDto>>;

public sealed class GetAdminTenantDetailQueryHandler : IRequestHandler<GetAdminTenantDetailQuery, Result<AdminTenantDetailDto>>
{
    private readonly AdminTenantDetailReader _reader;

    public GetAdminTenantDetailQueryHandler(AdminTenantDetailReader reader) => _reader = reader;

    public async ValueTask<Result<AdminTenantDetailDto>> Handle(GetAdminTenantDetailQuery request, CancellationToken ct)
        => await _reader.ReadAsync(request.TenantId, ct);
}

public sealed record GetDeletedTenantsQuery(int Page, int PageSize) : IRequest<Result<PagedResult<TenantDeletionRequestDto>>>;

public sealed class GetDeletedTenantsQueryHandler : IRequestHandler<GetDeletedTenantsQuery, Result<PagedResult<TenantDeletionRequestDto>>>
{
    private readonly IReadRepository<TenantDeletionRequest> _requests;
    private readonly TimeProvider _timeProvider;

    public GetDeletedTenantsQueryHandler(IReadRepository<TenantDeletionRequest> requests, TimeProvider timeProvider)
    {
        _requests = requests;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<PagedResult<TenantDeletionRequestDto>>> Handle(GetDeletedTenantsQuery request, CancellationToken ct)
    {
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var total = await _requests.CountAsync(new CompletedTenantDeletionsSpec(), ct);
        var rows = await _requests.ListAsync(new CompletedTenantDeletionsSpec(page, pageSize), ct);
        var items = rows.Select(r => TenantDeletionRequestMapper.ToDto(r, now, null, null)).ToList();
        return Result<PagedResult<TenantDeletionRequestDto>>.Success(PagedResult<TenantDeletionRequestDto>.Create(items, total, page, pageSize));
    }
}

// ---------------------------------------------------------------- Yazma

public sealed record CloseTenantCommand(Guid TenantId, string? ConfirmName, string? Reason)
    : IRequest<Result<AdminTenantDetailDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "Tenants.Close";
    public string? AuditTarget => $"TenantId={TenantId}";
}

public sealed record ReopenTenantCommand(Guid TenantId, string? Reason)
    : IRequest<Result<AdminTenantDetailDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "Tenants.Reopen";
    public string? AuditTarget => $"TenantId={TenantId}";
}

public sealed record RequestTenantDeletionCommand(Guid TenantId, string? ConfirmName, string? Reason)
    : IRequest<Result<AdminTenantDetailDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "Tenants.Deletion.Request";
    public string? AuditTarget => $"TenantId={TenantId}";
}

public sealed record ApproveTenantDeletionCommand(Guid TenantId, Guid RequestId, string? ConfirmName)
    : IRequest<Result<AdminTenantDetailDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "Tenants.Deletion.Approve";
    public string? AuditTarget => $"TenantId={TenantId};RequestId={RequestId}";
}

public sealed record CancelTenantDeletionCommand(Guid TenantId, Guid RequestId, string? Reason)
    : IRequest<Result<AdminTenantDetailDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "Tenants.Deletion.Cancel";
    public string? AuditTarget => $"TenantId={TenantId};RequestId={RequestId}";
}

internal static class TenantClosureValidation
{
    public static IRuleBuilderOptions<T, string?> ValidReason<T>(this IRuleBuilder<T, string?> rule)
        => rule.NotEmpty().WithMessage("Nedeni yazın.")
            .Must(r => r is not null && r.Trim().Length is >= TenantDeletionPolicy.MinReasonLength and <= TenantDeletionPolicy.MaxReasonLength)
            .WithMessage($"Neden {TenantDeletionPolicy.MinReasonLength}-{TenantDeletionPolicy.MaxReasonLength} karakter olmalı.");

    public static IRuleBuilderOptions<T, string?> ConfirmName<T>(this IRuleBuilder<T, string?> rule)
        => rule.NotEmpty().WithMessage("Onay için klinik hesabının adını yazın.");
}

public sealed class CloseTenantCommandValidator : AbstractValidator<CloseTenantCommand>
{
    public CloseTenantCommandValidator()
    {
        RuleFor(x => x.ConfirmName).ConfirmName();
        RuleFor(x => x.Reason).ValidReason();
    }
}

public sealed class ReopenTenantCommandValidator : AbstractValidator<ReopenTenantCommand>
{
    public ReopenTenantCommandValidator() => RuleFor(x => x.Reason).ValidReason();
}

public sealed class RequestTenantDeletionCommandValidator : AbstractValidator<RequestTenantDeletionCommand>
{
    public RequestTenantDeletionCommandValidator()
    {
        RuleFor(x => x.ConfirmName).ConfirmName();
        RuleFor(x => x.Reason).ValidReason();
    }
}

public sealed class ApproveTenantDeletionCommandValidator : AbstractValidator<ApproveTenantDeletionCommand>
{
    public ApproveTenantDeletionCommandValidator() => RuleFor(x => x.ConfirmName).ConfirmName();
}

public sealed class CancelTenantDeletionCommandValidator : AbstractValidator<CancelTenantDeletionCommand>
{
    public CancelTenantDeletionCommandValidator() => RuleFor(x => x.Reason).ValidReason();
}

/// <summary>Yazma işleyicilerinin ortak bağımlılıkları ve adımları (kiracıyı bul, kişiyi adlandır, kaydet ve güncel durumu dön).</summary>
public sealed class TenantClosureWrites
{
    public TenantClosureWrites(
        IRepository<Tenant> tenants,
        IRepository<TenantDeletionRequest> requests,
        IReadRepository<User> users,
        IClientContext client,
        TimeProvider timeProvider,
        AdminTenantDetailReader reader)
    {
        Tenants = tenants;
        Requests = requests;
        Users = users;
        Client = client;
        TimeProvider = timeProvider;
        Reader = reader;
    }

    public IRepository<Tenant> Tenants { get; }
    public IRepository<TenantDeletionRequest> Requests { get; }
    public IReadRepository<User> Users { get; }
    public IClientContext Client { get; }
    public TimeProvider TimeProvider { get; }
    public AdminTenantDetailReader Reader { get; }

    public DateTime Now => TimeProvider.GetUtcNow().UtcDateTime;

    public async Task<Result<Tenant>> FindAsync(Guid tenantId, CancellationToken ct)
    {
        var tenant = await Tenants.FirstOrDefaultAsync(new TenantByIdSpec(tenantId), ct);
        if (tenant is null)
            return Result<Tenant>.Failure(TenantClosureErrors.NotFound);
        return Tenant.IsReservedName(tenant.Name)
            ? Result<Tenant>.Failure(TenantClosureErrors.Protected)
            : Result<Tenant>.Success(tenant);
    }

    public async Task<(Guid? Id, string Name)> ActorAsync(CancellationToken ct)
    {
        if (Client.UserId is not { } id)
            return (null, TenantClosureNames.Of(null));
        return (id, TenantClosureNames.Of(await Users.FirstOrDefaultAsync(new TenantClosureUserSpec(id), ct)));
    }

    public async Task<TenantDeletionRequest?> FindRequestAsync(Guid tenantId, Guid requestId, CancellationToken ct)
    {
        var request = await Requests.FirstOrDefaultAsync(new TenantDeletionRequestByIdSpec(requestId), ct);
        return request is not null && request.TargetTenantId == tenantId ? request : null;
    }
}

public sealed class CloseTenantCommandHandler : IRequestHandler<CloseTenantCommand, Result<AdminTenantDetailDto>>
{
    private readonly TenantClosureWrites _w;
    private readonly ITenantClosureFacts _facts;

    public CloseTenantCommandHandler(TenantClosureWrites w, ITenantClosureFacts facts)
    {
        _w = w;
        _facts = facts;
    }

    public async ValueTask<Result<AdminTenantDetailDto>> Handle(CloseTenantCommand request, CancellationToken ct)
    {
        var found = await _w.FindAsync(request.TenantId, ct);
        if (!found.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(found.Error);
        var tenant = found.Value!;
        if (!TenantDeletionPolicy.NameConfirmed(tenant.Name, request.ConfirmName))
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.ConfirmationMismatch);

        var (actorId, _) = await _w.ActorAsync(ct);
        var now = _w.Now;
        var closed = tenant.Close(actorId, request.Reason!, now);
        if (!closed.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(closed.Error);

        await _w.Tenants.SaveChangesAsync(ct);
        // Kapanış kaydedildikten sonra: giriş ve yenileme zaten IsActive ile reddedilir; açık oturumlar da hemen biter.
        await _facts.RevokeTenantSessionsAsync(tenant.Id, now, ct);
        return await _w.Reader.ReadAsync(tenant.Id, ct);
    }
}

public sealed class ReopenTenantCommandHandler : IRequestHandler<ReopenTenantCommand, Result<AdminTenantDetailDto>>
{
    private readonly TenantClosureWrites _w;

    public ReopenTenantCommandHandler(TenantClosureWrites w) => _w = w;

    public async ValueTask<Result<AdminTenantDetailDto>> Handle(ReopenTenantCommand request, CancellationToken ct)
    {
        var found = await _w.FindAsync(request.TenantId, ct);
        if (!found.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(found.Error);
        var tenant = found.Value!;

        var reopened = tenant.Reopen();
        if (!reopened.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(reopened.Error);

        // Açık silme talebi yeniden açılan hesapta anlamsızdır; aynı işlemde iptal edilir (tek SaveChanges, ADR-039).
        var now = _w.Now;
        var (actorId, actorName) = await _w.ActorAsync(ct);
        var requests = await _w.Requests.ListAsync(new TenantDeletionRequestsByTenantSpec(tenant.Id, tracked: true), ct);
        foreach (var open in requests.Where(r => r.Status is TenantDeletionRequestStatus.PendingApproval or TenantDeletionRequestStatus.Approved))
            open.Cancel(actorId, actorName, $"Hesap yeniden açıldı: {request.Reason!.Trim()}", now);

        await _w.Tenants.SaveChangesAsync(ct);
        return await _w.Reader.ReadAsync(tenant.Id, ct);
    }
}

public sealed class RequestTenantDeletionCommandHandler : IRequestHandler<RequestTenantDeletionCommand, Result<AdminTenantDetailDto>>
{
    private readonly TenantClosureWrites _w;
    private readonly TenantDeletionGate _gate;

    public RequestTenantDeletionCommandHandler(TenantClosureWrites w, TenantDeletionGate gate)
    {
        _w = w;
        _gate = gate;
    }

    public async ValueTask<Result<AdminTenantDetailDto>> Handle(RequestTenantDeletionCommand request, CancellationToken ct)
    {
        var found = await _w.FindAsync(request.TenantId, ct);
        if (!found.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(found.Error);
        var tenant = found.Value!;
        if (!TenantDeletionPolicy.NameConfirmed(tenant.Name, request.ConfirmName))
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.ConfirmationMismatch);

        var now = _w.Now;
        var (eligibility, _) = await _gate.EvaluateAsync(tenant, ignoreRequestId: null, now, ct);
        if (!eligibility.IsEligible)
            return Result<AdminTenantDetailDto>.Failure(TenantDeletionGate.Blocked(eligibility));

        var (actorId, actorName) = await _w.ActorAsync(ct);
        if (actorId is not { } requestedBy)
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.ActorMissing);

        // Süresi dolmuş onay açık sayılmaz (kapı geçti); kayıt düzeni için kapanır.
        var stale = await _w.Requests.ListAsync(new TenantDeletionRequestsByTenantSpec(tenant.Id, tracked: true), ct);
        foreach (var expired in stale.Where(r => r.Status == TenantDeletionRequestStatus.Approved))
            expired.Cancel(null, "Sistem", "Onay süresi doldu; yeni talep açıldı.", now);

        await _w.Requests.AddAsync(
            new TenantDeletionRequest(tenant.Id, tenant.Name, tenant.ClosedAtUtc!.Value, request.Reason!, requestedBy, actorName, now), ct);
        await _w.Requests.SaveChangesAsync(ct);
        return await _w.Reader.ReadAsync(tenant.Id, ct);
    }
}

public sealed class ApproveTenantDeletionCommandHandler : IRequestHandler<ApproveTenantDeletionCommand, Result<AdminTenantDetailDto>>
{
    private readonly TenantClosureWrites _w;
    private readonly TenantDeletionGate _gate;
    private readonly ITenantClosureFacts _facts;

    public ApproveTenantDeletionCommandHandler(TenantClosureWrites w, TenantDeletionGate gate, ITenantClosureFacts facts)
    {
        _w = w;
        _gate = gate;
        _facts = facts;
    }

    public async ValueTask<Result<AdminTenantDetailDto>> Handle(ApproveTenantDeletionCommand request, CancellationToken ct)
    {
        var deletion = await _w.FindRequestAsync(request.TenantId, request.RequestId, ct);
        if (deletion is null)
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.DeletionRequestNotFound);
        if (deletion.Status != TenantDeletionRequestStatus.PendingApproval)
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.DeletionRequestNotPending);

        var found = await _w.FindAsync(request.TenantId, ct);
        if (!found.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(found.Error);
        var tenant = found.Value!;
        if (!TenantDeletionPolicy.NameConfirmed(tenant.Name, request.ConfirmName))
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.ConfirmationMismatch);

        var (actorId, actorName) = await _w.ActorAsync(ct);
        if (actorId is not { } approverId)
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.ActorMissing);

        var now = _w.Now;
        var admins = await _facts.GetPlatformAdminUserIdsAsync(ct);
        var decision = TenantDeletionPolicy.DecideApproval(deletion.RequestedByUserId, deletion.RequestedAtUtc, approverId, admins.Count, now);
        if (!decision.CanApprove)
        {
            return Result<AdminTenantDetailDto>.Failure(decision.Blocker == TenantDeletionApprovalBlocker.ApprovalTooEarly
                ? TenantClosureErrors.DeletionApprovalTooEarly(decision.EarliestAtUtc!.Value)
                : TenantClosureErrors.DeletionSecondApproverRequired);
        }

        // Onay anında koşullar yeniden: kiracı hâlâ aynı kapanışta, 30 gün dolmuş ve etkinlik yok.
        var (eligibility, _) = await _gate.EvaluateAsync(tenant, ignoreRequestId: deletion.Id, now, ct);
        if (!eligibility.IsEligible)
            return Result<AdminTenantDetailDto>.Failure(TenantDeletionGate.Blocked(eligibility));
        if (tenant.ClosedAtUtc != deletion.TenantClosedAtUtc)
            return Result<AdminTenantDetailDto>.Failure(TenantDeletionGate.Blocked(
                new TenantDeletionEligibility([TenantDeletionBlocker.NotClosed], null)));

        var approved = deletion.Approve(approverId, actorName, decision.Mode!.Value, now);
        if (!approved.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(approved.Error);

        await _w.Requests.SaveChangesAsync(ct);
        return await _w.Reader.ReadAsync(tenant.Id, ct);
    }
}

public sealed class CancelTenantDeletionCommandHandler : IRequestHandler<CancelTenantDeletionCommand, Result<AdminTenantDetailDto>>
{
    private readonly TenantClosureWrites _w;

    public CancelTenantDeletionCommandHandler(TenantClosureWrites w) => _w = w;

    public async ValueTask<Result<AdminTenantDetailDto>> Handle(CancelTenantDeletionCommand request, CancellationToken ct)
    {
        var deletion = await _w.FindRequestAsync(request.TenantId, request.RequestId, ct);
        if (deletion is null)
            return Result<AdminTenantDetailDto>.Failure(TenantClosureErrors.DeletionRequestNotFound);

        var (actorId, actorName) = await _w.ActorAsync(ct);
        var cancelled = deletion.Cancel(actorId, actorName, request.Reason!.Trim(), _w.Now);
        if (!cancelled.IsSuccess)
            return Result<AdminTenantDetailDto>.Failure(cancelled.Error);

        await _w.Requests.SaveChangesAsync(ct);
        return await _w.Reader.ReadAsync(request.TenantId, ct);
    }
}

// ---------------------------------------------------------------- Sorgu tanımları

public sealed class TenantClosureUserSpec : Specification<User>, ISingleResultSpecification<User>
{
    public TenantClosureUserSpec(Guid id) => Query.AsNoTracking().Where(u => u.Id == id);
}

public sealed class AdminTenantsSpec : Specification<Tenant>
{
    public AdminTenantsSpec(string? search, int? page = null, int? pageSize = null)
    {
        Query.AsNoTracking().Where(t => t.Name != Tenant.PlatformTenantName);
        if (search is not null)
            Query.Where(t => t.Name.Contains(search));
        if (page is { } p && pageSize is { } size)
            Query.OrderBy(t => t.Name).ThenBy(t => t.Id).Skip((p - 1) * size).Take(size);
    }
}

public sealed class TenantDeletionRequestByIdSpec : Specification<TenantDeletionRequest>, ISingleResultSpecification<TenantDeletionRequest>
{
    public TenantDeletionRequestByIdSpec(Guid id) => Query.Where(r => r.Id == id);
}

public sealed class TenantDeletionRequestsByTenantSpec : Specification<TenantDeletionRequest>
{
    public TenantDeletionRequestsByTenantSpec(Guid tenantId, bool tracked = false)
    {
        Query.Where(r => r.TargetTenantId == tenantId).OrderByDescending(r => r.RequestedAtUtc);
        if (!tracked)
            Query.AsNoTracking();
    }
}

public sealed class TenantDeletionRequestsByTenantsSpec : Specification<TenantDeletionRequest>
{
    public TenantDeletionRequestsByTenantsSpec(Guid[] tenantIds)
        => Query.AsNoTracking().Where(r => tenantIds.Contains(r.TargetTenantId)).OrderByDescending(r => r.RequestedAtUtc);
}

public sealed class CompletedTenantDeletionsSpec : Specification<TenantDeletionRequest>
{
    public CompletedTenantDeletionsSpec(int? page = null, int? pageSize = null)
    {
        Query.AsNoTracking().Where(r => r.Status == TenantDeletionRequestStatus.Completed);
        if (page is { } p && pageSize is { } size)
            Query.OrderByDescending(r => r.CompletedAtUtc).ThenBy(r => r.Id).Skip((p - 1) * size).Take(size);
    }
}

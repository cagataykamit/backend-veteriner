using System.Text.Json;
using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Specifications;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Devices;

/// <summary>Panel köprü satırı (sözleşme §3.1). Anahtarın gizli kısmı ve özeti hiçbir yanıtta yoktur.</summary>
public sealed record DeviceBridgeDto(
    Guid Id,
    Guid ClinicId,
    string Name,
    string KeyPrefix,
    DateTime KeyIssuedAtUtc,
    DateTime CreatedAtUtc,
    bool IsRevoked,
    DateTime? RevokedAtUtc,
    bool IsOnline,
    DateTime? LastSeenAtUtc,
    string? BridgeVersion,
    string? MachineName,
    int? QueueLength,
    string? LastError,
    DateTime? LastErrorAtUtc,
    JsonElement? Listeners);

public sealed record DeviceBridgeListDto(
    IReadOnlyList<DeviceBridgeDto> Items,
    int MaxActivePerClinic,
    int UnmatchedResultCount,
    bool FeatureEnabled);

/// <summary>Oluşturma ve döndürme yanıtı: <see cref="PlainTextKey"/> yalnız burada ve bir kez döner.</summary>
public sealed record DeviceBridgeKeyDto(DeviceBridgeDto Bridge, string PlainTextKey);

public sealed record GetDeviceBridgesQuery(Guid? ClinicId) : IRequest<Result<DeviceBridgeListDto>>;

public sealed record CreateDeviceBridgeCommand(Guid? ClinicId, string? Name)
    : IRequest<Result<DeviceBridgeKeyDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "DeviceBridge.Create";
    public string? AuditTarget => $"ClinicId={ClinicId};Name={Name?.Trim()}";
}

public sealed record RotateDeviceBridgeKeyCommand(Guid Id) : IRequest<Result<DeviceBridgeKeyDto>>, IAuditableRequest
{
    public string AuditAction => "DeviceBridge.RotateKey";
    public string? AuditTarget => $"DeviceBridgeId={Id}";
}

/// <summary>İptal güvenlik işlemidir: salt okunur ya da düşmüş pakette de yapılabilir.</summary>
public sealed record RevokeDeviceBridgeCommand(Guid Id)
    : IRequest<Result>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "DeviceBridge.Revoke";
    public string? AuditTarget => $"DeviceBridgeId={Id}";
}

public sealed class CreateDeviceBridgeCommandValidator : AbstractValidator<CreateDeviceBridgeCommand>
{
    public CreateDeviceBridgeCommandValidator() => RuleFor(x => x.Name).NotEmpty().MaximumLength(DeviceBridge.MaxNameLength);
}

public sealed class DeviceBridgesInScopeSpec : Specification<DeviceBridge>
{
    public DeviceBridgesInScopeSpec(Guid tenantId, ClinicReadScope scope)
    {
        Query.AsNoTracking();
        Query.Where(b => b.TenantId == tenantId).ApplyClinicScope(scope.SingleClinicId, scope.AccessibleClinicIds);
        Query.OrderBy(b => b.RevokedAtUtc.HasValue).ThenBy(b => b.Name);
    }
}

public sealed class ActiveDeviceBridgesOfClinicSpec : Specification<DeviceBridge>
{
    public ActiveDeviceBridgesOfClinicSpec(Guid tenantId, Guid clinicId)
        => Query.Where(b => b.TenantId == tenantId && b.ClinicId == clinicId && b.RevokedAtUtc == null);
}

public sealed class UnmatchedDeviceResultsInScopeSpec : Specification<DeviceResult>
{
    public UnmatchedDeviceResultsInScopeSpec(Guid tenantId, ClinicReadScope scope)
    {
        Query.Where(r => r.TenantId == tenantId && r.Status == DeviceResultStatus.Unmatched)
            .ApplyClinicScope(scope.SingleClinicId, scope.AccessibleClinicIds);
    }
}

internal static class DeviceBridgeRules
{
    public static Result<(Guid TenantId, Guid UserId)> ResolveActor(ITenantContext tenantContext, IClientContext clientContext)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return Result<(Guid, Guid)>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");
        if (clientContext.UserId is not { } userId)
            return Result<(Guid, Guid)>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");
        return Result<(Guid, Guid)>.Success((tenantId, userId));
    }

    public static DeviceBridgeDto ToDto(DeviceBridge b, DateTime nowUtc)
    {
        JsonElement? listeners = null;
        if (b.ListenersJson is { } json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                listeners = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                listeners = null;
            }
        }

        return new DeviceBridgeDto(
            b.Id, b.ClinicId, b.Name, b.KeyPrefix, b.KeyIssuedAtUtc, b.CreatedAtUtc, b.IsRevoked, b.RevokedAtUtc, b.IsOnline(nowUtc),
            b.LastSeenAtUtc, b.BridgeVersion, b.MachineName, b.QueueLength, b.LastError, b.LastErrorAtUtc, listeners);
    }

    /// <summary>Yönetim kapsamı: köprünün kliniği kullanıcının erişebildiği kliniklerden olmalı (değilse 404, varlık sızmaz).</summary>
    public static async Task<Result<DeviceBridge>> LoadManagedAsync(
        IRepository<DeviceBridge> bridges, IClinicReadScopeResolver scopes, Guid tenantId, Guid id, CancellationToken ct)
    {
        var bridge = await bridges.FirstOrDefaultAsync(new DeviceBridgeForUpdateSpec(tenantId, id), ct);
        if (bridge is not null)
        {
            var scope = await scopes.ResolveAsync(tenantId, null, ct);
            if (scope.IsSuccess && scope.Value!.Includes(bridge.ClinicId))
                return Result<DeviceBridge>.Success(bridge);
        }

        return Result<DeviceBridge>.Failure("DeviceBridges.NotFound", "Köprü bulunamadı.");
    }
}

public sealed class GetDeviceBridgesQueryHandler : IRequestHandler<GetDeviceBridgesQuery, Result<DeviceBridgeListDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _scopes;
    private readonly IReadRepository<DeviceBridge> _bridges;
    private readonly IReadRepository<DeviceResult> _results;
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly TimeProvider _timeProvider;

    public GetDeviceBridgesQueryHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopes,
        IReadRepository<DeviceBridge> bridges,
        IReadRepository<DeviceResult> results,
        TenantPlanFeatureEvaluator planFeatures,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _scopes = scopes;
        _bridges = bridges;
        _results = results;
        _planFeatures = planFeatures;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<DeviceBridgeListDto>> Handle(GetDeviceBridgesQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<DeviceBridgeListDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");
        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
            return Result<DeviceBridgeListDto>.Failure(ClinicContextRule.Mismatch("DeviceBridges"));

        var scope = await _scopes.ResolveAsync(tenantId, request.ClinicId ?? _clinicContext.ClinicId, ct);
        if (!scope.IsSuccess)
            return Result<DeviceBridgeListDto>.Failure(scope.Error);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var bridges = await _bridges.ListAsync(new DeviceBridgesInScopeSpec(tenantId, scope.Value!), ct);
        var unmatched = await _results.CountAsync(new UnmatchedDeviceResultsInScopeSpec(tenantId, scope.Value!), ct);
        var enabled = await _planFeatures.IsAllowedAsync(tenantId, PlanFeature.DeviceIntegration, ct);

        return Result<DeviceBridgeListDto>.Success(new DeviceBridgeListDto(
            bridges.Select(b => DeviceBridgeRules.ToDto(b, now)).ToList(), DeviceBridge.MaxActivePerClinic, unmatched, enabled));
    }
}

public sealed class CreateDeviceBridgeCommandHandler : IRequestHandler<CreateDeviceBridgeCommand, Result<DeviceBridgeKeyDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _scopes;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IRepository<DeviceBridge> _bridges;
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly ITransactionLock _locks;
    private readonly TimeProvider _timeProvider;

    public CreateDeviceBridgeCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopes,
        IReadRepository<Clinic> clinics,
        IRepository<DeviceBridge> bridges,
        TenantPlanFeatureEvaluator planFeatures,
        ITransactionLock locks,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _clinicContext = clinicContext;
        _scopes = scopes;
        _clinics = clinics;
        _bridges = bridges;
        _planFeatures = planFeatures;
        _locks = locks;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<DeviceBridgeKeyDto>> Handle(CreateDeviceBridgeCommand request, CancellationToken ct)
    {
        var actor = DeviceBridgeRules.ResolveActor(_tenantContext, _clientContext);
        if (!actor.IsSuccess)
            return Result<DeviceBridgeKeyDto>.Failure(actor.Error);
        var (tenantId, userId) = actor.Value;

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
            return Result<DeviceBridgeKeyDto>.Failure(ClinicContextRule.Mismatch("DeviceBridges"));
        if ((request.ClinicId ?? _clinicContext.ClinicId) is not { } clinicId)
            return Result<DeviceBridgeKeyDto>.Failure("DeviceBridges.ClinicScopeRequired", "Köprünün kurulacağı klinik seçilmelidir.");

        var scope = await _scopes.ResolveAsync(tenantId, clinicId, ct);
        if (!scope.IsSuccess)
            return Result<DeviceBridgeKeyDto>.Failure(scope.Error);
        if (await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, clinicId), ct) is null)
            return Result<DeviceBridgeKeyDto>.Failure("Clinics.NotFound", "Klinik bulunamadı veya kiracıya ait değil.");

        var plan = await _planFeatures.EnsureAllowedAsync(tenantId, PlanFeature.DeviceIntegration, ct);
        if (!plan.IsSuccess)
            return Result<DeviceBridgeKeyDto>.Failure(plan.Error);

        // Sınır sayımı klinik kilidi altında: eşzamanlı iki ekleme sınırı aşamaz (kilit commit'e dek sürer).
        await _locks.AcquireAsync($"device-bridges:{clinicId:N}", ct);
        if (await _bridges.CountAsync(new ActiveDeviceBridgesOfClinicSpec(tenantId, clinicId), ct) >= DeviceBridge.MaxActivePerClinic)
        {
            return Result<DeviceBridgeKeyDto>.Failure(
                "DeviceBridges.LimitReached",
                $"Bir klinikte en fazla {DeviceBridge.MaxActivePerClinic} etkin köprü olabilir; kullanılmayanı iptal edin.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var secret = DeviceBridgeAuth.KeyFormat.Generate();
        var created = DeviceBridge.Create(tenantId, clinicId, request.Name, secret.Prefix, secret.Hash, userId, now);
        if (!created.IsSuccess)
            return Result<DeviceBridgeKeyDto>.Failure(created.Error);

        await _bridges.AddAsync(created.Value!, ct);
        await _bridges.SaveChangesAsync(ct);
        return Result<DeviceBridgeKeyDto>.Success(
            new DeviceBridgeKeyDto(DeviceBridgeRules.ToDto(created.Value!, now), secret.PlainText));
    }
}

public sealed class RotateDeviceBridgeKeyCommandHandler : IRequestHandler<RotateDeviceBridgeKeyCommand, Result<DeviceBridgeKeyDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _scopes;
    private readonly IRepository<DeviceBridge> _bridges;
    private readonly TimeProvider _timeProvider;

    public RotateDeviceBridgeKeyCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicReadScopeResolver scopes,
        IRepository<DeviceBridge> bridges,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _scopes = scopes;
        _bridges = bridges;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<DeviceBridgeKeyDto>> Handle(RotateDeviceBridgeKeyCommand request, CancellationToken ct)
    {
        var actor = DeviceBridgeRules.ResolveActor(_tenantContext, _clientContext);
        if (!actor.IsSuccess)
            return Result<DeviceBridgeKeyDto>.Failure(actor.Error);

        var loaded = await DeviceBridgeRules.LoadManagedAsync(_bridges, _scopes, actor.Value.TenantId, request.Id, ct);
        if (!loaded.IsSuccess)
            return Result<DeviceBridgeKeyDto>.Failure(loaded.Error);
        var bridge = loaded.Value!;

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var secret = DeviceBridgeAuth.KeyFormat.Generate();
        var rotated = bridge.RotateKey(secret.Prefix, secret.Hash, now);
        if (!rotated.IsSuccess)
            return Result<DeviceBridgeKeyDto>.Failure(rotated.Error);

        await _bridges.UpdateAsync(bridge, ct);
        await _bridges.SaveChangesAsync(ct);
        return Result<DeviceBridgeKeyDto>.Success(new DeviceBridgeKeyDto(DeviceBridgeRules.ToDto(bridge, now), secret.PlainText));
    }
}

public sealed class RevokeDeviceBridgeCommandHandler : IRequestHandler<RevokeDeviceBridgeCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _scopes;
    private readonly IRepository<DeviceBridge> _bridges;
    private readonly TimeProvider _timeProvider;

    public RevokeDeviceBridgeCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicReadScopeResolver scopes,
        IRepository<DeviceBridge> bridges,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _scopes = scopes;
        _bridges = bridges;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result> Handle(RevokeDeviceBridgeCommand request, CancellationToken ct)
    {
        var actor = DeviceBridgeRules.ResolveActor(_tenantContext, _clientContext);
        if (!actor.IsSuccess)
            return Result.Failure(actor.Error);

        var loaded = await DeviceBridgeRules.LoadManagedAsync(_bridges, _scopes, actor.Value.TenantId, request.Id, ct);
        if (!loaded.IsSuccess)
            return Result.Failure(loaded.Error);

        var revoked = loaded.Value!.Revoke(actor.Value.UserId, _timeProvider.GetUtcNow().UtcDateTime);
        if (!revoked.IsSuccess)
            return revoked;

        await _bridges.UpdateAsync(loaded.Value!, ct);
        await _bridges.SaveChangesAsync(ct);
        return Result.Success();
    }
}

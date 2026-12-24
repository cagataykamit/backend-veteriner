using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.LabResults.Specs;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Devices;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Devices;

/// <summary>Cihaz numarası (sözleşme §6). <see cref="LabResultId"/> doluysa istem numarasıdır.</summary>
public sealed record DeviceMatchCodeDto(string Code, Guid PetId, Guid? LabResultId, DateTime CreatedAtUtc);

public sealed record GetPetDeviceCodeQuery(Guid PetId) : IRequest<Result<DeviceMatchCodeDto?>>;

/// <summary>Hastanın kalıcı numarası; varsa aynısı döner (idempotent).</summary>
public sealed record AssignPetDeviceCodeCommand(Guid PetId) : IRequest<Result<DeviceMatchCodeDto>>, ITransactionalRequest;

/// <summary>Sonuçsuz lab isteminin numarası; varsa aynısı döner (idempotent).</summary>
public sealed record AssignLabRequestDeviceCodeCommand(Guid LabResultId) : IRequest<Result<DeviceMatchCodeDto>>, ITransactionalRequest;

public sealed class PetDeviceCodeSpec : Specification<DeviceMatchCode>, ISingleResultSpecification<DeviceMatchCode>
{
    public PetDeviceCodeSpec(Guid tenantId, Guid petId)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && c.PetId == petId && c.LabResultId == null);
    }
}

public sealed class LabRequestDeviceCodeSpec : Specification<DeviceMatchCode>, ISingleResultSpecification<DeviceMatchCode>
{
    public LabRequestDeviceCodeSpec(Guid tenantId, Guid labResultId)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && c.LabResultId == labResultId);
    }
}

public sealed class LastDeviceMatchSequenceSpec : Specification<DeviceMatchCode, int>, ISingleResultSpecification<DeviceMatchCode, int>
{
    public LastDeviceMatchSequenceSpec(Guid tenantId)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId).OrderByDescending(c => c.Sequence);
        Query.Select(c => c.Sequence);
    }
}

/// <summary>Numara verme — tek yer: kiracı kilidi altında sıradaki sıra, aynı hedef için tekrar istek mevcut numarayı döner.</summary>
public sealed class DeviceMatchCodeIssuer
{
    private readonly IRepository<DeviceMatchCode> _codes;
    private readonly ITransactionLock _locks;
    private readonly TimeProvider _timeProvider;

    public DeviceMatchCodeIssuer(IRepository<DeviceMatchCode> codes, ITransactionLock locks, TimeProvider timeProvider)
    {
        _codes = codes;
        _locks = locks;
        _timeProvider = timeProvider;
    }

    public async Task<Result<DeviceMatchCodeDto>> IssueAsync(
        Guid tenantId, Guid petId, Guid? labResultId, Guid userId, CancellationToken ct)
    {
        await _locks.AcquireAsync($"device-codes:{tenantId:N}", ct);
        var existing = labResultId is { } lab
            ? await _codes.FirstOrDefaultAsync(new LabRequestDeviceCodeSpec(tenantId, lab), ct)
            : await _codes.FirstOrDefaultAsync(new PetDeviceCodeSpec(tenantId, petId), ct);
        if (existing is not null)
            return Result<DeviceMatchCodeDto>.Success(ToDto(existing));

        var last = await _codes.FirstOrDefaultAsync(new LastDeviceMatchSequenceSpec(tenantId), ct);
        var next = last == 0 ? DeviceMatchCode.FirstSequence : last + 1;
        var created = DeviceMatchCode.Create(tenantId, next, petId, labResultId, userId, _timeProvider.GetUtcNow().UtcDateTime);
        if (!created.IsSuccess)
            return Result<DeviceMatchCodeDto>.Failure(created.Error);

        await _codes.AddAsync(created.Value!, ct);
        await _codes.SaveChangesAsync(ct);
        return Result<DeviceMatchCodeDto>.Success(ToDto(created.Value!));
    }

    public static DeviceMatchCodeDto ToDto(DeviceMatchCode c) => new(c.Code, c.PetId, c.LabResultId, c.CreatedAtUtc);
}

public sealed class GetPetDeviceCodeQueryHandler : IRequestHandler<GetPetDeviceCodeQuery, Result<DeviceMatchCodeDto?>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<DeviceMatchCode> _codes;

    public GetPetDeviceCodeQueryHandler(ITenantContext tenantContext, IReadRepository<Pet> pets, IReadRepository<DeviceMatchCode> codes)
    {
        _tenantContext = tenantContext;
        _pets = pets;
        _codes = codes;
    }

    public async ValueTask<Result<DeviceMatchCodeDto?>> Handle(GetPetDeviceCodeQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<DeviceMatchCodeDto?>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");
        if (await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, request.PetId), ct) is null)
            return Result<DeviceMatchCodeDto?>.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");

        var code = await _codes.FirstOrDefaultAsync(new PetDeviceCodeSpec(tenantId, request.PetId), ct);
        return Result<DeviceMatchCodeDto?>.Success(code is null ? null : DeviceMatchCodeIssuer.ToDto(code));
    }
}

public sealed class AssignPetDeviceCodeCommandHandler : IRequestHandler<AssignPetDeviceCodeCommand, Result<DeviceMatchCodeDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IReadRepository<Pet> _pets;
    private readonly DeviceMatchCodeIssuer _issuer;

    public AssignPetDeviceCodeCommandHandler(
        ITenantContext tenantContext, IClientContext clientContext, IReadRepository<Pet> pets, DeviceMatchCodeIssuer issuer)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _pets = pets;
        _issuer = issuer;
    }

    public async ValueTask<Result<DeviceMatchCodeDto>> Handle(AssignPetDeviceCodeCommand request, CancellationToken ct)
    {
        var actor = DeviceBridgeRules.ResolveActor(_tenantContext, _clientContext);
        if (!actor.IsSuccess)
            return Result<DeviceMatchCodeDto>.Failure(actor.Error);

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(actor.Value.TenantId, request.PetId), ct);
        if (pet is null)
            return Result<DeviceMatchCodeDto>.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");
        var notDeleted = pet.EnsureNotDeleted();
        if (!notDeleted.IsSuccess)
            return Result<DeviceMatchCodeDto>.Failure(notDeleted.Error);

        return await _issuer.IssueAsync(actor.Value.TenantId, pet.Id, null, actor.Value.UserId, ct);
    }
}

public sealed class AssignLabRequestDeviceCodeCommandHandler
    : IRequestHandler<AssignLabRequestDeviceCodeCommand, Result<DeviceMatchCodeDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IReadRepository<LabResult> _labResults;
    private readonly IClinicReadScopeResolver _scopes;
    private readonly DeviceMatchCodeIssuer _issuer;

    public AssignLabRequestDeviceCodeCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IReadRepository<LabResult> labResults,
        IClinicReadScopeResolver scopes,
        DeviceMatchCodeIssuer issuer)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _labResults = labResults;
        _scopes = scopes;
        _issuer = issuer;
    }

    public async ValueTask<Result<DeviceMatchCodeDto>> Handle(AssignLabRequestDeviceCodeCommand request, CancellationToken ct)
    {
        var actor = DeviceBridgeRules.ResolveActor(_tenantContext, _clientContext);
        if (!actor.IsSuccess)
            return Result<DeviceMatchCodeDto>.Failure(actor.Error);

        var lab = await _labResults.FirstOrDefaultAsync(new LabResultForUpdateByIdSpec(actor.Value.TenantId, request.LabResultId), ct);
        if (lab is null || !(await _scopes.ResolveAsync(actor.Value.TenantId, lab.ClinicId, ct)).IsSuccess)
            return Result<DeviceMatchCodeDto>.Failure("LabResults.NotFound", "Laboratuvar kaydı bulunamadı.");
        if (lab.Status != LabResultStatus.Requested)
        {
            return Result<DeviceMatchCodeDto>.Failure(
                "DeviceMatchCodes.NotRequested", "Cihaz numarası yalnız sonuç bekleyen isteme verilir.");
        }

        return await _issuer.IssueAsync(actor.Value.TenantId, lab.PetId, lab.Id, actor.Value.UserId, ct);
    }
}

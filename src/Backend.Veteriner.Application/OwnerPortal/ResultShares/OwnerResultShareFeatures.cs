using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Imaging.Access;
using Backend.Veteriner.Application.LabResults.Specs;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.OwnerPortal.ResultShares;

/// <summary>
/// Paneldeki "Sahibiyle paylaş" kartı (docs/PORTAL_API_CONTRACT.md §15.2). <see cref="CanShare"/>: sonuç kesinleşmiş ve paket portalı
/// içeriyor; değilse <see cref="ShareBlockedCode"/>. <see cref="OwnerPortalLinked"/>: hayvanın sahibinin aktif portal bağı var (yoksa
/// paylaşım kaydedilir ama bildirim gitmez).
/// </summary>
public sealed record OwnerResultShareDto(
    bool IsShared,
    string? OwnerNote,
    DateTime? SharedAtUtc,
    bool CanShare,
    string? ShareBlockedCode,
    bool OwnerPortalLinked);

public sealed record GetOwnerResultShareQuery(OwnerResultKind Kind, Guid ResultId) : IRequest<Result<OwnerResultShareDto>>;

/// <summary>Sonucu hasta sahibiyle paylaşır ya da paylaşılmışsa hekim notunu günceller (ADR-031 AK-8 eki).</summary>
public sealed record ShareResultWithOwnerCommand(OwnerResultKind Kind, Guid ResultId, string? OwnerNote)
    : IRequest<Result<OwnerResultShareDto>>, IAuditableRequest
{
    public string AuditAction => "OwnerResultShare.Share";
    public string? AuditTarget => $"Kind={Kind};ResultId={ResultId}";
}

/// <summary>
/// Paylaşımı kaldırır; sonuç portaldan hemen düşer. Abonelik salt okunurken de çalışır: sahibin göreceği veriyi kısmak güvenli taraftır
/// (bağ kapatma ile aynı).
/// </summary>
public sealed record UnshareResultWithOwnerCommand(OwnerResultKind Kind, Guid ResultId)
    : IRequest<Result<OwnerResultShareDto>>, IAuditableRequest, IIgnoreTenantWriteSubscriptionGuard
{
    public string AuditAction => "OwnerResultShare.Unshare";
    public string? AuditTarget => $"Kind={Kind};ResultId={ResultId}";
}

public sealed class ShareResultWithOwnerCommandValidator : AbstractValidator<ShareResultWithOwnerCommand>
{
    public ShareResultWithOwnerCommandValidator()
    {
        RuleFor(x => x.ResultId).NotEmpty();
        RuleFor(x => x.OwnerNote).MaximumLength(OwnerResultShare.OwnerNoteMaxLength);
    }
}

/// <summary>Personelin erişebildiği sonuç: kiracı, klinik, hayvan ve paylaşılabilirlik (sonucun kendi kuralı).</summary>
public sealed record OwnerResultSubject(Guid TenantId, Guid ClinicId, Guid PetId, OwnerResultKind Kind, Guid ResultId, bool IsShareable);

/// <summary>
/// Paylaşım uçlarının sonucu bulduğu tek yer: lab ve görüntüleme detayıyla aynı kapsam (kiracı + aktif klinik bağlamı + klinik ataması);
/// kapsam dışı kayıt sonucun kendi <c>NotFound</c> koduyla döner (varlık sızdırılmaz).
/// </summary>
public sealed class OwnerResultSubjectResolver
{
    public const string NotFinalCode = "OwnerResultShares.NotFinal";

    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<LabResult> _labResults;
    private readonly IReadRepository<ImagingRecord> _imagingRecords;

    public OwnerResultSubjectResolver(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<LabResult> labResults,
        IReadRepository<ImagingRecord> imagingRecords)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _labResults = labResults;
        _imagingRecords = imagingRecords;
    }

    public async Task<Result<OwnerResultSubject>> ResolveAsync(OwnerResultKind kind, Guid resultId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<OwnerResultSubject>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        return kind switch
        {
            OwnerResultKind.LabResult => await ResolveLabAsync(tenantId, resultId, ct),
            OwnerResultKind.ImagingRecord => await ResolveImagingAsync(tenantId, resultId, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private async Task<Result<OwnerResultSubject>> ResolveLabAsync(Guid tenantId, Guid id, CancellationToken ct)
    {
        var lab = await _labResults.FirstOrDefaultAsync(new LabResultByIdSpec(tenantId, id), ct);
        if (lab is null
            || (_clinicContext.ClinicId is { } contextClinicId && lab.ClinicId != contextClinicId)
            || !(await _clinicScopeResolver.ResolveAsync(tenantId, lab.ClinicId, ct)).IsSuccess)
        {
            return Result<OwnerResultSubject>.Failure("LabResults.NotFound", "Laboratuvar sonucu bulunamadı.");
        }

        return Result<OwnerResultSubject>.Success(
            new(tenantId, lab.ClinicId, lab.PetId, OwnerResultKind.LabResult, lab.Id, lab.ShareableWithOwner));
    }

    private async Task<Result<OwnerResultSubject>> ResolveImagingAsync(Guid tenantId, Guid id, CancellationToken ct)
    {
        var record = await ImagingRecordReadScope.FindReadableAsync(
            _imagingRecords, _clinicContext, _clinicScopeResolver, tenantId, id, ct);
        if (record is null)
            return Result<OwnerResultSubject>.Failure(ImagingRecordReadScope.NotFoundCode, ImagingRecordReadScope.NotFoundMessage);

        return Result<OwnerResultSubject>.Success(
            new(tenantId, record.ClinicId, record.PetId, OwnerResultKind.ImagingRecord, record.Id, record.ShareableWithOwner));
    }
}

/// <summary>Kart durumunu kurar: paylaşım satırı, paket kapısı ve hayvanın sahibinin aktif portal bağı.</summary>
public sealed class OwnerResultShareStatusReader
{
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<OwnerAccountClientLink> _links;

    public OwnerResultShareStatusReader(
        TenantPlanFeatureEvaluator planFeatures,
        IReadRepository<Pet> pets,
        IReadRepository<OwnerAccountClientLink> links)
    {
        _planFeatures = planFeatures;
        _pets = pets;
        _links = links;
    }

    public async Task<OwnerResultShareDto> ReadAsync(OwnerResultSubject subject, OwnerResultShare? share, CancellationToken ct)
    {
        var planAllows = await _planFeatures.IsAllowedAsync(subject.TenantId, PlanFeature.OwnerPortal, ct);
        var blockedCode = !subject.IsShareable ? OwnerResultSubjectResolver.NotFinalCode
            : !planAllows ? TenantPlanFeatureEvaluator.FeatureNotInPlanCode
            : null;

        var clientId = await _pets.FirstOrDefaultAsync(new OwnerResultPetClientSpec(subject.TenantId, subject.PetId), ct);
        var linked = clientId is { } c
                     && await _links.AnyAsync(new ActiveOwnerAccountClientLinkByClientSpec(subject.TenantId, c), ct);

        return new OwnerResultShareDto(
            share?.IsShared ?? false,
            share?.OwnerNote,
            share?.IsShared == true ? share.SharedAtUtc : null,
            blockedCode is null,
            blockedCode,
            linked);
    }
}

public sealed class GetOwnerResultShareQueryHandler : IRequestHandler<GetOwnerResultShareQuery, Result<OwnerResultShareDto>>
{
    private readonly OwnerResultSubjectResolver _subjects;
    private readonly OwnerResultShareStatusReader _status;
    private readonly IReadRepository<OwnerResultShare> _shares;

    public GetOwnerResultShareQueryHandler(
        OwnerResultSubjectResolver subjects,
        OwnerResultShareStatusReader status,
        IReadRepository<OwnerResultShare> shares)
    {
        _subjects = subjects;
        _status = status;
        _shares = shares;
    }

    public async ValueTask<Result<OwnerResultShareDto>> Handle(GetOwnerResultShareQuery request, CancellationToken ct)
    {
        var subject = await _subjects.ResolveAsync(request.Kind, request.ResultId, ct);
        if (!subject.IsSuccess)
            return Result<OwnerResultShareDto>.Failure(subject.Error);

        var share = await _shares.FirstOrDefaultAsync(
            new OwnerResultShareByResultSpec(subject.Value!.TenantId, request.Kind, request.ResultId, track: false), ct);
        return Result<OwnerResultShareDto>.Success(await _status.ReadAsync(subject.Value, share, ct));
    }
}

public sealed class ShareResultWithOwnerCommandHandler : IRequestHandler<ShareResultWithOwnerCommand, Result<OwnerResultShareDto>>
{
    private readonly OwnerResultSubjectResolver _subjects;
    private readonly OwnerResultShareStatusReader _status;
    private readonly OwnerResultSharedNotifier _notifier;
    private readonly TenantPlanFeatureEvaluator _planFeatures;
    private readonly IRepository<OwnerResultShare> _shares;
    private readonly IClientContext _clientContext;
    private readonly TimeProvider _timeProvider;

    public ShareResultWithOwnerCommandHandler(
        OwnerResultSubjectResolver subjects,
        OwnerResultShareStatusReader status,
        OwnerResultSharedNotifier notifier,
        TenantPlanFeatureEvaluator planFeatures,
        IRepository<OwnerResultShare> shares,
        IClientContext clientContext,
        TimeProvider timeProvider)
    {
        _subjects = subjects;
        _status = status;
        _notifier = notifier;
        _planFeatures = planFeatures;
        _shares = shares;
        _clientContext = clientContext;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<OwnerResultShareDto>> Handle(ShareResultWithOwnerCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result<OwnerResultShareDto>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var resolved = await _subjects.ResolveAsync(request.Kind, request.ResultId, ct);
        if (!resolved.IsSuccess)
            return Result<OwnerResultShareDto>.Failure(resolved.Error);

        var subject = resolved.Value!;
        if (!subject.IsShareable)
        {
            return Result<OwnerResultShareDto>.Failure(
                OwnerResultSubjectResolver.NotFinalCode,
                "Yalnız sonuçlanmış ve iptal edilmemiş kayıt hasta sahibiyle paylaşılabilir.");
        }

        var plan = await _planFeatures.EnsureAllowedAsync(subject.TenantId, PlanFeature.OwnerPortal, ct);
        if (!plan.IsSuccess)
            return Result<OwnerResultShareDto>.Failure(plan.Error);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var share = await _shares.FirstOrDefaultAsync(
            new OwnerResultShareByResultSpec(subject.TenantId, subject.Kind, subject.ResultId, track: true), ct);
        var isNew = share is null;
        share ??= OwnerResultShare.Create(subject.TenantId, subject.ClinicId, subject.PetId, subject.Kind, subject.ResultId, now);

        var shared = share.Share(request.OwnerNote, userId, now);
        if (!shared.IsSuccess)
            return Result<OwnerResultShareDto>.Failure(shared.Error);

        if (isNew)
            await _shares.AddAsync(share, ct);
        else
            await _shares.UpdateAsync(share, ct);

        // Bildirim yalnız paylaşılmamıştan paylaşılmışa geçişte; e-posta outbox'a bu kayıtla aynı commit'te yazılır.
        if (shared.Value)
            await _notifier.NotifyAsync(subject, ct);

        try
        {
            await _shares.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return OwnerResultShareConflict.Failure();
        }

        return Result<OwnerResultShareDto>.Success(await _status.ReadAsync(subject, share, ct));
    }
}

public sealed class UnshareResultWithOwnerCommandHandler : IRequestHandler<UnshareResultWithOwnerCommand, Result<OwnerResultShareDto>>
{
    private readonly OwnerResultSubjectResolver _subjects;
    private readonly OwnerResultShareStatusReader _status;
    private readonly IRepository<OwnerResultShare> _shares;
    private readonly IClientContext _clientContext;
    private readonly TimeProvider _timeProvider;

    public UnshareResultWithOwnerCommandHandler(
        OwnerResultSubjectResolver subjects,
        OwnerResultShareStatusReader status,
        IRepository<OwnerResultShare> shares,
        IClientContext clientContext,
        TimeProvider timeProvider)
    {
        _subjects = subjects;
        _status = status;
        _shares = shares;
        _clientContext = clientContext;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<OwnerResultShareDto>> Handle(UnshareResultWithOwnerCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result<OwnerResultShareDto>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var resolved = await _subjects.ResolveAsync(request.Kind, request.ResultId, ct);
        if (!resolved.IsSuccess)
            return Result<OwnerResultShareDto>.Failure(resolved.Error);

        var subject = resolved.Value!;
        var share = await _shares.FirstOrDefaultAsync(
            new OwnerResultShareByResultSpec(subject.TenantId, subject.Kind, subject.ResultId, track: true), ct);
        if (share is not null && share.Unshare(userId, _timeProvider.GetUtcNow().UtcDateTime))
        {
            try
            {
                await _shares.UpdateAsync(share, ct);
                await _shares.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return OwnerResultShareConflict.Failure();
            }
        }

        return Result<OwnerResultShareDto>.Success(await _status.ReadAsync(subject, share, ct));
    }
}

internal static class OwnerResultShareConflict
{
    public static Result<OwnerResultShareDto> Failure() => Result<OwnerResultShareDto>.Failure(
        "OwnerResultShares.ConcurrencyConflict",
        "Paylaşım aynı anda başka biri tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
}

public sealed class OwnerResultShareByResultSpec : Specification<OwnerResultShare>
{
    public OwnerResultShareByResultSpec(Guid tenantId, OwnerResultKind kind, Guid resultId, bool track)
    {
        if (!track)
            Query.AsNoTracking();
        Query.Where(x => x.TenantId == tenantId && x.Kind == kind && x.ResultId == resultId);
    }
}

/// <summary>Sonucun hayvanının müşterisi (aktif bağ ve bildirim için); silinmiş hayvanda boş.</summary>
public sealed class OwnerResultPetClientSpec : Specification<Pet, Guid?>
{
    public OwnerResultPetClientSpec(Guid tenantId, Guid petId)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && p.Id == petId);
        Query.Where(Pet.NotDeleted);
        Query.Select(p => (Guid?)p.ClientId);
    }
}

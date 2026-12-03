using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.OwnerPortal.Invites;

/// <summary>Klinikten davet gönderilebilir mi (yeni müşteri formundaki kutu); docs/PORTAL_API_CONTRACT.md §4.5.</summary>
public sealed record ClinicPortalInviteAvailabilityDto(Guid ClinicId, bool CanInvite, string? BlockedCode);

/// <summary>
/// Toplu davette atlanan müşteriler, nedene göre (her müşteri ilk uymadığı kurala sayılır). <see cref="PreviouslyInvited"/>: daha önce
/// davet edilmiş (bekleyen, süresi dolmuş, iptal edilmiş, kabul edilmiş) ya da portala bağlanmış.
/// </summary>
public sealed record BulkPortalInviteSkippedDto(int EmailMissing, int KvkkDeclined, int PreviouslyInvited);

/// <summary>Toplu davet önizlemesi: kaç müşteriye gider, kaçı neden atlanır, bir istekte en çok kaç davet gider.</summary>
public sealed record BulkPortalInvitePreviewDto(Guid ClinicId, int EligibleCount, BulkPortalInviteSkippedDto Skipped, int MaxPerRequest);

/// <summary>Toplu davet sonucu: gönderilen, sınır nedeniyle bu istekte kalan (yeniden çalıştırınca gider) ve atlananlar.</summary>
public sealed record BulkPortalInviteResultDto(Guid ClinicId, int SentCount, int RemainingCount, BulkPortalInviteSkippedDto Skipped);

public sealed record GetClinicPortalInviteAvailabilityQuery(Guid ClinicId) : IRequest<Result<ClinicPortalInviteAvailabilityDto>>;

public sealed record GetBulkPortalInvitePreviewQuery(Guid ClinicId) : IRequest<Result<BulkPortalInvitePreviewDto>>;

/// <summary>
/// E-postası olan, KVKK Ret olmayan ve hiç davet almamış müşterilere portal daveti gönderir (kullanıcı kararı 2026-12-03;
/// <see cref="OwnerPortalInvitePolicy.CanSendBulkInvite"/>). Tekrar çalıştırılabilir: davet edilenler sonraki çalıştırmada
/// "daha önce davet edilmiş" sayılır. Bir istekte en çok
/// <see cref="OwnerPortalBulkInvitePlanner.MaxPerRequest"/> davet; e-postalar outbox'tan partiler halinde gider.
/// </summary>
public sealed record SendBulkPortalInvitesCommand(Guid ClinicId) : IRequest<Result<BulkPortalInviteResultDto>>, IAuditableRequest
{
    public string AuditAction => "OwnerPortal.Invite.Bulk";
    public string? AuditTarget => $"ClinicId={ClinicId}";
}

public sealed class GetClinicPortalInviteAvailabilityQueryValidator : AbstractValidator<GetClinicPortalInviteAvailabilityQuery>
{
    public GetClinicPortalInviteAvailabilityQueryValidator() => RuleFor(x => x.ClinicId).NotEmpty();
}

public sealed class GetBulkPortalInvitePreviewQueryValidator : AbstractValidator<GetBulkPortalInvitePreviewQuery>
{
    public GetBulkPortalInvitePreviewQueryValidator() => RuleFor(x => x.ClinicId).NotEmpty();
}

public sealed class SendBulkPortalInvitesCommandValidator : AbstractValidator<SendBulkPortalInvitesCommand>
{
    public SendBulkPortalInvitesCommandValidator() => RuleFor(x => x.ClinicId).NotEmpty();
}

/// <summary>Toplu davet planı: kurala uyan müşteriler (sıralı) ve atlananlar.</summary>
public sealed record BulkPortalInvitePlan(IReadOnlyList<Client> Eligible, BulkPortalInviteSkippedDto Skipped);

/// <summary>
/// Kiracının müşterilerini tek kurala (<see cref="OwnerPortalInvitePolicy.CanSendBulkInvite"/>) göre ayırır. Davet ve bağ geçmişi
/// kümeleri tek sorguda okunur (müşteri başına sorgu yok). Peşin, silinmiş ve anonimleştirilmiş kayıtlar sayıma girmez.
/// </summary>
public sealed class OwnerPortalBulkInvitePlanner
{
    /// <summary>Bir istekte gönderilen en çok davet; fazlası "kalan" olarak döner, istek yeniden çalıştırılınca gider.</summary>
    public const int MaxPerRequest = 200;

    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<OwnerAccountClientLink> _links;
    private readonly IReadRepository<OwnerPortalInvite> _invites;

    public OwnerPortalBulkInvitePlanner(
        IReadRepository<Client> clients,
        IReadRepository<OwnerAccountClientLink> links,
        IReadRepository<OwnerPortalInvite> invites)
    {
        _clients = clients;
        _links = links;
        _invites = invites;
    }

    public async Task<BulkPortalInvitePlan> PlanAsync(Guid tenantId, CancellationToken ct)
    {
        var clients = await _clients.ListAsync(new PortalInviteCandidateClientsSpec(tenantId), ct);
        var historyClientIds = (await _invites.ListAsync(new InvitedClientIdsByTenantSpec(tenantId), ct))
            .Concat(await _links.ListAsync(new LinkedClientIdsByTenantSpec(tenantId), ct))
            .ToHashSet();

        var eligible = new List<Client>();
        int emailMissing = 0, kvkkDeclined = 0, previouslyInvited = 0;
        foreach (var client in clients)
        {
            var decision = OwnerPortalInvitePolicy.CanSendBulkInvite(client, historyClientIds.Contains(client.Id));
            if (decision.IsSuccess)
            {
                eligible.Add(client);
                continue;
            }

            switch (decision.Error.Code)
            {
                case "OwnerPortal.ClientEmailMissing": emailMissing++; break;
                case "OwnerPortal.ClientOptedOut": kvkkDeclined++; break;
                case OwnerPortalInvitePolicy.PreviouslyInvitedCode: previouslyInvited++; break;
            }
        }

        return new BulkPortalInvitePlan(eligible, new BulkPortalInviteSkippedDto(emailMissing, kvkkDeclined, previouslyInvited));
    }
}

public sealed class GetClinicPortalInviteAvailabilityQueryHandler
    : IRequestHandler<GetClinicPortalInviteAvailabilityQuery, Result<ClinicPortalInviteAvailabilityDto>>
{
    private readonly OwnerPortalStaffAccess _staffAccess;
    private readonly OwnerPortalInviteIssuer _issuer;

    public GetClinicPortalInviteAvailabilityQueryHandler(OwnerPortalStaffAccess staffAccess, OwnerPortalInviteIssuer issuer)
    {
        _staffAccess = staffAccess;
        _issuer = issuer;
    }

    public async ValueTask<Result<ClinicPortalInviteAvailabilityDto>> Handle(GetClinicPortalInviteAvailabilityQuery request, CancellationToken ct)
    {
        var staff = await _staffAccess.ResolveStaffAsync(ct);
        if (!staff.IsSuccess)
            return Result<ClinicPortalInviteAvailabilityDto>.Failure(staff.Error);

        var clinic = await _issuer.ResolveClinicAsync(staff.Value!.TenantId, staff.Value.UserId, request.ClinicId, ct);
        if (clinic.IsSuccess)
            return Result<ClinicPortalInviteAvailabilityDto>.Success(new(request.ClinicId, true, null));

        // Paket ve klinik ayarı "şu an gönderilemez" durumudur; bağlam/erişim hataları hata olarak döner.
        return clinic.Error.Code is TenantPlanFeatureEvaluator.FeatureNotInPlanCode or ClinicPortalGate.DisabledCode
            ? Result<ClinicPortalInviteAvailabilityDto>.Success(new(request.ClinicId, false, clinic.Error.Code))
            : Result<ClinicPortalInviteAvailabilityDto>.Failure(clinic.Error);
    }
}

public sealed class GetBulkPortalInvitePreviewQueryHandler
    : IRequestHandler<GetBulkPortalInvitePreviewQuery, Result<BulkPortalInvitePreviewDto>>
{
    private readonly OwnerPortalStaffAccess _staffAccess;
    private readonly OwnerPortalInviteIssuer _issuer;
    private readonly OwnerPortalBulkInvitePlanner _planner;

    public GetBulkPortalInvitePreviewQueryHandler(
        OwnerPortalStaffAccess staffAccess,
        OwnerPortalInviteIssuer issuer,
        OwnerPortalBulkInvitePlanner planner)
    {
        _staffAccess = staffAccess;
        _issuer = issuer;
        _planner = planner;
    }

    public async ValueTask<Result<BulkPortalInvitePreviewDto>> Handle(GetBulkPortalInvitePreviewQuery request, CancellationToken ct)
    {
        var staff = await _staffAccess.ResolveStaffAsync(ct);
        if (!staff.IsSuccess)
            return Result<BulkPortalInvitePreviewDto>.Failure(staff.Error);
        var (tenantId, userId) = staff.Value!;

        var clinic = await _issuer.ResolveClinicAsync(tenantId, userId, request.ClinicId, ct);
        if (!clinic.IsSuccess)
            return Result<BulkPortalInvitePreviewDto>.Failure(clinic.Error);

        var plan = await _planner.PlanAsync(tenantId, ct);
        return Result<BulkPortalInvitePreviewDto>.Success(new BulkPortalInvitePreviewDto(
            request.ClinicId, plan.Eligible.Count, plan.Skipped, OwnerPortalBulkInvitePlanner.MaxPerRequest));
    }
}

public sealed class SendBulkPortalInvitesCommandHandler
    : IRequestHandler<SendBulkPortalInvitesCommand, Result<BulkPortalInviteResultDto>>
{
    private readonly OwnerPortalStaffAccess _staffAccess;
    private readonly OwnerPortalInviteIssuer _issuer;
    private readonly OwnerPortalBulkInvitePlanner _planner;
    private readonly IRepository<OwnerPortalInvite> _invites;
    private readonly TimeProvider _timeProvider;

    public SendBulkPortalInvitesCommandHandler(
        OwnerPortalStaffAccess staffAccess,
        OwnerPortalInviteIssuer issuer,
        OwnerPortalBulkInvitePlanner planner,
        IRepository<OwnerPortalInvite> invites,
        TimeProvider timeProvider)
    {
        _staffAccess = staffAccess;
        _issuer = issuer;
        _planner = planner;
        _invites = invites;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<BulkPortalInviteResultDto>> Handle(SendBulkPortalInvitesCommand request, CancellationToken ct)
    {
        var staff = await _staffAccess.ResolveStaffAsync(ct);
        if (!staff.IsSuccess)
            return Result<BulkPortalInviteResultDto>.Failure(staff.Error);
        var (tenantId, userId) = staff.Value!;

        var clinicResult = await _issuer.ResolveClinicAsync(tenantId, userId, request.ClinicId, ct);
        if (!clinicResult.IsSuccess)
            return Result<BulkPortalInviteResultDto>.Failure(clinicResult.Error);
        var clinic = clinicResult.Value!;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var plan = await _planner.PlanAsync(tenantId, ct);
        var batch = plan.Eligible.Take(OwnerPortalBulkInvitePlanner.MaxPerRequest).ToList();

        foreach (var client in batch)
            await _issuer.IssueAsync(userId, clinic, client, [], utcNow, ct);

        // Davetler ve e-postalar (outbox) tek kayıtta yazılır.
        if (batch.Count > 0)
            await _invites.SaveChangesAsync(ct);

        return Result<BulkPortalInviteResultDto>.Success(new BulkPortalInviteResultDto(
            request.ClinicId, batch.Count, plan.Eligible.Count - batch.Count, plan.Skipped));
    }
}

/// <summary>Toplu davet adayları: kiracının peşin olmayan, silinmemiş, anonimleştirilmemiş müşterileri; en eski kayıt önce.</summary>
public sealed class PortalInviteCandidateClientsSpec : Specification<Client>
{
    public PortalInviteCandidateClientsSpec(Guid tenantId)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && !c.IsWalkIn && c.DeletedAtUtc == null && c.AnonymizedAtUtc == null)
            .OrderBy(c => c.CreatedAtUtc)
            .ThenBy(c => c.Id);
    }
}

/// <summary>Kiracıda portal bağı kurulmuş (açık ya da kapalı) müşteri kimlikleri.</summary>
public sealed class LinkedClientIdsByTenantSpec : Specification<OwnerAccountClientLink, Guid>
{
    public LinkedClientIdsByTenantSpec(Guid tenantId)
    {
        Query.AsNoTracking();
        Query.Where(l => l.TenantId == tenantId);
        Query.Select(l => l.ClientId);
    }
}

/// <summary>Kiracıda herhangi bir durumda (bekleyen, kabul, iptal, süresi dolmuş) portal daveti almış müşteri kimlikleri.</summary>
public sealed class InvitedClientIdsByTenantSpec : Specification<OwnerPortalInvite, Guid>
{
    public InvitedClientIdsByTenantSpec(Guid tenantId)
    {
        Query.AsNoTracking();
        Query.Where(i => i.TenantId == tenantId);
        Query.Select(i => i.ClientId);
    }
}

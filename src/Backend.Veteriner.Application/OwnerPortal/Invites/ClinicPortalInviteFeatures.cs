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

/// <summary>Toplu davette atlanan müşteriler, nedene göre (her müşteri ilk uymadığı kurala sayılır).</summary>
public sealed record BulkPortalInviteSkippedDto(int EmailMissing, int KvkkDeclined, int AlreadyLinked, int InvitePending);

/// <summary>Toplu davet önizlemesi: kaç müşteriye gider, kaçı neden atlanır, bir istekte en çok kaç davet gider.</summary>
public sealed record BulkPortalInvitePreviewDto(Guid ClinicId, int EligibleCount, BulkPortalInviteSkippedDto Skipped, int MaxPerRequest);

/// <summary>Toplu davet sonucu: gönderilen, sınır nedeniyle bu istekte kalan (yeniden çalıştırınca gider) ve atlananlar.</summary>
public sealed record BulkPortalInviteResultDto(Guid ClinicId, int SentCount, int RemainingCount, BulkPortalInviteSkippedDto Skipped);

public sealed record GetClinicPortalInviteAvailabilityQuery(Guid ClinicId) : IRequest<Result<ClinicPortalInviteAvailabilityDto>>;

public sealed record GetBulkPortalInvitePreviewQuery(Guid ClinicId) : IRequest<Result<BulkPortalInvitePreviewDto>>;

/// <summary>
/// E-postası olan, davet kuralına uyan (KVKK Ret değil, portala bağlı değil, bekleyen daveti yok) müşterilere portal daveti gönderir
/// (kullanıcı kararı 2026-12-03). Tekrar çalıştırılabilir: davet edilenler bekleyen davet olarak atlanır. Bir istekte en çok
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

/// <summary>Toplu davet planı: kurala uyan müşteriler (sıralı), atlananlar ve uyanların süresi dolmuş bekleyen davetleri (iptal edilir).</summary>
public sealed record BulkPortalInvitePlan(
    IReadOnlyList<Client> Eligible,
    BulkPortalInviteSkippedDto Skipped,
    ILookup<Guid, OwnerPortalInvite> StalePendingByClient);

/// <summary>
/// Kiracının müşterilerini tek kurala (<see cref="OwnerPortalInvitePolicy.CanSendNewInvite"/>, <see cref="OwnerPortalInviteMode.SkipIfPending"/>)
/// göre ayırır. Bağ ve bekleyen davet kümeleri tek sorguda okunur (müşteri başına sorgu yok). Peşin, silinmiş ve anonimleştirilmiş
/// kayıtlar sayıma girmez.
/// </summary>
public sealed class OwnerPortalBulkInvitePlanner
{
    /// <summary>Bir istekte gönderilen en çok davet; fazlası "kalan" olarak döner, istek yeniden çalıştırılınca gider.</summary>
    public const int MaxPerRequest = 200;

    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<OwnerAccountClientLink> _links;
    private readonly IRepository<OwnerPortalInvite> _invites;

    public OwnerPortalBulkInvitePlanner(
        IReadRepository<Client> clients,
        IReadRepository<OwnerAccountClientLink> links,
        IRepository<OwnerPortalInvite> invites)
    {
        _clients = clients;
        _links = links;
        _invites = invites;
    }

    public async Task<BulkPortalInvitePlan> PlanAsync(Guid tenantId, DateTime utcNow, CancellationToken ct)
    {
        var clients = await _clients.ListAsync(new PortalInviteCandidateClientsSpec(tenantId), ct);
        var linkedClientIds = (await _links.ListAsync(new ActiveLinkedClientIdsByTenantSpec(tenantId), ct)).ToHashSet();
        var pending = await _invites.ListAsync(new PendingOwnerPortalInvitesByTenantSpec(tenantId), ct);
        var usablePendingClientIds = pending.Where(i => i.IsUsable(utcNow)).Select(i => i.ClientId).ToHashSet();

        var eligible = new List<Client>();
        int emailMissing = 0, kvkkDeclined = 0, alreadyLinked = 0, invitePending = 0;
        foreach (var client in clients)
        {
            var decision = OwnerPortalInvitePolicy.CanSendNewInvite(
                client,
                linkedClientIds.Contains(client.Id),
                usablePendingClientIds.Contains(client.Id),
                OwnerPortalInviteMode.SkipIfPending);
            if (decision.IsSuccess)
            {
                eligible.Add(client);
                continue;
            }

            switch (decision.Error.Code)
            {
                case "OwnerPortal.ClientEmailMissing": emailMissing++; break;
                case "OwnerPortal.ClientOptedOut": kvkkDeclined++; break;
                case OwnerPortalInvitePolicy.AlreadyLinkedCode: alreadyLinked++; break;
                case OwnerPortalInvitePolicy.InvitePendingCode: invitePending++; break;
            }
        }

        return new BulkPortalInvitePlan(
            eligible,
            new BulkPortalInviteSkippedDto(emailMissing, kvkkDeclined, alreadyLinked, invitePending),
            pending.Where(i => !i.IsUsable(utcNow)).ToLookup(i => i.ClientId));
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
    private readonly TimeProvider _timeProvider;

    public GetBulkPortalInvitePreviewQueryHandler(
        OwnerPortalStaffAccess staffAccess,
        OwnerPortalInviteIssuer issuer,
        OwnerPortalBulkInvitePlanner planner,
        TimeProvider timeProvider)
    {
        _staffAccess = staffAccess;
        _issuer = issuer;
        _planner = planner;
        _timeProvider = timeProvider;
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

        var plan = await _planner.PlanAsync(tenantId, _timeProvider.GetUtcNow().UtcDateTime, ct);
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
        var plan = await _planner.PlanAsync(tenantId, utcNow, ct);
        var batch = plan.Eligible.Take(OwnerPortalBulkInvitePlanner.MaxPerRequest).ToList();

        foreach (var client in batch)
            await _issuer.IssueAsync(userId, clinic, client, plan.StalePendingByClient[client.Id], utcNow, ct);

        // Davetler, süresi dolmuş bekleyenlerin iptali ve e-postalar (outbox) tek kayıtta yazılır.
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

/// <summary>Kiracıda aktif portal bağı olan müşteri kimlikleri.</summary>
public sealed class ActiveLinkedClientIdsByTenantSpec : Specification<OwnerAccountClientLink, Guid>
{
    public ActiveLinkedClientIdsByTenantSpec(Guid tenantId)
    {
        Query.AsNoTracking();
        Query.Where(l => l.TenantId == tenantId && l.Status == OwnerAccountClientLinkStatus.Active);
        Query.Select(l => l.ClientId);
    }
}

/// <summary>Kiracının bekleyen davetleri (süresi dolmuşlar dahil; dolmuşlar yeni davetle iptal edilir).</summary>
public sealed class PendingOwnerPortalInvitesByTenantSpec : Specification<OwnerPortalInvite>
{
    public PendingOwnerPortalInvitesByTenantSpec(Guid tenantId)
        => Query.Where(i => i.TenantId == tenantId && i.Status == OwnerPortalInviteStatus.Pending);
}

using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Shared;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.OwnerPortal.Invites;

/// <summary>
/// Klinik panelinden portal daveti gönderimi — tek yer (tek davet, kayıtla davet, toplu davet; docs/PORTAL_API_CONTRACT.md §4.2, §4.5).
/// Klinik kapısı (paket, klinik bağlamı, aktiflik, atama, klinik portalı açık) <see cref="ResolveClinicAsync"/>; müşteri kuralı
/// <see cref="OwnerPortalInvitePolicy.CanSendInvite"/> (tek) ve <see cref="OwnerPortalInvitePolicy.CanSendBulkInvite"/> (toplu, planlayıcıda);
/// davetin yazımı ve e-postası (outbox) <see cref="IssueAsync"/>.
/// Kaydetmek çağıranın işidir: iptal edilen eski davet, yeni davet ve e-posta aynı kayıtta yazılır.
/// </summary>
public sealed class OwnerPortalInviteIssuer
{
    private readonly IClinicContext _clinicContext;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<OwnerAccountClientLink> _links;
    private readonly IRepository<OwnerPortalInvite> _invites;
    private readonly IOwnerPortalSecretGenerator _secrets;
    private readonly ITokenHashService _hash;
    private readonly IEmailSender _email;
    private readonly OwnerPortalOptions _portalOptions;
    private readonly AppOptions _appOptions;
    private readonly OwnerPortalStaffAccess _staffAccess;
    private readonly ClinicPortalGate _clinicPortal;
    private readonly TenantPlanFeatureEvaluator _planFeatures;

    public OwnerPortalInviteIssuer(
        IClinicContext clinicContext,
        IReadRepository<Clinic> clinics,
        IReadRepository<OwnerAccountClientLink> links,
        IRepository<OwnerPortalInvite> invites,
        IOwnerPortalSecretGenerator secrets,
        ITokenHashService hash,
        IEmailSender email,
        IOptions<OwnerPortalOptions> portalOptions,
        IOptions<AppOptions> appOptions,
        OwnerPortalStaffAccess staffAccess,
        ClinicPortalGate clinicPortal,
        TenantPlanFeatureEvaluator planFeatures)
    {
        _clinicContext = clinicContext;
        _clinics = clinics;
        _links = links;
        _invites = invites;
        _secrets = secrets;
        _hash = hash;
        _email = email;
        _portalOptions = portalOptions.Value;
        _appOptions = appOptions.Value;
        _staffAccess = staffAccess;
        _clinicPortal = clinicPortal;
        _planFeatures = planFeatures;
    }

    /// <summary>
    /// Daveti gönderen klinik: paket portalı içermeli, klinik context-first (<paramref name="requestedClinicId"/> yalnız bağlam yoksa
    /// veya uyuşmazlık denetimi için), aktif, kullanıcı atanmış ve kliniğin portalı açık olmalı.
    /// </summary>
    public async Task<Result<Clinic>> ResolveClinicAsync(Guid tenantId, Guid userId, Guid? requestedClinicId, CancellationToken ct)
    {
        var planAllows = await _planFeatures.EnsureAllowedAsync(tenantId, PlanFeature.OwnerPortal, ct);
        if (!planAllows.IsSuccess)
            return Result<Clinic>.Failure(planAllows.Error);

        if (ClinicContextRule.Conflicts(requestedClinicId, _clinicContext.ClinicId))
        {
            return Result<Clinic>.Failure(
                ClinicContextRule.Mismatch("OwnerPortal", "İstek clinicId değeri aktif klinik bağlamı ile uyuşmuyor."));
        }

        if ((_clinicContext.ClinicId ?? requestedClinicId) is not { } clinicId)
        {
            return Result<Clinic>.Failure(
                "OwnerPortal.ClinicRequired",
                "Daveti gönderen klinik belirtilmelidir (aktif klinik veya clinicId).");
        }

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, clinicId), ct);
        if (clinic is not { IsActive: true })
            return Result<Clinic>.Failure("OwnerPortal.ClinicInvalid", "Klinik bulunamadı veya pasif.");

        var clinicAccess = await _staffAccess.EnsureClinicAssignedAsync(userId, clinic.Id, ct);
        if (!clinicAccess.IsSuccess)
            return Result<Clinic>.Failure(clinicAccess.Error);

        if (!await _clinicPortal.IsEnabledAsync(tenantId, clinic.Id, ct))
            return Result<Clinic>.Failure(ClinicPortalGate.DisabledCode, "Bu klinikte hasta sahibi portalı kapalı; davet gönderilemez.");

        return Result<Clinic>.Success(clinic);
    }

    /// <summary>Personelin gönderdiği tek davet: kuralı (<see cref="OwnerPortalInvitePolicy.CanSendInvite"/>) uygular, bekleyen davetlerin yerine yenisini yazar.</summary>
    public async Task<Result<OwnerPortalInvite>> InviteClientAsync(
        Guid userId, Clinic clinic, Client client, DateTime utcNow, CancellationToken ct)
    {
        var hasActiveLink =
            await _links.FirstOrDefaultAsync(new ActiveOwnerAccountClientLinkByClientSpec(clinic.TenantId, client.Id), ct) is not null;

        var allowed = OwnerPortalInvitePolicy.CanSendInvite(client, hasActiveLink);
        if (!allowed.IsSuccess)
            return Result<OwnerPortalInvite>.Failure(allowed.Error);

        var pending = await _invites.ListAsync(new PendingOwnerPortalInvitesByClientSpec(clinic.TenantId, client.Id), ct);
        return Result<OwnerPortalInvite>.Success(await IssueAsync(userId, clinic, client, pending, utcNow, ct));
    }

    /// <summary>
    /// Kuralı geçmiş müşteriye daveti yazar: önceki bekleyen davetler iptal edilir (tek geçerli bağlantı), davet e-postası outbox'a girer.
    /// Ham token yalnız e-postadadır.
    /// </summary>
    public async Task<OwnerPortalInvite> IssueAsync(
        Guid userId, Clinic clinic, Client client, IEnumerable<OwnerPortalInvite> previousPending, DateTime utcNow, CancellationToken ct)
    {
        foreach (var pending in previousPending)
            pending.Revoke(userId, utcNow);

        var rawToken = _secrets.CreateToken();
        var invite = OwnerPortalInvite.CreatePending(
            clinic.TenantId,
            clinic.Id,
            client.Id,
            client.Email!,
            _hash.ComputeSha256(rawToken),
            userId,
            utcNow.AddDays(_portalOptions.InviteExpiryDays),
            utcNow);

        var message = OwnerPortalEmails.Invite(
            clinic.Name,
            OwnerPortalEmails.InviteLink(_portalOptions, _appOptions, rawToken),
            _portalOptions.InviteExpiryDays);
        await _email.SendAsync(invite.Email, message.Subject, message.Body, ct);

        await _invites.AddAsync(invite, ct);
        return invite;
    }
}

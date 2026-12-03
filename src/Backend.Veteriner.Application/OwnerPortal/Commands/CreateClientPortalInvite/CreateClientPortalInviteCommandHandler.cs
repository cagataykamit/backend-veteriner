using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Contracts;
using Backend.Veteriner.Application.OwnerPortal.Invites;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.OwnerPortal.Commands.CreateClientPortalInvite;

public sealed class CreateClientPortalInviteCommandHandler
    : IRequestHandler<CreateClientPortalInviteCommand, Result<ClientPortalInviteDto>>
{
    private readonly OwnerPortalStaffAccess _staffAccess;
    private readonly OwnerPortalInviteIssuer _issuer;
    private readonly IRepository<OwnerPortalInvite> _invites;
    private readonly TimeProvider _timeProvider;

    public CreateClientPortalInviteCommandHandler(
        OwnerPortalStaffAccess staffAccess,
        OwnerPortalInviteIssuer issuer,
        IRepository<OwnerPortalInvite> invites,
        TimeProvider timeProvider)
    {
        _staffAccess = staffAccess;
        _issuer = issuer;
        _invites = invites;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ClientPortalInviteDto>> Handle(CreateClientPortalInviteCommand request, CancellationToken ct)
    {
        var scopeResult = await _staffAccess.ResolveClientAsync(request.ClientId, ct);
        if (!scopeResult.IsSuccess)
            return Result<ClientPortalInviteDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        var clinic = await _issuer.ResolveClinicAsync(scope.TenantId, scope.UserId, request.ClinicId, ct);
        if (!clinic.IsSuccess)
            return Result<ClientPortalInviteDto>.Failure(clinic.Error);

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var mode = request.ReplacePending ? OwnerPortalInviteMode.ReplacePending : OwnerPortalInviteMode.SkipIfPending;
        var invite = await _issuer.InviteClientAsync(scope.UserId, clinic.Value!, scope.Client, mode, utcNow, ct);
        if (!invite.IsSuccess)
            return Result<ClientPortalInviteDto>.Failure(invite.Error);

        // Eski davetlerin iptali, yeni davet ve e-posta (outbox) tek kayıtta yazılır.
        await _invites.SaveChangesAsync(ct);

        return Result<ClientPortalInviteDto>.Success(ClientPortalInviteDto.From(invite.Value!, utcNow));
    }
}

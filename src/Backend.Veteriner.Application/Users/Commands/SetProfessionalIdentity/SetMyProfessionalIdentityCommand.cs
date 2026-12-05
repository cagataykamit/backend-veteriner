using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Users.Commands.SetProfessionalIdentity;

/// <summary>Oturum açmış kullanıcının hekim kimlik bilgilerini (unvan, diploma no, oda sicil no) tam değiştirir; boş alan temizlenir.</summary>
public sealed record SetMyProfessionalIdentityCommand(string? Title, string? DiplomaNumber, string? ChamberRegistrationNumber)
    : IRequest<Result>;

public sealed class SetMyProfessionalIdentityCommandHandler : IRequestHandler<SetMyProfessionalIdentityCommand, Result>
{
    private readonly IUserRepository _users;
    private readonly IClientContext _client;
    private readonly TimeProvider _timeProvider;

    public SetMyProfessionalIdentityCommandHandler(IUserRepository users, IClientContext client, TimeProvider timeProvider)
    {
        _users = users;
        _client = client;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result> Handle(SetMyProfessionalIdentityCommand request, CancellationToken ct)
    {
        if (_client.UserId is not { } userId)
        {
            return Result.Failure(
                "Auth.Unauthorized.UserContextMissing",
                "Kullanıcı kimliği token içinde bulunamadı.");
        }

        var user = await _users.GetByIdAsync(userId, ct);
        if (user is null)
            return Result.Failure("Users.NotFound", "Kullanıcı bulunamadı.");

        var result = user.SetProfessionalIdentity(
            request.Title, request.DiplomaNumber, request.ChamberRegistrationNumber, _timeProvider.GetUtcNow().UtcDateTime);
        if (!result.IsSuccess)
            return result;

        await _users.SaveChangesAsync(ct);
        return Result.Success();
    }
}

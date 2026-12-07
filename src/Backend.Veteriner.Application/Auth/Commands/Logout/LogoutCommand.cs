using Backend.Veteriner.Application.Common.Abstractions;
using Mediator;

namespace Backend.Veteriner.Application.Auth.Commands.Logout;

public sealed record LogoutCommand(string RefreshToken)
    : IRequest<Unit>, IAuditableRequest
{
    string IAuditableRequest.AuditAction => "Session.Logout";
    // Jeton denetim kaydına yazılmaz (gövdede de maskelenir); parola sıfırlama komutlarıyla aynı biçim.
    string IAuditableRequest.AuditTarget => "RefreshToken=***";
}

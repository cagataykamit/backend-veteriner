using System.Diagnostics;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Common.Constants;
using Backend.Veteriner.Application.Devices;
using Backend.Veteriner.Domain.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Backend.Veteriner.Api.Auth;

/// <summary>
/// Köprü anahtarı şeması (ADR-059 K3; docs/DEVICE_INTEGRATION_API_CONTRACT.md §2). Yalnız <see cref="DeviceBridgeAuth.Policy"/> bu şemayı
/// ister; panel politikaları JWT ile kalır, bu yüzden köprü anahtarı panelde, panel JWT'si burada geçmez. Kural
/// <see cref="DeviceBridgeAccess"/>'tedir; burada yalnız başlık okunur ve 401 gövdesi yazılır.
/// </summary>
public sealed class DeviceBridgeKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private const string FailureItemKey = "DeviceBridge.AuthFailure";

    public DeviceBridgeKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.ContainsKey(HeaderNames.Authorization))
            return Fail(DeviceBridgeErrors.BearerNotAccepted);

        var values = Request.Headers[DeviceBridgeAuth.HeaderName];
        if (values.Count > 1)
            return Fail(DeviceBridgeErrors.KeyInvalid);

        var access = Context.RequestServices.GetRequiredService<DeviceBridgeAccess>();
        var result = await access.AuthenticateAsync(values.ToString(), Context.RequestAborted);
        if (!result.IsSuccess)
            return Fail(result.Error);

        var caller = result.Value!;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(DeviceBridgeAuth.PrincipalTypeClaim, DeviceBridgeAuth.BridgePrincipalType),
                new Claim(DeviceBridgeAuth.BridgeIdClaim, caller.BridgeId.ToString()),
            ],
            Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var error = Context.Items[FailureItemKey] is Error e ? e : DeviceBridgeErrors.KeyMissing;
        Response.Headers.WWWAuthenticate = $"ApiKey header=\"{DeviceBridgeAuth.HeaderName}\"";
        return WriteProblemAsync(StatusCodes.Status401Unauthorized, "Yetkisiz erişim", error);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        => WriteProblemAsync(StatusCodes.Status403Forbidden, "Erişim reddedildi", DeviceBridgeErrors.KeyInvalid);

    private AuthenticateResult Fail(Error error)
    {
        Context.Items[FailureItemKey] = error;
        return AuthenticateResult.Fail(error.Code);
    }

    private async Task WriteProblemAsync(int status, string title, Error error)
    {
        if (Response.HasStarted)
            return;

        var traceId = Activity.Current?.Id ?? Context.TraceIdentifier;
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Type = $"https://httpstatuses.io/{status}",
            Detail = error.Message,
            Instance = Request.Path,
        };
        problem.Extensions["code"] = error.Code;
        problem.Extensions["traceId"] = traceId;
        problem.Extensions["correlationId"] =
            (Context.Items.TryGetValue(Correlation.HeaderName, out var cid) ? cid?.ToString() : null) ?? traceId;
        problem.AddTimestamp(Context);

        Response.StatusCode = status;
        Response.ContentType = "application/problem+json";
        await Response.WriteAsJsonAsync(problem);
    }
}

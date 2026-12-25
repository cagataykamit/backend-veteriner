using System.Text.RegularExpressions;

namespace Backend.Veteriner.Application.Common.Auditing;

/// <summary>
/// Yolunda gizli anahtar taşıyan uçlar (<c>…/invites/{token}</c>; portal ve ekip daveti): ham davet anahtarı denetim kaydına ve
/// uygulama loguna yazılmaz (PORTAL_API_CONTRACT.md §2). Kural tek yerde: denetim yazıcısı ve log zenginleştirici buradan geçer.
/// </summary>
public static partial class SecretRoutePath
{
    /// <summary>Yalnız anonim davet uçları; panelin davet kimliği taşıyan yolları (<c>tenants/{id}/invites/{inviteId}</c>) gizli değildir.</summary>
    [GeneratedRegex(@"(?<=/api/(portal/v[^/]+|v[^/]+/public)/invites/)[^/]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InviteToken();

    public static string? Mask(string? path)
        => path is null ? null : InviteToken().Replace(path, "***");
}

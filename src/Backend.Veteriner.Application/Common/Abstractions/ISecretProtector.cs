namespace Backend.Veteriner.Application.Common.Abstractions;

/// <summary>
/// Gizli verinin (entegratör ve mesajlaşma hesabı kimlik bilgileri) şifrelenmesi (ADR-036 ilke 6). Altyapıda ASP.NET Data Protection;
/// <c>purpose</c> amaçları birbirinden ayırır (bir amaçla şifrelenen diğeriyle çözülmez).
/// Çözülemeyen değer <c>null</c> döner; içerik günlüğe yazılmaz.
/// </summary>
public interface ISecretProtector
{
    string Protect(string purpose, string plaintext);

    string? Unprotect(string purpose, string protectedValue);
}

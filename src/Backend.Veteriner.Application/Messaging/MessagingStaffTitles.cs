using Backend.Veteriner.Application.Clinics.Veterinarians;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>
/// Hasta sahibine gösterilen görev (tek yer): rol adından türetilir, panelin rol adlarıyla aynı sözcükler. Birden çok rolde hekimlik öne
/// geçer (kliniği yöneten hekim, hasta sahibi için hekimdir).
/// </summary>
public static class MessagingStaffTitles
{
    private static readonly (string RoleName, string Title)[] ByPriority =
    [
        (ClinicVeterinarianRules.ClaimName, "Hekim"),
        ("ClinicAdmin", "Klinik yöneticisi"),
        ("Owner", "İşletme sahibi"),
        ("Admin", "İşletme yöneticisi"),
        ("Sekreter", "Sekreter"),
    ];

    /// <summary>Tanınan rol yoksa <c>null</c>; yalnız ad gösterilir.</summary>
    public static string? Resolve(IReadOnlyCollection<string> roleNames)
        => ByPriority.FirstOrDefault(t => roleNames.Contains(t.RoleName, StringComparer.OrdinalIgnoreCase)).Title;

    public static bool IsVeterinarian(IReadOnlyCollection<string> roleNames)
        => roleNames.Contains(ClinicVeterinarianRules.ClaimName, StringComparer.OrdinalIgnoreCase);
}

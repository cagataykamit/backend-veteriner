namespace Backend.Veteriner.Application.Vaccinations;

/// <summary>
/// Aşı hatırlatma e-postasının metni (süreç denetimi 65). Hizmet bilgilendirmesidir, tanıtım içermez. Kliniğin telefonu ve
/// online randevu açıksa kliniğe özel randevu bağlantısı eklenir.
/// </summary>
public static class VaccinationReminderEmail
{
    public const string Subject = "Aşı hatırlatması";

    /// <param name="isPlanned">Planlı aşı (true) ya da uygulanmış aşının sonraki dozu (false).</param>
    /// <param name="whenText">İstanbul saatiyle gün ("05.12.2026") ya da saati belli planda gün ve saat.</param>
    /// <param name="bookingLink">Klinik online randevu alıyorsa bağlantı; yoksa null.</param>
    public static string Body(
        string recipientName,
        string petName,
        string vaccineName,
        bool isPlanned,
        string whenText,
        string clinicName,
        string? clinicPhone,
        string? bookingLink)
    {
        var body = $"Sayın {recipientName},\n";
        body += isPlanned
            ? $"{petName} için {vaccineName} aşısı {whenText} tarihine planlandı.\n\n"
            : $"{petName} için {vaccineName} aşısının sonraki dozu {whenText} tarihinde yapılmalı.\n\n";

        if (!string.IsNullOrWhiteSpace(bookingLink))
            body += $"Randevu almak için:\n{bookingLink}\n\n";

        body += string.IsNullOrWhiteSpace(clinicPhone)
            ? "Sorularınız için kliniğimizle iletişime geçebilirsiniz.\n\n"
            : $"Sorularınız ve randevu için kliniğimizi arayabilirsiniz: {clinicPhone.Trim()}\n\n";

        return body + clinicName;
    }
}

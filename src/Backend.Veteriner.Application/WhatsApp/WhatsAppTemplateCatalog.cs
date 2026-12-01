using System.Text.Json;
using Backend.Veteriner.Domain.WhatsApp;

namespace Backend.Veteriner.Application.WhatsApp;

/// <summary>
/// Vetinity'nin WhatsApp şablonları — tek yer (ADR-057 K4). Utility kategorisi; asgari veri: hayvan adı, tarih, klinik adı ve
/// telefonu. Teşhis, ilaç ya da aşı adı, tutar ve tanıtım yazılmaz (Meta politikası; tanıtım şablonu marketing'e geçirir). Meta kuralı:
/// gövde değişkenle başlayamaz ve bitemez, iki değişken yan yana olamaz. Metin değişirse Meta'da yeni adla yeniden onaylatılır;
/// parametre sırası değişmez.
/// </summary>
public static class WhatsAppTemplateCatalog
{
    public const string DefaultAppointmentTemplateName = "vetinity_randevu_hatirlatma";
    public const string DefaultVaccinationTemplateName = "vetinity_asi_hatirlatma";

    /// <summary>Meta'nın her yeni WhatsApp hesabında hazır gelen örnek şablonu (deneme iletisi için).</summary>
    public const string HelloWorldTemplateName = "hello_world";
    public const string HelloWorldLanguage = "en_US";

    /// <summary>Son satır: hasta sahibi "İPTAL" yazınca WhatsApp izni kapanır (<see cref="WhatsAppStopWords"/>, ADR-057 K8).</summary>
    public const string OptOutLine = "Almak istemiyorsanız İPTAL yazın.";

    /// <summary>{{1}} hayvan adı, {{2}} tarih ve saat, {{3}} klinik adı, {{4}} klinik telefonu.</summary>
    public const string AppointmentBody =
        "Merhaba, {{1}} için {{2}} tarihindeki randevunuzu hatırlatırız.\n\n{{3}}\nDeğişiklik için kliniği arayın: {{4}}\n\n" + OptOutLine;

    /// <summary>{{1}} hayvan adı, {{2}} tarih, {{3}} klinik adı, {{4}} klinik telefonu.</summary>
    public const string VaccinationBody =
        "Merhaba, {{1}} için aşı tarihi yaklaşıyor: {{2}}.\n\n{{3}}\nRandevu için kliniği arayın: {{4}}\n\n" + OptOutLine;

    public static readonly IReadOnlyList<string> AppointmentExample = ["Pamuk", "02.12.2026 10:30", "Örnek Veteriner Kliniği", "0212 000 00 00"];
    public static readonly IReadOnlyList<string> VaccinationExample = ["Pamuk", "02.12.2026", "Örnek Veteriner Kliniği", "0212 000 00 00"];

    public static IReadOnlyList<string> AppointmentParameters(string petName, string localDateTime, string clinicName, string clinicPhone)
        => [Param(petName), localDateTime, Param(clinicName), clinicPhone];

    public static IReadOnlyList<string> VaccinationParameters(string petName, string localDate, string clinicName, string clinicPhone)
        => [Param(petName), localDate, Param(clinicName), clinicPhone];

    /// <summary>Bağlantıdaki adlarla Meta'ya gönderilecek iki şablon.</summary>
    public static IReadOnlyList<WhatsAppTemplateDefinition> Definitions(WhatsAppConnection connection) =>
    [
        new(connection.AppointmentTemplateName, connection.TemplateLanguage, AppointmentBody, AppointmentExample),
        new(connection.VaccinationTemplateName, connection.TemplateLanguage, VaccinationBody, VaccinationExample),
    ];

    public static string Serialize(IReadOnlyList<string> parameters) => JsonSerializer.Serialize(parameters);

    public static IReadOnlyList<string> Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Meta parametre kuralı: yeni satır, sekme ve dörtten fazla ardışık boşluk olmaz, boş olamaz. Ad 60 karakterle sınırlanır
    /// (şablon toplam uzunluğu).
    /// </summary>
    private static string Param(string value)
    {
        var text = string.Join(' ', (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0)
            return "-";
        return text.Length > 60 ? text[..60] : text;
    }
}

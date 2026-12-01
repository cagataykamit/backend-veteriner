using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.Clients;

namespace Backend.Veteriner.Application.Clients.Contracts.Dtos;

/// <param name="PreferredContactChannel">Tercih edilen kanal (yalnız bilgi); <c>None</c> = tercih yok.</param>
/// <param name="RemindersOptedOut">true ise otomatik aşı/randevu hatırlatması gönderilmez.</param>
/// <param name="KvkkConsentStatus">KVKK açık rıza formu sonucu (ADR-021); <c>None</c> = form alınmadı.</param>
/// <param name="KvkkConsentRecordedOn">İmzalı formun tarihi (yyyy-MM-dd); yalnız Kabul/Ret iken dolu.</param>
/// <param name="KvkkConsentRecordedByUserId">Rıza durumunu işaretleyen kullanıcı.</param>
/// <param name="KvkkConsentRecordedByName">İşaretleyen kullanıcının görünen adı (bulunamazsa null).</param>
/// <param name="KvkkConsentTemplateVersion">İşaretleme anındaki açık rıza metni sürümü (ADR-032; 0 = varsayılan metin, null = bilinmiyor).</param>
/// <param name="KvkkConsentTemplateHash">İşaretleme anındaki açık rıza metninin SHA-256 özeti (64 karakter hex) veya null.</param>
/// <param name="RowVersion">Base64 kayıt sürümü; <c>PUT /clients/{id}/kvkk-consent</c> için zorunlu.</param>
/// <param name="Invoicing">Fatura kimliği, TCKN/VKN maskeli (ADR-036).</param>
/// <param name="Notes">Kliniğin iç notu; liste, arama ve hızlı kayıt yanıtlarında yoktur.</param>
/// <param name="DeletedAtUtc">Doluysa müşteri silinmiştir (ADR-054); kart "Silindi" bandıyla açılır, düzenleme 409 <c>Clients.Deleted</c>.</param>
/// <param name="DeletedByUserId">Silen kullanıcı; aktif kayıtta null.</param>
/// <param name="DeletedByUserName">Silen kullanıcının görünen adı ("Silinenler" listesiyle aynı çözüm; bulunamazsa null).</param>
/// <param name="AnonymizedAtUtc">Doluysa müşteri KVKK talebiyle anonimleştirilmiştir (ADR-055); kart "Anonimleştirildi" bandıyla açılır, geri yükleme yoktur.</param>
/// <param name="WhatsAppConsent">WhatsApp'tan hatırlatma izni (ADR-057 K7).</param>
public sealed record ClientDetailDto(
    Guid Id,
    Guid TenantId,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    string FullName,
    string? Email,
    string? Phone,
    string? Address,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ContactChannel PreferredContactChannel,
    bool RemindersOptedOut,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] KvkkConsentStatus KvkkConsentStatus,
    DateOnly? KvkkConsentRecordedOn,
    Guid? KvkkConsentRecordedByUserId,
    string? KvkkConsentRecordedByName,
    int? KvkkConsentTemplateVersion,
    string? KvkkConsentTemplateHash,
    string RowVersion,
    ClientInvoicingSummaryDto Invoicing,
    string? Notes,
    DateTime? DeletedAtUtc = null,
    Guid? DeletedByUserId = null,
    string? DeletedByUserName = null,
    DateTime? AnonymizedAtUtc = null,
    ClientWhatsAppConsentDto? WhatsAppConsent = null);

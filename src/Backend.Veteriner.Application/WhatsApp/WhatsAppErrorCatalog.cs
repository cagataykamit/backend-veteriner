namespace Backend.Veteriner.Application.WhatsApp;

/// <summary>
/// Meta hata kodlarının sınıfı ve Türkçe karşılığı — tek yer (ADR-057 K6; sözleşme WHATSAPP_API_CONTRACT.md §6). Gönderim, bağlantı
/// sınaması ve webhook aynı tabloyu kullanır. Kodlar Meta'nın Cloud API hata kodları belgesinden; bilinmeyen kod HTTP durumuna göre
/// sınıflanır ve Meta'nın kendi metni eklenir.
/// </summary>
public static class WhatsAppErrorCatalog
{
    public static WhatsAppApiError Map(int? httpStatus, int? code, string? metaMessage)
    {
        var codeText = code?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (code is { } c && Known.TryGetValue(c, out var known))
            return new WhatsAppApiError(known.Kind, codeText, known.Message, known.RetryAfter);

        // Graph API yetki ve izin hataları: 10, 190 ve 200–299 (izin) aralığı.
        if (code is 10 or 190 || code is >= 200 and <= 299)
            return new WhatsAppApiError(WhatsAppErrorKind.Authorization, codeText, AuthorizationMessage);

        return httpStatus switch
        {
            401 or 403 => new WhatsAppApiError(WhatsAppErrorKind.Authorization, codeText, AuthorizationMessage),
            429 => new WhatsAppApiError(WhatsAppErrorKind.RateLimited, codeText, RateLimitMessage, TimeSpan.FromMinutes(1)),
            null or >= 500 => new WhatsAppApiError(WhatsAppErrorKind.Transient, codeText, TransientMessage),
            _ => new WhatsAppApiError(
                WhatsAppErrorKind.InvalidRequest,
                codeText,
                string.IsNullOrWhiteSpace(metaMessage) ? "Meta isteği reddetti." : $"Meta isteği reddetti: {Clip(metaMessage)}"),
        };
    }

    /// <summary>Ağ hatası ya da zaman aşımı.</summary>
    public static WhatsAppApiError Network() => new(WhatsAppErrorKind.Transient, null, TransientMessage);

    public const string AuthorizationMessage =
        "Meta erişim belirteci geçersiz, süresi dolmuş ya da yetkisi yok. Meta Business ayarlarından yeni kalıcı belirteç üretip girin.";

    public const string TransientMessage = "Meta şu an yanıt vermiyor; ileti birazdan yeniden denenecek.";

    public const string RateLimitMessage = "Meta gönderim hızı sınırına ulaşıldı; ileti birazdan yeniden denenecek.";

    private static readonly IReadOnlyDictionary<int, (WhatsAppErrorKind Kind, string Message, TimeSpan? RetryAfter)> Known =
        new Dictionary<int, (WhatsAppErrorKind, string, TimeSpan?)>
        {
            // Geçici
            [1] = (WhatsAppErrorKind.Transient, TransientMessage, null),
            [2] = (WhatsAppErrorKind.Transient, TransientMessage, null),
            [131000] = (WhatsAppErrorKind.Transient, TransientMessage, null),
            [131016] = (WhatsAppErrorKind.Transient, TransientMessage, null),
            [133004] = (WhatsAppErrorKind.Transient, TransientMessage, null),

            // Hız ve gönderim sınırı
            [4] = (WhatsAppErrorKind.RateLimited, RateLimitMessage, TimeSpan.FromMinutes(5)),
            [80007] = (WhatsAppErrorKind.RateLimited, RateLimitMessage, TimeSpan.FromMinutes(5)),
            [130429] = (WhatsAppErrorKind.RateLimited, RateLimitMessage, TimeSpan.FromMinutes(1)),
            [131056] = (WhatsAppErrorKind.RateLimited,
                "Aynı kişiye kısa sürede çok ileti gönderildi; ileti birazdan yeniden denenecek.", TimeSpan.FromMinutes(5)),
            [131048] = (WhatsAppErrorKind.RateLimited,
                "Meta, numaranızın gönderimini kalite nedeniyle sınırladı (engelleme ya da şikâyet). İleti 1 saat sonra yeniden denenecek; "
                + "WhatsApp Manager'da numara kalitesini kontrol edin.", TimeSpan.FromHours(1)),

            // Hesap düzeyinde kalıcı sorun: otomatik gönderim durur
            [131042] = (WhatsAppErrorKind.AccountBlocked,
                "Meta ödeme sorunu: WhatsApp hesabınıza geçerli bir ödeme yöntemi ekleyin (Meta Business ayarları > Ödemeler).", null),
            [131031] = (WhatsAppErrorKind.AccountBlocked,
                "Meta WhatsApp hesabınızı kilitledi. Meta Business Suite'teki bildirimi kontrol edin.", null),
            [368] = (WhatsAppErrorKind.AccountBlocked,
                "Meta politika ihlali nedeniyle numaranızı geçici olarak engelledi. WhatsApp Manager'daki bildirimi kontrol edin.", null),
            [130497] = (WhatsAppErrorKind.AccountBlocked,
                "WhatsApp hesabınızın bu ülkedeki numaralara ileti göndermesi kısıtlı.", null),
            [131045] = (WhatsAppErrorKind.AccountBlocked,
                "Numara WhatsApp'a kayıtlı değil ya da sertifikası geçersiz. WhatsApp Manager'da numaranın kaydını tamamlayın.", null),
            [133010] = (WhatsAppErrorKind.AccountBlocked,
                "Numara WhatsApp Cloud API'ye kayıtlı değil. WhatsApp Manager'da numaranın kaydını tamamlayın.", null),
            [131037] = (WhatsAppErrorKind.AccountBlocked,
                "Numaranın görünen adı Meta onayı bekliyor; onaylanınca ileti gönderilebilir.", null),

            // Alıcı
            [131026] = (WhatsAppErrorKind.RecipientUnreachable,
                "İleti teslim edilemedi: alıcı WhatsApp kullanmıyor, WhatsApp'ın güncel şartlarını kabul etmemiş ya da uygulaması çok eski.", null),
            [131049] = (WhatsAppErrorKind.RecipientUnreachable,
                "Meta bu iletiyi alıcıya teslim etmedi (alıcının aldığı ileti sayısını sınırlıyor).", null),
            [130472] = (WhatsAppErrorKind.RecipientUnreachable, "Meta bu alıcıya ileti teslim etmedi (Meta deneyi).", null),
            [131021] = (WhatsAppErrorKind.RecipientUnreachable, "Alıcı numarası gönderen numarayla aynı.", null),
            [131030] = (WhatsAppErrorKind.RecipientUnreachable,
                "Alıcı test numarasının izinli listesinde değil. Meta test numarasıyla yalnız izin verdiğiniz numaralara ileti gider.", null),
            [131050] = (WhatsAppErrorKind.RecipientUnreachable, "Alıcı bu işletmeden ileti almayı durdurmuş.", null),

            // Şablon
            [132000] = (WhatsAppErrorKind.Template, "Şablondaki değişken sayısı gönderilenle uyuşmuyor. Şablonu Vetinity metniyle yeniden oluşturun.", null),
            [132001] = (WhatsAppErrorKind.Template, "Şablon bu adla ya da dilde yok veya henüz onaylanmadı.", null),
            [132005] = (WhatsAppErrorKind.Template, "Doldurulan şablon metni çok uzun.", null),
            [132007] = (WhatsAppErrorKind.Template, "Şablon metni Meta biçim kuralına uymuyor.", null),
            [132012] = (WhatsAppErrorKind.Template, "Şablon değişkeninin biçimi uymuyor.", null),
            [132015] = (WhatsAppErrorKind.Template, "Şablon düşük kalite nedeniyle Meta tarafından duraklatıldı.", null),
            [132016] = (WhatsAppErrorKind.Template, "Şablon Meta tarafından kalıcı olarak kapatıldı; yeni adla yeniden oluşturun.", null),

            // Geçersiz istek
            [100] = (WhatsAppErrorKind.InvalidRequest, "Meta isteği geçersiz buldu (kimlik ya da parametre hatalı).", null),
            [131008] = (WhatsAppErrorKind.InvalidRequest, "Meta isteğinde zorunlu bir alan eksik.", null),
            [131009] = (WhatsAppErrorKind.InvalidRequest, "Meta isteğindeki bir değer geçersiz (ör. telefon biçimi).", null),
            [131051] = (WhatsAppErrorKind.InvalidRequest, "İleti türü desteklenmiyor.", null),
        };

    private static string Clip(string text) => text.Length > 200 ? text[..200] : text;
}

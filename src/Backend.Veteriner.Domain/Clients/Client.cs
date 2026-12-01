using System.Linq.Expressions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Clients;

/// <summary>
/// Kiracıya bağlı müşteri (hayvan sahibi).
/// Telefon domain'de opsiyonel (eski ve içe aktarılmış kayıt); yeni kayıtta zorunluluk uygulama katmanındaki ClientPhoneRule'dadır.
/// Doluysa <see cref="TurkishMobilePhone"/> ile 905XXXXXXXXX saklanır (Phone ve PhoneNormalized aynı).
/// </summary>
public sealed class Client : AggregateRoot, ITenantOwned, IChangeTracked
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }
    public string FullName { get; private set; } = default!;
    /// <summary>Trim + küçük harf; boşsa null.</summary>
    public string? Email { get; private set; }
    /// <summary>Türkiye cep standardı 12 hane (905XXXXXXXXX) veya null.</summary>
    public string? Phone { get; private set; }
    /// <summary>Serbest metin adres; boş/whitespace ise null.</summary>
    public string? Address { get; private set; }
    /// <summary>Mükerrer (ad+telefon) için; Phone ile aynı standart.</summary>
    public string? PhoneNormalized { get; private set; }

    /// <summary>Peşin müşterinin sabit adı (doğrudan satış, ADR-016); kiracıda tek kayıt.</summary>
    public const string WalkInFullName = "Peşin müşteri";

    /// <summary>Müşterisiz perakende satışın yazıldığı sistem müşterisi; düzenlenemez, kiracıda en fazla bir.</summary>
    public bool IsWalkIn { get; private set; }

    /// <summary>Tercih edilen iletişim kanalı (yalnız bilgi); varsayılan <see cref="ContactChannel.None"/>.</summary>
    public ContactChannel PreferredContactChannel { get; private set; } = ContactChannel.None;

    /// <summary>Müşteri otomatik hatırlatma istemiyor; true iken aşı/randevu hatırlatma adaylarından dışlanır.</summary>
    public bool RemindersOptedOut { get; private set; }

    /// <summary>
    /// Otomatik hatırlatma alabilen müşteri koşulu (tek kural; hatırlatma aday sorguları bunu kullanır). Silinen müşteri
    /// hatırlatma almaz (ADR-054 K2).
    /// </summary>
    public static readonly Expression<Func<Client, bool>> AcceptsReminders = c => !c.RemindersOptedOut && c.DeletedAtUtc == null;

    private static readonly Func<Client, bool> AcceptsRemindersCompiled = AcceptsReminders.Compile();

    /// <summary>Bellekteki kayıt için <see cref="AcceptsReminders"/> (bekleme listesi teklifi, TIER-018).</summary>
    public bool IsAcceptingReminders => AcceptsRemindersCompiled(this);

    /// <summary>
    /// WhatsApp'tan hatırlatma izni (ADR-057 K7; Meta opt-in). Varsayılan kapalı; mevcut müşteriler kapalı başlar. Yalnız
    /// <see cref="SetWhatsAppConsent"/> ile değişir; son değişikliğin zamanı, kişisi ve kaynağı tutulur.
    /// </summary>
    public bool WhatsAppRemindersAllowed { get; private set; }
    public DateTime? WhatsAppConsentChangedAtUtc { get; private set; }

    /// <summary>Değiştiren personel; portal ve yanıtla değişince <c>null</c>.</summary>
    public Guid? WhatsAppConsentChangedByUserId { get; private set; }
    public WhatsAppConsentSource? WhatsAppConsentSource { get; private set; }

    /// <summary>
    /// WhatsApp hatırlatması alabilen müşteri (tek kural): izin açık ve <see cref="AcceptsReminders"/> ("Hatırlatma istemiyor" her
    /// kanalda geçerlidir).
    /// </summary>
    public static readonly Expression<Func<Client, bool>> AcceptsWhatsAppReminders =
        c => c.WhatsAppRemindersAllowed && !c.RemindersOptedOut && c.DeletedAtUtc == null;

    /// <summary>
    /// WhatsApp iznini açar ya da kapatır; değer değişmiyorsa hiçbir şey yazılmaz ve <c>false</c> döner (denetim yalnız değişene).
    /// Peşin, silinmiş ya da anonimleştirilmiş müşteride izin açılamaz.
    /// </summary>
    public bool SetWhatsAppConsent(bool allowed, WhatsAppConsentSource source, Guid? userId, DateTime utcNow)
    {
        if (allowed && (IsWalkIn || DeletedAtUtc is not null || AnonymizedAtUtc is not null))
            return false;
        if (WhatsAppRemindersAllowed == allowed)
            return false;

        WhatsAppRemindersAllowed = allowed;
        WhatsAppConsentChangedAtUtc = utcNow;
        WhatsAppConsentChangedByUserId = userId;
        WhatsAppConsentSource = source;
        UpdatedAtUtc = utcNow;
        return true;
    }

    /// <summary>KVKK açık rıza formu sonucu (ADR-021); varsayılan <see cref="KvkkConsentStatus.None"/>. Yalnız <see cref="RecordKvkkConsent"/> ile değişir.</summary>
    public KvkkConsentStatus KvkkConsentStatus { get; private set; } = KvkkConsentStatus.None;

    /// <summary>İmzalı formun alındığı gün (İstanbul takvim günü); yalnız Kabul/Ret iken dolu.</summary>
    public DateOnly? KvkkConsentRecordedOn { get; private set; }

    /// <summary>Rıza durumunu işaretleyen kullanıcı; yalnız Kabul/Ret iken dolu.</summary>
    public Guid? KvkkConsentRecordedByUserId { get; private set; }

    /// <summary>
    /// İşaretleme anında geçerli klinik açık rıza metninin sürümü (ADR-032; 0 = taslak varsayılan metin). Yalnız Kabul/Ret iken dolu;
    /// null = sürüm bilinmiyor (ADR-032 öncesi kayıtlar geriye dönük doldurulmaz).
    /// </summary>
    public int? KvkkConsentTemplateVersion { get; private set; }

    /// <summary>İşaretleme anındaki açık rıza metninin SHA-256 özeti (64 karakter hex); <see cref="KvkkConsentTemplateVersion"/> ile birlikte dolu/boş.</summary>
    public string? KvkkConsentTemplateHash { get; private set; }

    public const int MaxTaxOfficeLength = 100;
    public const int MaxLegalNameLength = 300;
    public const int MaxBillingProvinceLength = 80;
    public const int MaxBillingDistrictLength = 80;
    public const int MaxBillingAddressLineLength = 500;
    public const int MaxNotesLength = 4000;

    /// <summary>Kliniğin iç notu (meslek, tercih, uyarı; eski programlardaki "açıklama"); sahip portalına açılmaz. Yalnız <see cref="ApplyNotes"/> ile değişir.</summary>
    public string? Notes { get; private set; }

    /// <summary>Fatura alıcısı türü (ADR-036); <c>null</c> = belirtilmemiş. Fatura kimliği alanları yalnız <see cref="ApplyInvoicingIdentity"/> ile değişir.</summary>
    public ClientPersonType? PersonType { get; private set; }

    /// <summary>TCKN (yalnız bireysel); yanıtlarda maskeli döner (<see cref="TurkishTaxIdentity.Mask"/>).</summary>
    public string? NationalId { get; private set; }

    /// <summary>Vergi numarası (yalnız kurumsal): 10 haneli VKN veya şahıs şirketinde 11 haneli TCKN; yanıtlarda maskeli döner.</summary>
    public string? TaxNumber { get; private set; }

    /// <summary>Vergi dairesi (yalnız kurumsal).</summary>
    public string? TaxOffice { get; private set; }

    /// <summary>Unvan (yalnız kurumsal).</summary>
    public string? LegalName { get; private set; }

    /// <summary>Fatura adresi: il.</summary>
    public string? BillingProvince { get; private set; }

    /// <summary>Fatura adresi: ilçe.</summary>
    public string? BillingDistrict { get; private set; }

    /// <summary>Fatura adresi: adres satırı.</summary>
    public string? BillingAddressLine { get; private set; }

    /// <summary>Yumuşak silme anı (ADR-054); doluysa kayıt listelerden, aramadan ve hatırlatmalardan çıkar, geçmiş kayıtlar korunur.</summary>
    public DateTime? DeletedAtUtc { get; private set; }

    /// <summary>Silen kullanıcı; yalnız <see cref="DeletedAtUtc"/> doluyken dolu.</summary>
    public Guid? DeletedByUserId { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    /// <summary>KVKK anonimleştirme anı (ADR-055); kalıcı işlem izidir, geri alınamaz.</summary>
    public DateTime? AnonymizedAtUtc { get; private set; }

    /// <summary>Anonimleştiren kullanıcı; yalnız <see cref="AnonymizedAtUtc"/> doluyken dolu.</summary>
    public Guid? AnonymizedByUserId { get; private set; }

    public bool IsAnonymized => AnonymizedAtUtc is not null;

    /// <summary>Silinmemiş müşteri koşulu (tek kural; liste, arama, seçici ve sayım sorguları bunu kullanır, ADR-054 K2).</summary>
    public static readonly Expression<Func<Client, bool>> NotDeleted = c => c.DeletedAtUtc == null;

    /// <summary>SQL Server rowversion — eşzamanlı güncelleme için.</summary>
    public byte[] RowVersion { get; private set; } = default!;

    private Client() { }

    public static Client CreateWalkIn(Guid tenantId, DateTime utcNow)
        => new(tenantId, WalkInFullName, utcNow) { IsWalkIn = true };

    public Client(Guid tenantId, string fullName, DateTime utcNow, string? phone = null, string? email = null, string? address = null)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ArgumentException("Ad soyad boş olamaz.", nameof(fullName));

        TenantId = tenantId;
        CreatedAtUtc = utcNow;
        UpdatedAtUtc = null;
        FullName = fullName.Trim();
        Email = NormalizeEmailForStorage(email);
        ApplyPhone(phone);
        Address = NormalizeAddress(address);
    }

    public void UpdateDetails(string fullName, string? email, string? phone, string? address, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ArgumentException("Ad soyad boş olamaz.", nameof(fullName));
        FullName = fullName.Trim();
        Email = NormalizeEmailForStorage(email);
        ApplyPhone(phone);
        Address = NormalizeAddress(address);
        UpdatedAtUtc = utcNow;
    }

    /// <summary>
    /// İletişim tercihlerini günceller; <c>null</c> parametre mevcut değere dokunmaz (PUT tam değiştirme olduğu için
    /// alanı bilmeyen eski istemci tercihi silmesin). Kanal tercihi <see cref="ContactChannel.None"/> ile temizlenir.
    /// </summary>
    public Result ApplyContactPreferences(ContactChannel? preferredChannel, bool? remindersOptedOut)
    {
        if (preferredChannel is { } channel && !Enum.IsDefined(channel))
            return Result.Failure("Clients.Validation", "Geçersiz iletişim kanalı.");

        if (preferredChannel is { } newChannel)
            PreferredContactChannel = newChannel;
        if (remindersOptedOut is { } optedOut)
            RemindersOptedOut = optedOut;
        return Result.Success();
    }

    /// <summary>
    /// Müşteri notunu yazar: <c>null</c> mevcut nota dokunmaz (alanı bilmeyen eski istemci notu silmez); kenar boşluğu kırpılır,
    /// boş metin notu temizler; en çok <see cref="MaxNotesLength"/> karakter. Kural yalnızca burada yaşar.
    /// </summary>
    public Result ApplyNotes(string? notes)
    {
        if (notes is null)
            return Result.Success();

        var text = NormalizeOptional(notes);
        if (text is { Length: > MaxNotesLength })
            return Result.Failure("Clients.Validation", $"Müşteri notu en fazla {MaxNotesLength} karakter olabilir.");

        Notes = text;
        return Result.Success();
    }

    /// <summary>
    /// Hasta sahibi hatırlatmaları kendisi açabilir mi (APPT-014): KVKK "Ret" kaydı varken hayır. Ret hatırlatmayı kapatır
    /// (ADR-025 madde 4); sahibin portal tercihi klinikteki imzalı rıza kaydının yerine geçmez, bayrağı klinik elle açar.
    /// </summary>
    public bool OwnerCanEnableReminders => KvkkConsentStatus != KvkkConsentStatus.Declined;

    /// <summary>
    /// Hasta sahibinin portaldan kendi hatırlatma tercihi (APPT-014). Personel tercihiyle aynı bayrağı
    /// (<see cref="RemindersOptedOut"/>) değiştirir; aday dışlama yine <see cref="AcceptsReminders"/> ile tek yerdedir.
    /// Kapatma her zaman serbesttir; açma <see cref="OwnerCanEnableReminders"/> değilse reddedilir. Değer değişmiyorsa kayıt
    /// güncellenmez. Kural yalnızca burada yaşar.
    /// </summary>
    public Result SetRemindersOptedOutByOwner(bool optedOut, DateTime utcNow)
    {
        if (!optedOut && !OwnerCanEnableReminders)
        {
            return Result.Failure(
                "Clients.RemindersKvkkDeclined",
                "Klinikteki KVKK açık rıza kaydınız \"Ret\" olduğu için hatırlatmalar açılamaz; açmak için kliniğinizle görüşün.");
        }

        if (RemindersOptedOut == optedOut)
            return Result.Success();

        RemindersOptedOut = optedOut;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>
    /// Fatura kimliğini tam değiştirir (ADR-036 Dilim 1; tüm alanlar isteğe bağlı). Kişi türü yokken kimlik/vergi alanı,
    /// bireyselde vergi numarası/vergi dairesi/unvan, kurumsalda TCKN alanı verilemez; TCKN doluysa geçerli TCKN, vergi
    /// numarası doluysa geçerli VKN veya (şahıs şirketi) geçerli TCKN olmalıdır (<see cref="TurkishTaxIdentity"/>).
    /// Adres alanları kişi türünden bağımsızdır. Kural yalnızca burada yaşar.
    /// </summary>
    public Result ApplyInvoicingIdentity(
        ClientPersonType? personType,
        string? nationalId,
        string? taxNumber,
        string? taxOffice,
        string? legalName,
        string? billingProvince,
        string? billingDistrict,
        string? billingAddressLine,
        DateTime utcNow)
    {
        if (personType is { } type && !Enum.IsDefined(type))
            return InvoicingInvalid("Geçersiz kişi türü.");

        var tckn = TurkishTaxIdentity.Normalize(nationalId);
        var vkn = TurkishTaxIdentity.Normalize(taxNumber);
        var office = NormalizeOptional(taxOffice);
        var name = NormalizeOptional(legalName);
        var province = NormalizeOptional(billingProvince);
        var district = NormalizeOptional(billingDistrict);
        var addressLine = NormalizeOptional(billingAddressLine);

        var hasCorporateFields = vkn is not null || office is not null || name is not null;
        switch (personType)
        {
            case null when tckn is not null || hasCorporateFields:
                return InvoicingInvalid("Kişi türü seçilmeden kimlik veya vergi bilgisi girilemez.");
            case ClientPersonType.Individual when hasCorporateFields:
                return InvoicingInvalid("Bireysel müşteride VKN, vergi dairesi ve unvan girilmez.");
            case ClientPersonType.Corporate when tckn is not null:
                return InvoicingInvalid("Kurumsal müşteride TCKN alanı kullanılmaz; şahıs şirketi TCKN'sini vergi numarası olarak girin.");
        }

        if (tckn is not null && !TurkishTaxIdentity.IsValidNationalId(tckn))
            return InvoicingInvalid("TCKN geçersiz.");
        if (vkn is not null && !TurkishTaxIdentity.IsValidTaxpayerIdentity(vkn))
            return InvoicingInvalid("Vergi numarası geçersiz (10 haneli VKN veya 11 haneli TCKN).");
        if (office is { Length: > MaxTaxOfficeLength }
            || name is { Length: > MaxLegalNameLength }
            || province is { Length: > MaxBillingProvinceLength }
            || district is { Length: > MaxBillingDistrictLength }
            || addressLine is { Length: > MaxBillingAddressLineLength })
            return InvoicingInvalid("Fatura bilgisi alanı izin verilen uzunluğu aşıyor.");

        PersonType = personType;
        NationalId = tckn;
        TaxNumber = vkn;
        TaxOffice = office;
        LegalName = name;
        BillingProvince = province;
        BillingDistrict = district;
        BillingAddressLine = addressLine;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>
    /// KVKK açık rıza formu sonucunu kaydeder (ADR-021). Kabul/Ret: tarih verilmezse bugün, bugünden ileri olamaz;
    /// işaretleyen kullanıcı yazılır. Yok (yanlış girişin geri alınması): tarih verilemez, tarih ve kullanıcı temizlenir.
    /// Ret, hatırlatma istemiyor bayrağını (<see cref="RemindersOptedOut"/>) açar (ADR-025 madde 4); Kabul ve Yok bayrağa dokunmaz,
    /// bayrak yalnız elle kapanır (yanlışlıkla hatırlatma gitmesin diye güvenli taraf).
    /// Kabul/Ret, o anki açık rıza metninin sürümünü ve özetini yazar (ADR-032; ikisi birlikte verilir ya da ikisi de null = bilinmiyor);
    /// Yok bunları da temizler. Kural yalnızca burada yaşar.
    /// </summary>
    public Result RecordKvkkConsent(
        KvkkConsentStatus status,
        DateOnly? recordedOn,
        DateOnly today,
        Guid recordedByUserId,
        int? templateVersion,
        string? templateHash,
        DateTime utcNow)
    {
        switch (status)
        {
            case KvkkConsentStatus.None:
                if (recordedOn.HasValue)
                    return Result.Failure("Clients.Validation", "Rıza durumu 'Yok' iken tarih verilemez.");
                KvkkConsentStatus = KvkkConsentStatus.None;
                KvkkConsentRecordedOn = null;
                KvkkConsentRecordedByUserId = null;
                KvkkConsentTemplateVersion = null;
                KvkkConsentTemplateHash = null;
                break;

            case KvkkConsentStatus.Accepted:
            case KvkkConsentStatus.Declined:
                if (recordedOn > today)
                    return Result.Failure("Clients.Validation", "Rıza tarihi gelecekte olamaz.");
                if (recordedByUserId == Guid.Empty)
                    return Result.Failure("Clients.Validation", "İşaretleyen kullanıcı geçersiz.");
                if (templateVersion.HasValue != (templateHash is not null)
                    || templateVersion < ClinicKvkkFormTemplate.DefaultTextVersion
                    || (templateHash is not null && templateHash.Length != ClinicKvkkFormTemplate.TextHashLength))
                    return Result.Failure("Clients.Validation", "Rıza metni sürümü geçersiz.");
                KvkkConsentStatus = status;
                KvkkConsentRecordedOn = recordedOn ?? today;
                KvkkConsentRecordedByUserId = recordedByUserId;
                KvkkConsentTemplateVersion = templateVersion;
                KvkkConsentTemplateHash = templateHash;
                if (status == KvkkConsentStatus.Declined)
                    RemindersOptedOut = true;
                break;

            default:
                return Result.Failure("Clients.Validation", "Geçersiz rıza durumu.");
        }

        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>
    /// Yumuşak silme (ADR-054 K1/K5): peşin müşteri silinemez; açık iş varsa (<paramref name="blockers"/>) nedenlerin tamamıyla
    /// reddedilir; zaten silinmişse değişiklik yapılmaz. Hastaların birlikte silinmesi çağıranın işidir
    /// (<see cref="Pets.Pet.DeleteWithClient"/>). Kural yalnızca burada yaşar.
    /// </summary>
    public Result Delete(Guid deletedByUserId, DateTime utcNow, RecordDeletionBlockers blockers)
    {
        if (IsWalkIn)
            return Result.Failure("Clients.WalkInReadOnly", "Peşin müşteri sistem kaydıdır; silinemez.");
        if (IsDeleted)
            return Result.Success();
        if (deletedByUserId == Guid.Empty)
            return Result.Failure("Clients.Validation", "Silen kullanıcı geçersiz.");
        if (blockers.IsBlocking)
            return Result.Failure(blockers.ToError("Clients.DeleteBlocked", "Müşteri"));

        DeletedAtUtc = utcNow;
        DeletedByUserId = deletedByUserId;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>
    /// Silinmiş müşteriyi geri yükler (ADR-054 K6; süre sınırı yok). Silinmemişse değişiklik yapılmaz. Anonimleştirilmiş müşteri
    /// geri yüklenemez (ADR-055 K1).
    /// </summary>
    public Result Restore(DateTime utcNow)
    {
        if (IsAnonymized)
            return Result.Failure("Clients.Anonymized", "Müşteri KVKK talebiyle anonimleştirildi; geri yüklenemez.");
        if (!IsDeleted)
            return Result.Success();

        DeletedAtUtc = null;
        DeletedByUserId = null;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>
    /// KVKK anonimleştirme (ADR-055 K1-K3): kişisel alanlar silinir, ad sabit değere döner, kayıt yumuşak silinir (silinmemişse) ve
    /// işlem izi yazılır. Peşin müşteri anonimleştirilemez; açık iş varsa (<paramref name="blockers"/>) nedenlerin tamamıyla
    /// reddedilir; zaten anonimse değişiklik yapılmaz. KVKK rıza kaydı ispat için kalır. Hastalar ve kopyalar çağıranın işidir.
    /// </summary>
    public Result Anonymize(Guid userId, DateTime utcNow, RecordDeletionBlockers blockers)
    {
        if (IsWalkIn)
            return Result.Failure("Clients.WalkInReadOnly", "Peşin müşteri sistem kaydıdır; anonimleştirilemez.");
        if (IsAnonymized)
            return Result.Success();
        if (userId == Guid.Empty)
            return Result.Failure("Clients.Validation", "Kullanıcı geçersiz.");
        if (blockers.IsBlocking)
            return Result.Failure(blockers.ToError("Clients.AnonymizeBlocked", "Müşteri", "anonimleştirilemez"));

        FullName = AnonymizedValues.ClientFullName;
        Email = null;
        Phone = null;
        PhoneNormalized = null;
        Address = null;
        Notes = null;
        PersonType = null;
        NationalId = null;
        TaxNumber = null;
        TaxOffice = null;
        LegalName = null;
        BillingProvince = null;
        BillingDistrict = null;
        BillingAddressLine = null;
        PreferredContactChannel = ContactChannel.None;
        RemindersOptedOut = true;
        WhatsAppRemindersAllowed = false;
        if (!IsDeleted)
        {
            DeletedAtUtc = utcNow;
            DeletedByUserId = userId;
        }

        AnonymizedAtUtc = utcNow;
        AnonymizedByUserId = userId;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }


    /// <summary>Silinen müşteriye yeni iş ve düzenleme yazılmaz (ADR-054 K3).</summary>
    public Result EnsureNotDeleted()
        => IsDeleted
            ? Result.Failure("Clients.Deleted", "Müşteri silinmiş; işlem için önce \"Silinenler\" listesinden geri yükleyin.")
            : Result.Success();

    /// <summary>
    /// İstemcinin gördüğü sürüm: kalıcı yazma yalnızca veritabanındaki sürüm bu değere eşitse gerçekleşir.
    /// </summary>
    public void SetExpectedRowVersion(byte[] expectedRowVersion)
    {
        if (expectedRowVersion is null || expectedRowVersion.Length == 0)
            throw new ArgumentException("RowVersion geçersiz.", nameof(expectedRowVersion));

        RowVersion = expectedRowVersion;
    }

    private void ApplyPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            Phone = null;
            PhoneNormalized = null;
            return;
        }

        if (!TurkishMobilePhone.TryNormalize(phone, out var norm) || norm is null)
            throw new ArgumentException("Geçersiz Türkiye cep telefonu.", nameof(phone));

        Phone = norm;
        PhoneNormalized = norm;
    }

    /// <summary>Mükerrer kontrol ve saklama ile aynı kural (trim + küçük harf).</summary>
    public static string? NormalizeEmailForStorage(string? email)
        => string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    /// <summary>
    /// Aynı ad + e-posta/telefon mükerreri için tek karşılaştırma anahtarı (yalnız karşılaştırma; saklanan <see cref="FullName"/> olduğu gibi kalır).
    /// Kural <see cref="TurkishTextKey.Normalize"/> içindedir.
    /// </summary>
    public static string NormalizeFullNameForDuplicateCheck(string fullName)
        => TurkishTextKey.Normalize(fullName);

    /// <summary>Okuma modeli sıralama anahtarı (trim + invariant küçük harf). Mükerrer kuralından bağımsızdır; saklı satırlar değişmesin diye eski biçim korunur.</summary>
    public static string NormalizeFullNameForSort(string fullName)
        => string.IsNullOrWhiteSpace(fullName) ? string.Empty : fullName.Trim().ToLowerInvariant();

    private static string? NormalizeAddress(string? address)
        => string.IsNullOrWhiteSpace(address) ? null : address.Trim();

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Result InvoicingInvalid(string message)
        => Result.Failure("Clients.Validation", message);
}

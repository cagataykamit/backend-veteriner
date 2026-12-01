using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.OwnerPortal;

/// <summary>
/// Portal hesabı ↔ klinik müşteri kaydı bağı (ADR-031 K3, AK-3). Yalnız davet kabulüyle kurulur; kiracı ve daveti gönderen
/// klinik bağlamını taşır (aydınlatma metni bu kliniğindir). Bir müşteri kaydında en fazla bir aktif bağ olur
/// (veritabanında filtreli benzersiz indeks). Klinik erişimi kapatınca ya da hasta sahibi hesabını silince bağ
/// <see cref="OwnerAccountClientLinkStatus.Closed"/> olur ve silinmez; gerekçe <see cref="CloseReason"/>'dadır.
/// </summary>
public sealed class OwnerAccountClientLink : ITenantOwned
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid OwnerAccountId { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid ClientId { get; private set; }
    public OwnerAccountClientLinkStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Daveti gönderen personel kullanıcısı.</summary>
    public Guid CreatedByUserId { get; private set; }

    public DateTime? ClosedAtUtc { get; private set; }

    /// <summary>Kapatan personel; hasta sahibinin hesap silmesiyle kapanan bağda boştur.</summary>
    public Guid? ClosedByUserId { get; private set; }

    public OwnerAccountClientLinkCloseReason? CloseReason { get; private set; }

    /// <summary>Hasta sahibinin kliniğin aydınlatma metnini ilk onayladığı an (bilgilendirme kaydı; açık rıza değildir).</summary>
    public DateTime? DisclosureAcknowledgedAtUtc { get; private set; }

    /// <summary>Ticari ileti onayı zamanı; boş = onay yok.</summary>
    public DateTime? MarketingConsentAtUtc { get; private set; }

    /// <summary>Son ticari ileti reddi (portal tercihi ya da iletideki ret bağlantısı); yeniden onayda silinmez (ADR-046 K4).</summary>
    public DateTime? MarketingOptOutAtUtc { get; private set; }

    private OwnerAccountClientLink() { }

    public static OwnerAccountClientLink Create(
        Guid ownerAccountId,
        Guid tenantId,
        Guid clinicId,
        Guid clientId,
        Guid createdByUserId,
        DateTime utcNow)
    {
        if (ownerAccountId == Guid.Empty)
            throw new ArgumentException("OwnerAccountId geçersiz.", nameof(ownerAccountId));
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));
        if (clinicId == Guid.Empty)
            throw new ArgumentException("ClinicId geçersiz.", nameof(clinicId));
        if (clientId == Guid.Empty)
            throw new ArgumentException("ClientId geçersiz.", nameof(clientId));

        return new OwnerAccountClientLink
        {
            OwnerAccountId = ownerAccountId,
            TenantId = tenantId,
            ClinicId = clinicId,
            ClientId = clientId,
            CreatedByUserId = createdByUserId,
            Status = OwnerAccountClientLinkStatus.Active,
            CreatedAtUtc = ToUtc(utcNow),
        };
    }

    public bool IsActive => Status == OwnerAccountClientLinkStatus.Active;

    public Result Close(Guid closedByUserId, DateTime utcNow)
    {
        if (!IsActive)
            return Result.Failure("OwnerPortal.LinkAlreadyClosed", "Portal erişimi zaten kapalı.");
        if (closedByUserId == Guid.Empty)
            return Result.Failure("OwnerPortal.Validation", "Kapatan kullanıcı geçersiz.");

        Status = OwnerAccountClientLinkStatus.Closed;
        ClosedAtUtc = ToUtc(utcNow);
        ClosedByUserId = closedByUserId;
        CloseReason = OwnerAccountClientLinkCloseReason.ClinicClosed;
        return Result.Success();
    }

    /// <summary>Hasta sahibi hesabını sildi (ADR-041 K4); bağ ve aydınlatma onay zamanı korunur.</summary>
    public Result CloseByOwnerDeletion(DateTime utcNow)
    {
        if (!IsActive)
            return Result.Failure("OwnerPortal.LinkAlreadyClosed", "Portal erişimi zaten kapalı.");

        Status = OwnerAccountClientLinkStatus.Closed;
        ClosedAtUtc = ToUtc(utcNow);
        CloseReason = OwnerAccountClientLinkCloseReason.OwnerAccountDeleted;
        return Result.Success();
    }

    /// <summary>Klinik müşteriyi sildi (ADR-054 K9); bağ ve aydınlatma onay zamanı korunur, geri yükleme bağı açmaz.</summary>
    public Result CloseByClientDeletion(Guid closedByUserId, DateTime utcNow)
    {
        var closed = Close(closedByUserId, utcNow);
        if (closed.IsSuccess)
            CloseReason = OwnerAccountClientLinkCloseReason.ClientDeleted;
        return closed;
    }

    /// <summary>Klinik müşteriyi anonimleştirdi (ADR-055 K2); bağ satırı ve aydınlatma onay zamanı korunur.</summary>
    public void CloseByClientAnonymization(Guid closedByUserId, DateTime utcNow)
    {
        if (Close(closedByUserId, utcNow).IsSuccess)
            CloseReason = OwnerAccountClientLinkCloseReason.ClientAnonymized;
    }

    /// <summary>İlk onay zamanı yazılır; tekrar çağrı değiştirmez.</summary>
    public void AcknowledgeDisclosure(DateTime utcNow)
        => DisclosureAcknowledgedAtUtc ??= ToUtc(utcNow);

    /// <summary>
    /// Ticari elektronik ileti onayı (ETK m.6; PORTAL-007): bağ başına, klinik veri sorumlusu. Onay zamanı yazılır; ret (geri çekme)
    /// onayı boşaltır ve ret zamanını yazar (ADR-046 K4). Gönderim ayrıca kliniğin ticari ileti kapısına bağlıdır
    /// (<c>ClinicMarketingSettings</c>). Değer değişmediyse <c>false</c>.
    /// </summary>
    public bool SetMarketingConsent(bool consented, DateTime utcNow)
    {
        if (consented == MarketingConsentAtUtc.HasValue)
            return false;

        MarketingConsentAtUtc = consented ? ToUtc(utcNow) : null;
        if (!consented)
            MarketingOptOutAtUtc = ToUtc(utcNow);
        return true;
    }

    private static DateTime ToUtc(DateTime value) => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}

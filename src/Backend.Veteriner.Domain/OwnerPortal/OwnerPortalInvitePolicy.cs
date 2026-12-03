using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.OwnerPortal;

/// <summary>Yeni davet bekleyen geçerli davetin yerine geçebilir mi.</summary>
public enum OwnerPortalInviteMode
{
    /// <summary>Personel müşteri kartında "Yeni davet gönder" der: bekleyen davet iptal edilir, yenisi gider.</summary>
    ReplacePending = 0,

    /// <summary>Kayıtla gelen davet, etiketten davet ve toplu davet: bekleyen (süresi dolmamış) davet varsa yeni davet gitmez.</summary>
    SkipIfPending = 1,
}

/// <summary>
/// Bir müşteriye portal daveti gidebilir mi — tek kural (ADR-031 K4, ADR-025). Davet oluşturma (tek, kayıtla, toplu), panel durumu ve
/// davet kabulü aynı kuralı kullanır: KVKK "Ret" olan müşteriye davet gitmez; davet müşteri kaydındaki e-postaya gider, e-posta
/// yoksa davet edilemez. Hatırlatma istememek (<see cref="Client.RemindersOptedOut"/>) daveti engellemez: davet personelin
/// başlattığı işlemsel e-postadır, hatırlatma değildir (ADR-031 K4 eki, 2026-11-01).
/// Portala zaten bağlı müşteriye hiçbir yoldan davet gitmez; bekleyen davetin yerine yalnız personelin açık isteğiyle yenisi gider
/// (kullanıcı kuralı 2026-12-03).
/// </summary>
public static class OwnerPortalInvitePolicy
{
    public const string AlreadyLinkedCode = "OwnerPortal.AlreadyLinked";
    public const string InvitePendingCode = "OwnerPortal.InvitePending";

    public static Result CanInvite(Client client)
    {
        ArgumentNullException.ThrowIfNull(client);

        if (client.IsWalkIn)
            return Result.Failure("OwnerPortal.ClientNotInvitable", "Peşin müşteri sistem kaydıdır; portala davet edilemez.");

        // Silinen müşteri davet edilemez (ADR-054 K9); geri yüklenince yeniden davet edilir.
        var notDeleted = client.EnsureNotDeleted();
        if (!notDeleted.IsSuccess)
            return notDeleted;

        if (string.IsNullOrWhiteSpace(client.Email))
            return Result.Failure("OwnerPortal.ClientEmailMissing", "Müşteri kaydında e-posta yok; davet gönderilemez.");

        if (client.KvkkConsentStatus == KvkkConsentStatus.Declined)
        {
            return Result.Failure(
                "OwnerPortal.ClientOptedOut",
                "Müşteri KVKK rızasını reddetmiş; portal daveti gönderilemez.");
        }

        return Result.Success();
    }

    /// <summary>
    /// Yeni davet gönderilebilir mi: müşteri kuralı (<see cref="CanInvite(Client)"/>), aktif bağ yok ve
    /// <see cref="OwnerPortalInviteMode.SkipIfPending"/> ise süresi dolmamış bekleyen davet yok.
    /// </summary>
    public static Result CanSendNewInvite(Client client, bool hasActiveLink, bool hasUsablePendingInvite, OwnerPortalInviteMode mode)
    {
        var eligible = CanInvite(client);
        if (!eligible.IsSuccess)
            return eligible;

        if (hasActiveLink)
            return Result.Failure(AlreadyLinkedCode, "Müşterinin portal erişimi zaten açık.");

        if (hasUsablePendingInvite && mode == OwnerPortalInviteMode.SkipIfPending)
            return Result.Failure(InvitePendingCode, "Müşterinin bekleyen portal daveti var; yeni davet gönderilmedi.");

        return Result.Success();
    }
}

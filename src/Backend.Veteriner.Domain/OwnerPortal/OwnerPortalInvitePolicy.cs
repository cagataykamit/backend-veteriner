using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.OwnerPortal;

/// <summary>
/// Bir müşteriye portal daveti gidebilir mi — tek kural (ADR-031 K4, ADR-025). Davet oluşturma (tek, kayıtla, toplu), panel durumu ve
/// davet kabulü aynı kuralı kullanır: KVKK "Ret" olan müşteriye davet gitmez; davet müşteri kaydındaki e-postaya gider, e-posta
/// yoksa davet edilemez. Hatırlatma istememek (<see cref="Client.RemindersOptedOut"/>) daveti engellemez: davet personelin
/// başlattığı işlemsel e-postadır, hatırlatma değildir (ADR-031 K4 eki, 2026-11-01).
/// Portala zaten bağlı müşteriye hiçbir yoldan davet gitmez. Personelin gönderdiği davet (kart düğmesi, yeni müşteri kaydı) bekleyen davet
/// olsa da gider, bekleyenin yerine geçer: müşteri e-postayı silmiş olabilir. Toplu davet müşteriyi rahatsız etmesin diye yalnız hiç davet
/// almamış ve hiç bağlanmamış müşteriye gider (kullanıcı kuralı 2026-12-03).
/// </summary>
public static class OwnerPortalInvitePolicy
{
    public const string AlreadyLinkedCode = "OwnerPortal.AlreadyLinked";
    public const string PreviouslyInvitedCode = "OwnerPortal.PreviouslyInvited";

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
    /// Personelin gönderdiği davet (kart düğmesi, yeni müşteri kaydı): müşteri kuralı (<see cref="CanInvite(Client)"/>) ve aktif bağ yok.
    /// Bekleyen davet engel değildir; yeni davet onun yerine geçer.
    /// </summary>
    public static Result CanSendInvite(Client client, bool hasActiveLink)
    {
        var eligible = CanInvite(client);
        if (!eligible.IsSuccess)
            return eligible;

        return hasActiveLink
            ? Result.Failure(AlreadyLinkedCode, "Müşterinin portal erişimi zaten açık.")
            : Result.Success();
    }

    /// <summary>
    /// Toplu davet: müşteri kuralı ve müşteriye bugüne kadar hiç davet gitmemiş, hiç portal bağı kurulmamış. Bekleyen, süresi dolmuş,
    /// iptal edilmiş ya da kabul edilmiş davet veya açık/kapalı bağ varsa atlanır (<see cref="PreviouslyInvitedCode"/>).
    /// </summary>
    public static Result CanSendBulkInvite(Client client, bool hasInviteOrLinkHistory)
    {
        var eligible = CanInvite(client);
        if (!eligible.IsSuccess)
            return eligible;

        return hasInviteOrLinkHistory
            ? Result.Failure(PreviouslyInvitedCode, "Müşteriye daha önce portal daveti gönderilmiş; toplu davet yalnız hiç davet almamış müşteriye gider.")
            : Result.Success();
    }
}

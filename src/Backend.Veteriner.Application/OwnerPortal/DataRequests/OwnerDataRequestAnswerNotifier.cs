using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Notifications;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Domain.Notifications;
using Backend.Veteriner.Domain.OwnerPortal;

namespace Backend.Veteriner.Application.OwnerPortal.DataRequests;

/// <summary>
/// Kapanan (Tamamlandı/Reddedildi) KVKK talebinin yanıtını hasta sahibine gönderir (PORTAL-007): gelen kutusundan kapatma ve
/// anonimleştirmeyle tamamlama (ADR-055 K5) aynı yolu kullanır. Yanıt işlemsel iletidir (tercihle kapanmaz); e-posta portal
/// hesabının adresine gider ve talep güncellemesiyle aynı commit'te outbox'a yazılır.
/// </summary>
internal static class OwnerDataRequestAnswerNotifier
{
    public static async Task DispatchAsync(
        OwnerDataRequest row,
        string clinicName,
        IReadRepository<OwnerAccount> accounts,
        IOwnerNotificationDispatcher dispatcher,
        CancellationToken ct)
    {
        if (row.Status is not (OwnerDataRequestStatus.Completed or OwnerDataRequestStatus.Rejected))
            return;

        var account = await accounts.FirstOrDefaultAsync(new OwnerAccountByIdSpec(row.OwnerAccountId), ct);
        var completed = row.Status == OwnerDataRequestStatus.Completed;
        var message = OwnerPortalEmails.DataRequestAnswered(clinicName, row.Type, completed, row.ResponseNote!);
        await dispatcher.DispatchAsync(
            new OwnerNotificationMessage(
                OwnerNotificationType.DataRequestAnswered,
                row.OwnerAccountId,
                account is { IsActive: true } ? account.Email : null,
                account?.PushEnabled ?? false,
                RecipientOptedIn: true,
                message.Subject,
                message.Body,
                $"{clinicName}: veri talebiniz yanıtlandı",
                "Ayrıntılar için portalı açın."),
            ct);
    }
}

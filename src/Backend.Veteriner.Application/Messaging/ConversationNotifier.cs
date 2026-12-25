using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.Notifications;
using Backend.Veteriner.Application.OwnerPortal;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Notifications;
using Backend.Veteriner.Domain.OwnerPortal;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>
/// Mesaj bildirimleri (MESSAGING_API_CONTRACT.md §5): klinik kullanıcısına panel zili, hasta sahibine e-posta (ve yapılandırıldıysa
/// push). Hiçbirine mesaj metni yazılmaz. Kayıtlar çağıranın kaydıyla aynı birimde yazılır.
/// </summary>
public sealed class ConversationNotifier(
    IUserNotificationRecipientReader recipients,
    IRepository<UserNotification> notifications,
    IReadRepository<Clinic> clinics,
    IOwnerNotificationDispatcher dispatcher,
    IOptions<OwnerPortalOptions> portalOptions,
    IOptions<AppOptions> appOptions,
    TimeProvider timeProvider)
{
    public const string Target = "Conversation";

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>Sıra kliniğe geçti: üstlenen varsa ona, yoksa yanıtlama yetkisi olan ve kliniğe erişenlere.</summary>
    public async Task OwnerWroteAsync(Conversation conversation, string clientName, string? petName, CancellationToken ct)
    {
        await SettleAsync(conversation, ct);
        var userIds = conversation.AssignedUserId is { } assigned
            ? [assigned]
            : await recipients.ListAsync(
                conversation.TenantId, conversation.ClinicId, PermissionCatalog.Messages.Reply, TenantWideClaimNames.All, ct);
        foreach (var userId in userIds)
        {
            await notifications.AddAsync(UserNotification.Create(
                conversation.TenantId, conversation.ClinicId, userId, UserNotificationType.OwnerMessageReceived,
                $"Yeni mesaj: {clientName}", petName ?? "Genel konu", Target, conversation.Id, Now), ct);
        }
    }

    public async Task AssignedAsync(
        Conversation conversation, ConversationAuthor actor, Guid userId, string clientName, string? petName, CancellationToken ct)
    {
        await SettleAsync(conversation, ct);
        if (userId == actor.UserId)
            return;

        await notifications.AddAsync(UserNotification.Create(
            conversation.TenantId, conversation.ClinicId, userId, UserNotificationType.ConversationAssigned,
            $"{actor.Name} size bir konuşma devretti", $"{clientName} · {petName ?? "Genel konu"}", Target, conversation.Id, Now), ct);
    }

    /// <summary>Konuşma yanıtlandı, devredildi ya da kapandı: okunmamış bildirimleri okundu sayılır, zil birikmez.</summary>
    public async Task SettleAsync(Conversation conversation, CancellationToken ct)
    {
        foreach (var row in await notifications.ListAsync(new UnreadNotificationsOfTargetSpec(conversation.TenantId, Target, conversation.Id), ct))
            row.MarkRead(Now);
    }

    /// <summary>Klinik yazdı. Çağıran, hasta sahibinin okunmamış başka mesajı varken çağırmaz (konuşma başına bir ileti).</summary>
    public async Task ClinicWroteAsync(Conversation conversation, OwnerAccount account, string? petName, CancellationToken ct)
    {
        var clinicName = (await clinics.ListAsync(new PortalClinicsByIdsSpec([conversation.ClinicId]), ct)).FirstOrDefault()?.Name ?? string.Empty;
        var url = $"{OwnerPortalEmails.PortalRoot(portalOptions.Value, appOptions.Value)}/messages/{conversation.Id}";
        var message = OwnerPortalEmails.ClinicMessage(clinicName, petName, url);
        await dispatcher.DispatchAsync(
            new OwnerNotificationMessage(
                OwnerNotificationType.ClinicMessage,
                account.Id,
                account.Email,
                account.PushEnabled,
                RecipientOptedIn: true,
                message.Subject,
                message.Body,
                $"{clinicName} size yazdı",
                "Okumak için portalı açın."),
            ct);
    }
}

public sealed class UnreadNotificationsOfTargetSpec : Specification<UserNotification>
{
    public UnreadNotificationsOfTargetSpec(Guid tenantId, string targetType, Guid targetId)
        => Query.Where(n => n.TenantId == tenantId && n.TargetId == targetId && n.TargetType == targetType && n.ReadAtUtc == null);
}

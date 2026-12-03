using Ardalis.Specification;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.Notifications;
using Backend.Veteriner.Application.OwnerPortal.Access;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Notifications;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Pets;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Application.OwnerPortal.ResultShares;

/// <summary>
/// Paylaşılan sonucu hasta sahibine bildirir (PORTAL-012, docs/PORTAL_API_CONTRACT.md §15.3). İşlemsel iletidir; metinde sonuç içeriği
/// yoktur (hayvan adı ve portal bağlantısı). Hayvanın müşterisinin aktif bağı, aktif ve e-postalı hesabı ve bağın kliniğinde açık portal
/// yoksa sessizce gitmez (paylaşım yine kaydedilir). E-posta çağıranın kaydıyla aynı commit'te outbox'a yazılır.
/// </summary>
public sealed class OwnerResultSharedNotifier
{
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<OwnerAccountClientLink> _links;
    private readonly IReadRepository<OwnerAccount> _accounts;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly ClinicPortalGate _clinicPortal;
    private readonly IOwnerNotificationDispatcher _dispatcher;
    private readonly OwnerPortalOptions _portalOptions;
    private readonly AppOptions _appOptions;

    public OwnerResultSharedNotifier(
        IReadRepository<Pet> pets,
        IReadRepository<OwnerAccountClientLink> links,
        IReadRepository<OwnerAccount> accounts,
        IReadRepository<Clinic> clinics,
        ClinicPortalGate clinicPortal,
        IOwnerNotificationDispatcher dispatcher,
        IOptions<OwnerPortalOptions> portalOptions,
        IOptions<AppOptions> appOptions)
    {
        _pets = pets;
        _links = links;
        _accounts = accounts;
        _clinics = clinics;
        _clinicPortal = clinicPortal;
        _dispatcher = dispatcher;
        _portalOptions = portalOptions.Value;
        _appOptions = appOptions.Value;
    }

    /// <returns>Bildirim kuyruğa yazıldı mı.</returns>
    public async Task<bool> NotifyAsync(OwnerResultSubject subject, CancellationToken ct)
    {
        var pet = await _pets.FirstOrDefaultAsync(new OwnerResultPetSpec(subject.TenantId, subject.PetId), ct);
        if (pet is null)
            return false;

        var link = await _links.FirstOrDefaultAsync(new ActiveOwnerAccountClientLinkByClientSpec(subject.TenantId, pet.ClientId), ct);
        if (link is null || !await _clinicPortal.IsEnabledAsync(subject.TenantId, link.ClinicId, ct))
            return false;

        var account = await _accounts.FirstOrDefaultAsync(new OwnerAccountByIdSpec(link.OwnerAccountId), ct);
        if (account is not { IsActive: true } || string.IsNullOrWhiteSpace(account.Email))
            return false;

        var clinicName = (await _clinics.ListAsync(new PortalClinicsByIdsSpec([subject.ClinicId]), ct)).FirstOrDefault()?.Name ?? string.Empty;
        var petUrl = $"{OwnerPortalEmails.PortalRoot(_portalOptions, _appOptions)}/pets/{pet.Id}";
        var message = OwnerPortalEmails.ResultShared(clinicName, pet.Name, petUrl);
        var result = await _dispatcher.DispatchAsync(
            new OwnerNotificationMessage(
                OwnerNotificationType.ResultShared,
                account.Id,
                account.Email,
                account.PushEnabled,
                RecipientOptedIn: true,
                message.Subject,
                message.Body,
                $"{pet.Name} için yeni sonuç",
                "Görmek için portalı açın."),
            ct);
        return result.EmailQueued || result.PushQueued;
    }
}

public sealed class OwnerResultPetSpec : Specification<Pet>
{
    public OwnerResultPetSpec(Guid tenantId, Guid petId)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && p.Id == petId);
        Query.Where(Pet.NotDeleted);
    }
}

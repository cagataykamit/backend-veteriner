using System.Linq.Expressions;
using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CardDocuments;
using Backend.Veteriner.Application.Clients.Deletion;
using Backend.Veteriner.Application.Clients.IntegrationEvents;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Examinations;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Notifications;
using Backend.Veteriner.Application.Messaging;
using Backend.Veteriner.Application.OwnerPortal.DataRequests;
using Backend.Veteriner.Application.OwnerPortal.Specs;
using Backend.Veteriner.Application.Pets.IntegrationEvents;
using Backend.Veteriner.Domain.AppointmentRequests;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.CardDocuments;
using Backend.Veteriner.Domain.ClientContactNotes;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.EDocuments;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Domain.Imaging;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Prescriptions;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Treatments;
using Backend.Veteriner.Domain.Vaccinations;
using Backend.Veteriner.Domain.Waitlist;
using Backend.Veteriner.Domain.WhatsApp;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Clients.Anonymization;

// KVKK silme talebi: müşteri ve hayvanlarının anonimleştirilmesi (ADR-055; docs/CLIENT_ANONYMIZATION_API_CONTRACT.md).

/// <summary>GET /api/v1/clients/{id}/anonymization-preview: onayın birinci adımı; yazma yapmaz.</summary>
public sealed record GetClientAnonymizationPreviewQuery(Guid Id) : IRequest<Result<ClientAnonymizationPreviewDto>>;

/// <param name="ClinicalRecordCount">Saklanacak klinik kayıtlar: muayene, aşı, tedavi, reçete, lab, görüntüleme, yatış.</param>
/// <param name="FinancialRecordCount">Saklanacak mali kayıtlar: ücret ve ödeme (iptal edilenler hariç).</param>
/// <param name="RowVersion">Onayda geri gönderilir; arada değişen kart onaylanmaz.</param>
public sealed record ClientAnonymizationPreviewDto(
    Guid ClientId,
    string FullName,
    bool IsAnonymized,
    DateTime? AnonymizedAtUtc,
    bool CanAnonymize,
    IReadOnlyList<string> BlockReasons,
    int ActiveHospitalizationCount,
    int OpenVisitCount,
    int FutureAppointmentCount,
    int PetCount,
    int ClinicalRecordCount,
    int FinancialRecordCount,
    int EDocumentCount,
    int ActivePortalLinkCount,
    IReadOnlyList<ClientAnonymizationDataRequestDto> OpenDataRequests,
    string RowVersion);

public sealed record ClientAnonymizationDataRequestDto(
    Guid Id,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] OwnerDataRequestType Type,
    DateTime CreatedAtUtc,
    DateTime DueAtUtc);

/// <summary>
/// POST /api/v1/clients/{id}/anonymize: onayın ikinci adımı. <paramref name="ConfirmationName"/> karttaki adla aynı olmalı (Türkçe
/// büyük/küçük harf ve boşluk duyarsız). <paramref name="DataRequestId"/> verilirse talep aynı işlemde tamamlanır ve yanıt hasta
/// sahibine gider (ADR-055 K5). Onay adı ve yanıt notu denetim kaydında maskelenir.
/// </summary>
public sealed record AnonymizeClientCommand(
    Guid Id,
    string? ConfirmationName,
    string? RowVersion,
    Guid? DataRequestId = null,
    string? ResponseNote = null)
    : IRequest<Result>, IAuditableRequest
{
    public string AuditAction => "Client.Anonymize";
    public string? AuditTarget => DataRequestId is { } requestId ? $"ClientId={Id};DataRequestId={requestId}" : $"ClientId={Id}";
}

public sealed class AnonymizeClientCommandValidator : AbstractValidator<AnonymizeClientCommand>
{
    public AnonymizeClientCommandValidator()
    {
        RuleFor(x => x.ConfirmationName).NotEmpty().WithMessage("Onay için müşterinin adını yazın.");
        RuleFor(x => x.RowVersion).NotEmpty().WithMessage("Kayıt sürümü gereklidir; önizlemeyi yeniden açın.");
        RuleFor(x => x.ResponseNote)
            .NotEmpty().When(x => x.DataRequestId.HasValue)
            .WithMessage("Talep tamamlanırken hasta sahibine gidecek yanıt notu zorunludur.");
        RuleFor(x => x.ResponseNote).MaximumLength(OwnerDataRequest.ResponseNoteMaxLength);
    }
}

public sealed class GetClientAnonymizationPreviewQueryHandler
    : IRequestHandler<GetClientAnonymizationPreviewQuery, Result<ClientAnonymizationPreviewDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Client> _clients;
    private readonly IReadRepository<Pet> _pets;
    private readonly RecordDeletionBlockerReader _blockers;
    private readonly ClientAnonymizationCounter _counter;
    private readonly IReadRepository<OwnerDataRequest> _dataRequests;
    private readonly TimeProvider _timeProvider;

    public GetClientAnonymizationPreviewQueryHandler(
        ITenantContext tenantContext,
        IReadRepository<Client> clients,
        IReadRepository<Pet> pets,
        RecordDeletionBlockerReader blockers,
        ClientAnonymizationCounter counter,
        IReadRepository<OwnerDataRequest> dataRequests,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clients = clients;
        _pets = pets;
        _blockers = blockers;
        _counter = counter;
        _dataRequests = dataRequests;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ClientAnonymizationPreviewDto>> Handle(GetClientAnonymizationPreviewQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<ClientAnonymizationPreviewDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");

        var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, request.Id), ct);
        if (client is null)
            return Result<ClientAnonymizationPreviewDto>.Failure("Clients.NotFound", "Müşteri bulunamadı.");

        var allPetIds = await _pets.ListAsync(new AnonymizationIdsSpec<Pet>(p => p.TenantId == tenantId && p.ClientId == client.Id, p => p.Id), ct);
        var activePetIds = await _pets.ListAsync(new ActivePetIdsOfClientSpec(tenantId, client.Id), ct);
        var blockers = client.IsAnonymized
            ? RecordDeletionBlockers.None
            : await _blockers.ForClientAsync(tenantId, client.Id, activePetIds, _timeProvider.GetUtcNow().UtcDateTime, ct);
        var counts = await _counter.CountAsync(tenantId, client.Id, allPetIds, ct);
        var openRequests = await _dataRequests.ListAsync(new OpenDataRequestsOfClientSpec(tenantId, client.Id), ct);

        return Result<ClientAnonymizationPreviewDto>.Success(new ClientAnonymizationPreviewDto(
            client.Id,
            client.FullName,
            client.IsAnonymized,
            client.AnonymizedAtUtc,
            !client.IsAnonymized && !client.IsWalkIn && !blockers.IsBlocking,
            blockers.Reasons,
            blockers.ActiveHospitalizationCount,
            blockers.OpenVisitCount,
            blockers.FutureAppointmentCount,
            allPetIds.Count,
            counts.Clinical,
            counts.Financial,
            counts.EDocuments,
            counts.ActivePortalLinks,
            openRequests,
            ExaminationRowVersion.Encode(client.RowVersion)));
    }
}

public sealed class AnonymizeClientCommandHandler : IRequestHandler<AnonymizeClientCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IClinicReadScopeResolver _clinicScope;
    private readonly IReadRepository<Tenant> _tenants;
    private readonly IRepository<Client> _clients;
    private readonly IRepository<Pet> _pets;
    private readonly IRepository<OwnerAccountClientLink> _links;
    private readonly IRepository<OwnerPortalInvite> _invites;
    private readonly IRepository<AppointmentRequest> _appointmentRequests;
    private readonly IRepository<WaitlistEntry> _waitlist;
    private readonly IRepository<ReminderDispatchLog> _reminderLogs;
    private readonly IRepository<WhatsAppMessage> _whatsAppMessages;
    private readonly IRepository<CardDocument> _cardDocuments;
    private readonly IRepository<ClientContactNote> _contactNotes;
    private readonly StoredFileAccessCloser _fileCloser;
    private readonly ClientConversationCloser _conversations;
    private readonly IRepository<OwnerDataRequest> _dataRequests;
    private readonly IReadRepository<OwnerAccount> _accounts;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Appointment> _appointments;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<Treatment> _treatments;
    private readonly IReadRepository<Charge> _charges;
    private readonly RecordDeletionBlockerReader _blockers;
    private readonly IOwnerNotificationDispatcher _dispatcher;
    private readonly IClientIntegrationEventOutbox _clientEvents;
    private readonly IPetIntegrationEventOutbox _petEvents;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public AnonymizeClientCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        ICurrentUserPermissionChecker permissions,
        IClinicReadScopeResolver clinicScope,
        IReadRepository<Tenant> tenants,
        IRepository<Client> clients,
        IRepository<Pet> pets,
        IRepository<OwnerAccountClientLink> links,
        IRepository<OwnerPortalInvite> invites,
        IRepository<AppointmentRequest> appointmentRequests,
        IRepository<WaitlistEntry> waitlist,
        IRepository<ReminderDispatchLog> reminderLogs,
        IRepository<WhatsAppMessage> whatsAppMessages,
        IRepository<CardDocument> cardDocuments,
        IRepository<ClientContactNote> contactNotes,
        StoredFileAccessCloser fileCloser,
        ClientConversationCloser conversations,
        IRepository<OwnerDataRequest> dataRequests,
        IReadRepository<OwnerAccount> accounts,
        IReadRepository<Clinic> clinics,
        IReadRepository<Appointment> appointments,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<Treatment> treatments,
        IReadRepository<Charge> charges,
        RecordDeletionBlockerReader blockers,
        IOwnerNotificationDispatcher dispatcher,
        IClientIntegrationEventOutbox clientEvents,
        IPetIntegrationEventOutbox petEvents,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _permissions = permissions;
        _clinicScope = clinicScope;
        _tenants = tenants;
        _clients = clients;
        _pets = pets;
        _links = links;
        _invites = invites;
        _appointmentRequests = appointmentRequests;
        _waitlist = waitlist;
        _reminderLogs = reminderLogs;
        _whatsAppMessages = whatsAppMessages;
        _cardDocuments = cardDocuments;
        _contactNotes = contactNotes;
        _fileCloser = fileCloser;
        _conversations = conversations;
        _dataRequests = dataRequests;
        _accounts = accounts;
        _clinics = clinics;
        _appointments = appointments;
        _vaccinations = vaccinations;
        _treatments = treatments;
        _charges = charges;
        _blockers = blockers;
        _dispatcher = dispatcher;
        _clientEvents = clientEvents;
        _petEvents = petEvents;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result> Handle(AnonymizeClientCommand request, CancellationToken ct)
    {
        var writer = await ClientPetDeletionSupport.ResolveWriterAsync(_tenantContext, _clientContext, _tenants, ct);
        if (!writer.IsSuccess)
            return Result.Failure(writer.Error);
        var (tenantId, userId) = writer.Value;

        var client = await _clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, request.Id), ct);
        if (client is null)
            return Result.Failure("Clients.NotFound", "Müşteri bulunamadı.");
        if (client.IsAnonymized)
            return Result.Success();

        if (!string.Equals(
                TurkishTextKey.Normalize(request.ConfirmationName ?? string.Empty),
                TurkishTextKey.Normalize(client.FullName),
                StringComparison.Ordinal))
        {
            return Result.Failure(
                "Clients.AnonymizeConfirmationMismatch",
                "Yazılan ad müşterinin adıyla aynı değil; onay için kartta görünen adı yazın.");
        }

        if (!ExaminationRowVersion.TryDecode(request.RowVersion, out var rowVersion))
            return Result.Failure("Clients.Validation", "Kayıt sürümü geçersiz; önizlemeyi yeniden açın.");
        client.SetExpectedRowVersion(rowVersion);

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var pets = await _pets.ListAsync(PetsForDeletionSpec.ByClient(tenantId, client.Id), ct);
        var petIds = pets.Select(p => p.Id).ToArray();
        var blockers = await _blockers.ForClientAsync(tenantId, client.Id, pets.Where(p => !p.IsDeleted).Select(p => p.Id).ToArray(), utcNow, ct);

        // Talep kontrolü yazmadan önce: talep bu müşteriye ait, açık ve kullanıcının kliniğinde olmalı.
        var dataRequest = await ResolveDataRequestAsync(tenantId, client.Id, request.DataRequestId, ct);
        if (!dataRequest.IsSuccess)
            return Result.Failure(dataRequest.Error);

        var originalEmail = client.Email;
        var originalPhone = client.Phone;
        var anonymized = client.Anonymize(userId, utcNow, blockers);
        if (!anonymized.IsSuccess)
            return anonymized;

        foreach (var pet in pets)
        {
            pet.Anonymize(userId, utcNow);
            await ClientPetDeletionSupport.EnqueuePetAsync(_petEvents, pet, client, utcNow, ct);
        }

        foreach (var link in await _links.ListAsync(new ActiveOwnerAccountClientLinksForCloseByClientSpec(tenantId, client.Id), ct))
            link.CloseByClientAnonymization(userId, utcNow);
        foreach (var invite in await _invites.ListAsync(new AnonymizationWhereSpec<OwnerPortalInvite>(i => i.TenantId == tenantId && i.ClientId == client.Id), ct))
            invite.Anonymize(userId, utcNow);
        foreach (var appointmentRequest in await _appointmentRequests.ListAsync(
                     new AnonymizationWhereSpec<AppointmentRequest>(r => r.TenantId == tenantId && r.ClientId == client.Id), ct))
            appointmentRequest.Anonymize(userId, utcNow);
        foreach (var entry in await _waitlist.ListAsync(new AnonymizationWhereSpec<WaitlistEntry>(w => w.TenantId == tenantId && w.ClientId == client.Id), ct))
            entry.Anonymize(userId, utcNow);
        foreach (var log in await ReminderLogsAsync(tenantId, client.Id, originalEmail, petIds, ct))
            log.Anonymize(utcNow);
        // WhatsApp gönderim geçmişi (ADR-057): müşteriye bağlı ya da numarasına giden iletilerde numara ve parametreler silinir.
        foreach (var message in await _whatsAppMessages.ListAsync(
                     new AnonymizationWhereSpec<WhatsAppMessage>(m => m.TenantId == tenantId
                                                                     && (m.ClientId == client.Id || (originalPhone != null && m.RecipientPhone == originalPhone))), ct))
            message.Anonymize(utcNow);
        // Müşteri kartı belgeleri (P4-2; imzalı form, kimlik taraması) kapanır; hasta belgeleri klinik kayıttır, lab dosyaları gibi kalır.
        foreach (var document in await _cardDocuments.ListAsync(
                     new CardDocumentsOpenBySubjectSpec(tenantId, CardDocumentSubject.Client, client.Id), ct))
        {
            document.Delete(userId, utcNow);
            await _fileCloser.MarkOwnerFilesDeletedAsync(tenantId, StoredFileOwnerType.CardDocument, document.Id, userId, utcNow, ct);
        }
        // Görüşme notları (P4-14): metin kişisel veri içerir; silinmişler dahil metin silinir, not kapanır.
        foreach (var note in await _contactNotes.ListAsync(
                     new AnonymizationWhereSpec<ClientContactNote>(n => n.TenantId == tenantId && n.ClientId == client.Id), ct))
            note.Anonymize(userId, utcNow);
        // Portal yazışmaları (ADR-060): metin silinir, eklere erişim kapanır, açık konuşma kapanır.
        await _conversations.AnonymizeAsync(tenantId, client.Id, userId, utcNow, ct);

        if (dataRequest.Value is { } row)
        {
            var handled = row.Handle(OwnerDataRequestStatus.Completed, request.ResponseNote, userId, utcNow);
            if (!handled.IsSuccess)
                return handled;
            var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, row.ClinicId), ct);
            await OwnerDataRequestAnswerNotifier.DispatchAsync(row, clinic?.Name ?? string.Empty, _accounts, _dispatcher, ct);
        }

        await ClientPetDeletionSupport.EnqueueClientAsync(_clientEvents, client, utcNow, ct);

        try
        {
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(
                "Clients.ConcurrencyConflict",
                "Müşteri kaydı bu sırada değişti; önizlemeyi yeniden açıp tekrar deneyin.");
        }

        return Result.Success();
    }

    private async Task<Result<OwnerDataRequest?>> ResolveDataRequestAsync(Guid tenantId, Guid clientId, Guid? dataRequestId, CancellationToken ct)
    {
        if (dataRequestId is not { } id)
            return Result<OwnerDataRequest?>.Success(null);

        // Talep kapatmak gelen kutusu yetkisidir; anonimleştirme yetkisi tek başına yetmez.
        if (!_permissions.HasPermission(PermissionCatalog.OwnerPortal.Manage))
            return Result<OwnerDataRequest?>.Failure("Auth.Forbidden", "Talebi tamamlamak için portal gelen kutusu yetkisi gerekir.");

        var row = await _dataRequests.FirstOrDefaultAsync(new OwnerDataRequestByIdForUpdateSpec(tenantId, id), ct);
        if (row is null || row.ClientId != clientId || !(await _clinicScope.ResolveAsync(tenantId, row.ClinicId, ct)).IsSuccess)
            return Result<OwnerDataRequest?>.Failure("PortalInbox.DataRequestNotFound", "Talep bulunamadı.");
        if (!row.IsOpen)
            return Result<OwnerDataRequest?>.Failure("PortalInbox.InvalidStatusTransition", "Talep zaten kapanmış.");
        return Result<OwnerDataRequest?>.Success(row);
    }

    /// <summary>Müşterinin adresine giden ya da hayvanlarına/ücretlerine bağlı hatırlatma günlüğü satırları.</summary>
    private async Task<IReadOnlyList<ReminderDispatchLog>> ReminderLogsAsync(
        Guid tenantId, Guid clientId, string? email, IReadOnlyCollection<Guid> petIds, CancellationToken ct)
    {
        var pets = petIds.ToArray();
        var sourceIds = new HashSet<Guid>(pets);
        if (pets.Length > 0)
        {
            sourceIds.UnionWith(await _appointments.ListAsync(new AnonymizationIdsSpec<Appointment>(a => a.TenantId == tenantId && pets.Contains(a.PetId), a => a.Id), ct));
            sourceIds.UnionWith(await _vaccinations.ListAsync(new AnonymizationIdsSpec<Vaccination>(v => v.TenantId == tenantId && pets.Contains(v.PetId), v => v.Id), ct));
            sourceIds.UnionWith(await _treatments.ListAsync(new AnonymizationIdsSpec<Treatment>(t => t.TenantId == tenantId && pets.Contains(t.PetId), t => t.Id), ct));
        }

        sourceIds.UnionWith(await _charges.ListAsync(new AnonymizationIdsSpec<Charge>(c => c.TenantId == tenantId && c.ClientId == clientId, c => c.Id), ct));
        var ids = sourceIds.ToArray();
        return await _reminderLogs.ListAsync(
            new AnonymizationWhereSpec<ReminderDispatchLog>(l => l.TenantId == tenantId
                                                                  && ((email != null && l.RecipientEmail == email) || ids.Contains(l.SourceEntityId))),
            ct);
    }
}

/// <summary>Önizleme sayıları: saklanacak klinik ve mali kayıtlar, e-belgeler ve kapanacak portal bağları (ADR-055 K4).</summary>
public sealed class ClientAnonymizationCounter
{
    private readonly IReadRepository<Examination> _examinations;
    private readonly IReadRepository<Vaccination> _vaccinations;
    private readonly IReadRepository<Treatment> _treatments;
    private readonly IReadRepository<Prescription> _prescriptions;
    private readonly IReadRepository<LabResult> _labResults;
    private readonly IReadRepository<ImagingRecord> _imaging;
    private readonly IReadRepository<Hospitalization> _hospitalizations;
    private readonly IReadRepository<Charge> _charges;
    private readonly IReadRepository<Payment> _payments;
    private readonly IReadRepository<EDocument> _eDocuments;
    private readonly IReadRepository<OwnerAccountClientLink> _links;

    public ClientAnonymizationCounter(
        IReadRepository<Examination> examinations,
        IReadRepository<Vaccination> vaccinations,
        IReadRepository<Treatment> treatments,
        IReadRepository<Prescription> prescriptions,
        IReadRepository<LabResult> labResults,
        IReadRepository<ImagingRecord> imaging,
        IReadRepository<Hospitalization> hospitalizations,
        IReadRepository<Charge> charges,
        IReadRepository<Payment> payments,
        IReadRepository<EDocument> eDocuments,
        IReadRepository<OwnerAccountClientLink> links)
    {
        _examinations = examinations;
        _vaccinations = vaccinations;
        _treatments = treatments;
        _prescriptions = prescriptions;
        _labResults = labResults;
        _imaging = imaging;
        _hospitalizations = hospitalizations;
        _charges = charges;
        _payments = payments;
        _eDocuments = eDocuments;
        _links = links;
    }

    public async Task<(int Clinical, int Financial, int EDocuments, int ActivePortalLinks)> CountAsync(
        Guid tenantId, Guid clientId, IReadOnlyCollection<Guid> petIds, CancellationToken ct)
    {
        var pets = petIds.ToArray();
        var clinical = 0;
        if (pets.Length > 0)
        {
            clinical += await _examinations.CountAsync(new AnonymizationWhereSpec<Examination>(x => x.TenantId == tenantId && pets.Contains(x.PetId)), ct);
            clinical += await _vaccinations.CountAsync(new AnonymizationWhereSpec<Vaccination>(x => x.TenantId == tenantId && pets.Contains(x.PetId)), ct);
            clinical += await _treatments.CountAsync(new AnonymizationWhereSpec<Treatment>(x => x.TenantId == tenantId && pets.Contains(x.PetId)), ct);
            clinical += await _prescriptions.CountAsync(new AnonymizationWhereSpec<Prescription>(x => x.TenantId == tenantId && pets.Contains(x.PetId)), ct);
            clinical += await _labResults.CountAsync(new AnonymizationWhereSpec<LabResult>(x => x.TenantId == tenantId && pets.Contains(x.PetId)), ct);
            clinical += await _imaging.CountAsync(new AnonymizationWhereSpec<ImagingRecord>(x => x.TenantId == tenantId && pets.Contains(x.PetId)), ct);
            clinical += await _hospitalizations.CountAsync(new AnonymizationWhereSpec<Hospitalization>(x => x.TenantId == tenantId && pets.Contains(x.PetId)), ct);
        }

        var financial = await _charges.CountAsync(new AnonymizationWhereSpec<Charge>(x => x.TenantId == tenantId && x.ClientId == clientId), ct)
                        + await _payments.CountAsync(new AnonymizationWhereSpec<Payment>(x => x.TenantId == tenantId && x.ClientId == clientId), ct);
        var eDocuments = await _eDocuments.CountAsync(new AnonymizationWhereSpec<EDocument>(x => x.TenantId == tenantId && x.ClientId == clientId), ct);
        var links = await _links.CountAsync(new ActiveOwnerAccountClientLinksForCloseByClientSpec(tenantId, clientId), ct);
        return (clinical, financial, eDocuments, links);
    }
}

/// <summary>Müşterinin açık KVKK talepleri (her tür), en eski önce.</summary>
public sealed class OpenDataRequestsOfClientSpec : Specification<OwnerDataRequest, ClientAnonymizationDataRequestDto>
{
    public OpenDataRequestsOfClientSpec(Guid tenantId, Guid clientId)
    {
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId
                         && r.ClientId == clientId
                         && (r.Status == OwnerDataRequestStatus.Open || r.Status == OwnerDataRequestStatus.InProgress));
        Query.OrderBy(r => r.CreatedAtUtc);
        Query.Select(r => new ClientAnonymizationDataRequestDto(r.Id, r.Type, r.CreatedAtUtc, r.DueAtUtc));
    }
}

/// <summary>Anonimleştirmenin dokunduğu satırlar; koşul çağıranda (kiracı dahil).</summary>
public sealed class AnonymizationWhereSpec<T> : Specification<T> where T : class
{
    public AnonymizationWhereSpec(Expression<Func<T, bool>> predicate) => Query.Where(predicate);
}

public sealed class AnonymizationIdsSpec<T> : Specification<T, Guid> where T : class
{
    public AnonymizationIdsSpec(Expression<Func<T, bool>> predicate, Expression<Func<T, Guid>> id)
    {
        Query.AsNoTracking();
        Query.Where(predicate);
        Query.Select(id);
    }
}

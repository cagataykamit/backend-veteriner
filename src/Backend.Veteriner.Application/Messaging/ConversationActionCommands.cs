using Backend.Veteriner.Application.Appointments.Specs;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.CardDocuments;
using Backend.Veteriner.Application.ClientContactNotes;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Files;
using Backend.Veteriner.Application.Notifications;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.CardDocuments;
using Backend.Veteriner.Domain.ClientContactNotes;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Files;
using Backend.Veteriner.Domain.Messaging;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Messaging;

/// <summary>Üstlenme ve devir ("Hekime sor", "Devret").</summary>
public sealed record AssignConversationCommand(Guid ConversationId, Guid UserId)
    : IRequest<Result<ConversationDetailDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "Messaging.Conversation.Assign";
    public string? AuditTarget => $"ConversationId={ConversationId};UserId={UserId}";
}

/// <param name="LastSequence">Kapatanın gördüğü son kayıt; sonrasında hasta sahibi yazdıysa kapatma reddedilir.</param>
public sealed record CloseConversationCommand(Guid ConversationId, int LastSequence)
    : IRequest<Result<ConversationDetailDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "Messaging.Conversation.Close";
    public string? AuditTarget => $"ConversationId={ConversationId}";
}

public sealed record ReopenConversationCommand(Guid ConversationId)
    : IRequest<Result<ConversationDetailDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "Messaging.Conversation.Reopen";
    public string? AuditTarget => $"ConversationId={ConversationId}";
}

public sealed record LinkConversationPetCommand(Guid ConversationId, Guid PetId)
    : IRequest<Result<ConversationDetailDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "Messaging.Conversation.LinkPet";
    public string? AuditTarget => $"ConversationId={ConversationId};PetId={PetId}";
}

/// <summary>Konuşmadan oluşturulan randevuyu kart olarak yazar; randevunun kendisi randevu ucuyla oluşturulmuştur.</summary>
public sealed record RecordConversationAppointmentCommand(Guid ConversationId, Guid AppointmentId)
    : IRequest<Result<ConversationDetailDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "Messaging.Conversation.Appointment";
    public string? AuditTarget => $"ConversationId={ConversationId};AppointmentId={AppointmentId}";
}

/// <summary>Görüşme defterine "Tekrar ara" notu ekler ve konuşmaya yazar.</summary>
public sealed record CreateConversationFollowUpCommand(Guid ConversationId, DateOnly FollowUpOn)
    : IRequest<Result<ConversationDetailDto>>, IAuditableRequest, ITransactionalRequest
{
    public string AuditAction => "Messaging.Conversation.FollowUp";
    public string? AuditTarget => $"ConversationId={ConversationId}";
}

/// <summary>Eki hastanın (yoksa müşterinin) kart belgelerine kopyalar.</summary>
public sealed record SaveConversationFileToCardCommand(Guid ConversationId, Guid FileId)
    : IRequest<Result<CardDocumentDto>>, IAuditableRequest
{
    public string AuditAction => "Messaging.Conversation.SaveFileToCard";
    public string? AuditTarget => $"ConversationId={ConversationId};FileId={FileId}";
}

public sealed class CloseConversationCommandValidator : AbstractValidator<CloseConversationCommand>
{
    public CloseConversationCommandValidator() => RuleFor(x => x.LastSequence).GreaterThan(0);
}

/// <summary>
/// Konuşma işlemlerinin ortak adımları: kapsam, mesajlaşma açık mı, kilitli okuma, işlemi yapanın adı ve görevi, kayıt ve güncel yanıt.
/// </summary>
public sealed class ConversationActionRunner(
    MessagingStaffAccess access,
    MessagingAvailability availability,
    ConversationThreads threads,
    IMessagingStaffReader staff,
    IMediator mediator,
    TimeProvider timeProvider)
{
    public sealed record Context(MessagingStaffScope Scope, Conversation Conversation, ConversationAuthor Actor, DateTime UtcNow);

    /// <param name="apply">İşlem; yazılacak kayıtları döner (boş liste: etkisiz tekrar).</param>
    public async Task<Result<ConversationDetailDto>> RunAsync(
        Guid conversationId, Func<Context, Task<Result<IReadOnlyList<ConversationEntry>>>> apply, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<ConversationDetailDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        var conversation = await threads.LoadLockedAsync(scope.TenantId, scope.ClinicId, conversationId, null, ct);
        if (conversation is null)
            return Result<ConversationDetailDto>.Failure(MessagingErrors.NotFound);
        if (!await availability.IsOpenAsync(scope.TenantId, scope.ClinicId, ct))
            return Result<ConversationDetailDto>.Failure(MessagingErrors.Disabled);

        var actor = (await staff.ListAsync([scope.UserId], ct)).Single().ToAuthor();
        var added = await apply(new Context(scope, conversation, actor, timeProvider.GetUtcNow().UtcDateTime));
        if (!added.IsSuccess)
            return Result<ConversationDetailDto>.Failure(added.Error);

        var saved = await threads.SaveAsync(added.Value!, ct);
        return saved.IsSuccess
            ? await mediator.Send(new GetConversationQuery(conversation.Id), ct)
            : Result<ConversationDetailDto>.Failure(saved.Error);
    }

    public static Result<IReadOnlyList<ConversationEntry>> Entries(ConversationEntry? entry)
        => Result<IReadOnlyList<ConversationEntry>>.Success(entry is null ? [] : [entry]);

    public static Result<IReadOnlyList<ConversationEntry>> Fail(Error error) => Result<IReadOnlyList<ConversationEntry>>.Failure(error);
}

public sealed class AssignConversationCommandHandler(
    ConversationActionRunner runner,
    MessagingAssigneeReader assignees,
    ConversationNotifier notifier,
    IReadRepository<Client> clients,
    IReadRepository<Pet> pets)
    : IRequestHandler<AssignConversationCommand, Result<ConversationDetailDto>>
{
    public async ValueTask<Result<ConversationDetailDto>> Handle(AssignConversationCommand request, CancellationToken ct)
        => await runner.RunAsync(request.ConversationId, async context =>
        {
            var (scope, conversation, actor, utcNow) = context;
            var target = (await assignees.ListAsync(scope.TenantId, scope.ClinicId, ct)).FirstOrDefault(a => a.UserId == request.UserId);
            if (target is null)
            {
                return ConversationActionRunner.Fail(new Error(
                    Conversation.ValidationCode, "Seçilen kullanıcı bu klinikte mesaj yanıtlayamıyor."));
            }

            var assigned = conversation.AssignTo(actor, target.UserId, target.Name, utcNow);
            if (!assigned.IsSuccess)
                return ConversationActionRunner.Fail(assigned.Error);
            if (assigned.Value is null)
                return ConversationActionRunner.Entries(null);

            var client = await clients.FirstOrDefaultAsync(new ClientByIdSpec(scope.TenantId, conversation.ClientId), ct);
            var pet = conversation.PetId is { } petId ? await pets.FirstOrDefaultAsync(new PetByIdSpec(scope.TenantId, petId), ct) : null;
            await notifier.AssignedAsync(conversation, actor, target.UserId, client?.FullName ?? string.Empty, pet?.Name, ct);
            return ConversationActionRunner.Entries(assigned.Value);
        }, ct);
}

public sealed class CloseConversationCommandHandler(ConversationActionRunner runner, ConversationNotifier notifier)
    : IRequestHandler<CloseConversationCommand, Result<ConversationDetailDto>>
{
    public async ValueTask<Result<ConversationDetailDto>> Handle(CloseConversationCommand request, CancellationToken ct)
        => await runner.RunAsync(request.ConversationId, async context =>
        {
            var closed = context.Conversation.Close(context.Actor, request.LastSequence, context.UtcNow);
            if (!closed.IsSuccess)
                return ConversationActionRunner.Fail(closed.Error);

            await notifier.SettleAsync(context.Conversation, ct);
            return ConversationActionRunner.Entries(closed.Value);
        }, ct);
}

public sealed class ReopenConversationCommandHandler(ConversationActionRunner runner, ConversationThreads threads)
    : IRequestHandler<ReopenConversationCommand, Result<ConversationDetailDto>>
{
    public async ValueTask<Result<ConversationDetailDto>> Handle(ReopenConversationCommand request, CancellationToken ct)
        => await runner.RunAsync(request.ConversationId, async context =>
            !context.Conversation.IsOpen && await threads.HasOtherOpenAsync(context.Conversation, context.Conversation.PetId, ct)
                ? ConversationActionRunner.Fail(MessagingErrors.AnotherConversationOpen)
                : ConversationActionRunner.Entries(context.Conversation.UndoClose(context.Actor, context.UtcNow)), ct);
}

public sealed class LinkConversationPetCommandHandler(ConversationActionRunner runner, ConversationThreads threads, IReadRepository<Pet> pets)
    : IRequestHandler<LinkConversationPetCommand, Result<ConversationDetailDto>>
{
    public async ValueTask<Result<ConversationDetailDto>> Handle(LinkConversationPetCommand request, CancellationToken ct)
        => await runner.RunAsync(request.ConversationId, async context =>
        {
            var pet = await pets.FirstOrDefaultAsync(new PetByIdSpec(context.Scope.TenantId, request.PetId), ct);
            if (pet is null || pet.ClientId != context.Conversation.ClientId || pet.IsDeleted)
                return ConversationActionRunner.Fail(new Error(Conversation.ValidationCode, "Seçilen hasta bu müşteriye ait değil."));
            if (context.Conversation.IsOpen && await threads.HasOtherOpenAsync(context.Conversation, pet.Id, ct))
                return ConversationActionRunner.Fail(MessagingErrors.AnotherConversationOpen);

            var linked = context.Conversation.LinkPet(context.Actor, pet.Id, pet.Name, context.UtcNow);
            return linked.IsSuccess ? ConversationActionRunner.Entries(linked.Value) : ConversationActionRunner.Fail(linked.Error);
        }, ct);
}

public sealed class RecordConversationAppointmentCommandHandler(
    ConversationActionRunner runner, ConversationThreads threads, IReadRepository<Appointment> appointments, IReadRepository<Pet> pets)
    : IRequestHandler<RecordConversationAppointmentCommand, Result<ConversationDetailDto>>
{
    public async ValueTask<Result<ConversationDetailDto>> Handle(RecordConversationAppointmentCommand request, CancellationToken ct)
        => await runner.RunAsync(request.ConversationId, async context =>
        {
            var (scope, conversation, actor, utcNow) = context;
            var appointment = await appointments.FirstOrDefaultAsync(new AppointmentByIdSpec(scope.TenantId, request.AppointmentId), ct);
            var pet = appointment is null ? null : await pets.FirstOrDefaultAsync(new PetByIdSpec(scope.TenantId, appointment.PetId), ct);
            if (appointment is null || appointment.ClinicId != scope.ClinicId || pet?.ClientId != conversation.ClientId)
                return ConversationActionRunner.Fail(new Error(Conversation.ValidationCode, "Randevu bu müşteriye ait değil."));

            var recorded = await threads.HasRelatedAsync(
                scope.TenantId, conversation.Id, ConversationEntryKind.AppointmentCreated, appointment.Id, ct);
            return ConversationActionRunner.Entries(
                recorded ? null : conversation.RecordAppointment(actor, appointment.Id, appointment.ScheduledAtUtc, utcNow));
        }, ct);
}

public sealed class CreateConversationFollowUpCommandHandler(ConversationActionRunner runner, IRepository<ClientContactNote> notes)
    : IRequestHandler<CreateConversationFollowUpCommand, Result<ConversationDetailDto>>
{
    /// <summary>Not metni sabittir: mesaj metni görüşme defterine kopyalanmaz.</summary>
    private const string NoteText = "Portal yazışmasından: tekrar aranacak.";

    public async ValueTask<Result<ConversationDetailDto>> Handle(CreateConversationFollowUpCommand request, CancellationToken ct)
        => await runner.RunAsync(request.ConversationId, async context =>
        {
            var (scope, conversation, actor, utcNow) = context;
            var note = ClientContactNote.Create(
                scope.TenantId, scope.ClinicId, conversation.ClientId, conversation.PetId, utcNow, OperationDayBounds.ToLocalDate(utcNow),
                ClientContactChannel.Other, NoteText, request.FollowUpOn, actor.UserId, utcNow);
            if (!note.IsSuccess)
                return ConversationActionRunner.Fail(new Error(Conversation.ValidationCode, note.Error.Message));

            await notes.AddAsync(note.Value!, ct);
            return ConversationActionRunner.Entries(conversation.RecordFollowUp(
                actor, note.Value!.Id, OperationDayBounds.NoonUtcForLocalDate(request.FollowUpOn), utcNow));
        }, ct);
}

public sealed class SaveConversationFileToCardCommandHandler(
    MessagingStaffAccess access,
    ICurrentUserPermissionChecker permissions,
    IConversationReader conversations,
    ConversationFileFinder finder,
    StoredFileContentReader reader,
    IMediator mediator)
    : IRequestHandler<SaveConversationFileToCardCommand, Result<CardDocumentDto>>
{
    public async ValueTask<Result<CardDocumentDto>> Handle(SaveConversationFileToCardCommand request, CancellationToken ct)
    {
        var scopeResult = await access.ResolveAsync(ct);
        if (!scopeResult.IsSuccess)
            return Result<CardDocumentDto>.Failure(scopeResult.Error);
        var scope = scopeResult.Value!;

        var conversation = await conversations.FindAsync(scope.TenantId, scope.ClinicId, request.ConversationId, ct);
        var file = conversation is null ? null : await finder.FindAsync(scope.TenantId, conversation.Id, request.FileId, ct);
        if (conversation is null || file is null)
            return Result<CardDocumentDto>.Failure(MessagingErrors.NotFound);

        var (subject, subjectId, permission) = conversation.PetId is { } petId
            ? (CardDocumentSubject.Pet, petId, PermissionCatalog.Pets.Update)
            : (CardDocumentSubject.Client, conversation.ClientId, PermissionCatalog.Clients.Update);
        if (!permissions.HasPermission(permission))
            return Result<CardDocumentDto>.Failure("Auth.PermissionDenied", "Karta belge ekleme yetkiniz yok.");

        var content = await reader.OpenAsync(file, ct);
        if (!content.IsSuccess)
            return Result<CardDocumentDto>.Failure(content.Error);

        // Yükleme hattı konumlanabilir akış ister; dosya sınırı (15 MB) bellekte tutmaya elverir.
        using var buffer = new MemoryStream();
        await using (var source = content.Value!.Content)
            await source.CopyToAsync(buffer, ct);
        buffer.Seek(0, SeekOrigin.Begin);

        return await mediator.Send(
            new CreateCardDocumentCommand(
                subject, subjectId, file.Type.IsImage ? CardDocumentCategory.Photo : CardDocumentCategory.Other,
                "Portal yazışmasından", file.OriginalFileName, buffer.Length, buffer), ct);
    }
}

/// <summary>Klinikte mesaj yanıtlayabilenler: yanıtlama izni ve klinik erişimi olan kullanıcılar.</summary>
public sealed class MessagingAssigneeReader(IUserNotificationRecipientReader recipients, IMessagingStaffReader staff)
{
    public async Task<IReadOnlyList<MessagingStaffMember>> ListAsync(Guid tenantId, Guid clinicId, CancellationToken ct)
    {
        var userIds = await recipients.ListAsync(tenantId, clinicId, PermissionCatalog.Messages.Reply, TenantWideClaimNames.All, ct);
        return await staff.ListAsync(userIds, ct);
    }
}

using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Specifications;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Users.Common;
using Backend.Veteriner.Domain.ClientContactNotes;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Users;
using Mediator;

namespace Backend.Veteriner.Application.ClientContactNotes;

// Müşteri görüşme notları (P4-14; CLIENT_CONTACT_NOTES_API_CONTRACT.md). Liste Clients.Read, yazma ClientContactNotes.Create
// (uç politikası); başkasının notu ClientContactNotes.Manage ister (burada). Kapsam: kiracı + aktif klinik bağlamı + klinik ataması.

/// <summary>Görüşme notu; <see cref="CanEdit"/> isteği yapan kullanıcı için hesaplanır.</summary>
public sealed record ClientContactNoteDto(
    Guid Id,
    Guid ClientId,
    Guid ClinicId,
    DateTime ContactedAtUtc,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ClientContactChannel Channel,
    string Text,
    Guid? PetId,
    string? PetName,
    DateOnly? FollowUpOn,
    DateTime? FollowUpDoneAtUtc,
    string? FollowUpDoneByName,
    Guid CreatedByUserId,
    string? CreatedByName,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    string? UpdatedByName,
    bool CanEdit);

/// <summary>Ekleme ve düzenleme gövdesi.</summary>
public sealed record ClientContactNoteInput(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ClientContactChannel Channel,
    string? Text,
    DateTime? ContactedAtUtc,
    Guid? PetId,
    DateOnly? FollowUpOn);

public sealed record CreateClientContactNoteCommand(Guid ClientId, ClientContactNoteInput Input)
    : IRequest<Result<ClientContactNoteDto>>, IAuditableRequest
{
    public string AuditAction => "ClientContactNote.Create";

    public string? AuditTarget => $"ClientId={ClientId}";
}

public sealed record UpdateClientContactNoteCommand(Guid ClientId, Guid NoteId, ClientContactNoteInput Input)
    : IRequest<Result<ClientContactNoteDto>>, IAuditableRequest
{
    public string AuditAction => "ClientContactNote.Update";

    public string? AuditTarget => $"ClientId={ClientId};ClientContactNoteId={NoteId}";
}

public sealed record DeleteClientContactNoteCommand(Guid ClientId, Guid NoteId) : IRequest<Result>, IAuditableRequest
{
    public string AuditAction => "ClientContactNote.Delete";

    public string? AuditTarget => $"ClientId={ClientId};ClientContactNoteId={NoteId}";
}

/// <summary>"Arandı" gövdesi: isteğe bağlı sonuç notu yeni görüşme kaydı olur; yeni "tekrar ara" günü yalnız sonuç notuyla verilir.</summary>
public sealed record ClientContactFollowUpDoneInput(
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ClientContactChannel? Channel,
    string? ResultText,
    DateOnly? NextFollowUpOn);

/// <param name="ResultNote">Sonuç notu yazıldıysa eklenen yeni görüşme kaydı.</param>
public sealed record ClientContactFollowUpDoneDto(ClientContactNoteDto Note, ClientContactNoteDto? ResultNote);

public sealed record CompleteClientContactFollowUpCommand(Guid ClientId, Guid NoteId, ClientContactFollowUpDoneInput? Input)
    : IRequest<Result<ClientContactFollowUpDoneDto>>, IAuditableRequest
{
    public string AuditAction => "ClientContactNote.FollowUpDone";

    public string? AuditTarget => $"ClientId={ClientId};ClientContactNoteId={NoteId}";
}

public sealed record GetClientContactNotesQuery(Guid ClientId) : IRequest<Result<IReadOnlyList<ClientContactNoteDto>>>;

/// <summary>Görüşme notu kuralları (tek yer): müşteri durumu, hasta bağı, kapsam, kim düzenler.</summary>
public static class ClientContactNoteRules
{
    public const string NotFoundCode = "ClientContactNotes.NotFound";

    public static Error NotFound() => new(NotFoundCode, "Görüşme notu bulunamadı.");

    public static Error ClientNotFound() => new("Clients.NotFound", "Müşteri bulunamadı.");

    /// <summary>Yazan kullanıcı ya da yönetme izni olan düzenler ve siler.</summary>
    public static bool CanEdit(ClientContactNote note, Guid userId, ICurrentUserPermissionChecker permissions)
        => note.CreatedByUserId == userId || permissions.HasPermission(PermissionCatalog.ClientContactNotes.Manage);

    /// <summary>Yazma (ekleme, düzenleme, silme): müşteri var, silinmemiş, peşin müşteri değil (ADR-054 K3).</summary>
    public static async Task<Result> EnsureClientWritableAsync(
        IReadRepository<Client> clients, Guid tenantId, Guid clientId, CancellationToken ct)
    {
        var client = await clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, clientId), ct);
        if (client is null)
            return Result.Failure(ClientNotFound());
        if (client.IsWalkIn)
            return Result.Failure("Clients.WalkInReadOnly", "Peşin müşteri sistem kaydıdır; görüşme notu yazılamaz.");
        return client.EnsureNotDeleted();
    }

    /// <summary>İlgili hasta müşterinin kiracıdaki hastası olmalı (silinmiş hasta da olur; geçmiş görüşme yazılabilir).</summary>
    public static async Task<Result> EnsurePetOfClientAsync(
        IReadRepository<Pet> pets, Guid tenantId, Guid clientId, Guid? petId, CancellationToken ct)
    {
        if (petId is not { } id)
            return Result.Success();

        return await pets.AnyAsync(new ClientContactNotePetsSpec(tenantId, clientId, [id]), ct)
            ? Result.Success()
            : Result.Failure(ClientContactNote.ValidationCode, "Seçilen hasta bu müşteriye ait değil.");
    }

    /// <summary>
    /// Okunabilir not: kiracı, müşteri, silinmemiş, aktif klinik bağlamı ve klinik ataması. Kapsam dışı not yokmuş gibi davranır (IDOR).
    /// </summary>
    public static async Task<ClientContactNote?> FindReadableAsync(
        IReadRepositoryBase<ClientContactNote> notes,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        Guid tenantId,
        Guid clientId,
        Guid noteId,
        CancellationToken ct)
    {
        var note = await notes.FirstOrDefaultAsync(new ClientContactNoteByIdSpec(tenantId, noteId), ct);
        if (note is null
            || note.IsDeleted
            || note.ClientId != clientId
            || (clinicContext.ClinicId is { } contextClinicId && note.ClinicId != contextClinicId))
        {
            return null;
        }

        var scope = await scopeResolver.ResolveAsync(tenantId, note.ClinicId, ct);
        return scope.IsSuccess ? note : null;
    }

    /// <summary>İstemci zamanı: bölge bilgisi yoksa UTC sayılır (sözleşme UTC ister), yerel zaman UTC'ye çevrilir.</summary>
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    public static Result<T> MissingTenant<T>()
        => Result<T>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

    public static Result<T> MissingUser<T>() => Result<T>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");
}

public sealed class CreateClientContactNoteCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Client> clients,
    IReadRepository<Pet> pets,
    IRepository<ClientContactNote> notes,
    IReadRepository<User> users,
    ICurrentUserPermissionChecker permissions,
    TimeProvider timeProvider)
    : IRequestHandler<CreateClientContactNoteCommand, Result<ClientContactNoteDto>>
{
    public async ValueTask<Result<ClientContactNoteDto>> Handle(CreateClientContactNoteCommand request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return ClientContactNoteRules.MissingTenant<ClientContactNoteDto>();
        if (clientContext.UserId is not { } userId)
            return ClientContactNoteRules.MissingUser<ClientContactNoteDto>();
        if (clinicContext.ClinicId is not { } clinicId)
        {
            return Result<ClientContactNoteDto>.Failure(
                "ClientContactNotes.ClinicScopeRequired",
                "Görüşme notu yazmak için aktif klinik seçili olmalıdır.");
        }

        var scope = await scopeResolver.ResolveAsync(tenantId, clinicId, ct);
        if (!scope.IsSuccess)
            return Result<ClientContactNoteDto>.Failure(scope.Error);

        var writable = await ClientContactNoteRules.EnsureClientWritableAsync(clients, tenantId, request.ClientId, ct);
        if (!writable.IsSuccess)
            return Result<ClientContactNoteDto>.Failure(writable.Error);

        var input = request.Input;
        var petCheck = await ClientContactNoteRules.EnsurePetOfClientAsync(pets, tenantId, request.ClientId, input.PetId, ct);
        if (!petCheck.IsSuccess)
            return Result<ClientContactNoteDto>.Failure(petCheck.Error);

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var contactedAtUtc = input.ContactedAtUtc is { } given ? ClientContactNoteRules.AsUtc(given) : nowUtc;
        var created = ClientContactNote.Create(
            tenantId, clinicId, request.ClientId, input.PetId, contactedAtUtc, OperationDayBounds.ToLocalDate(contactedAtUtc),
            input.Channel, input.Text, input.FollowUpOn, userId, nowUtc);
        if (!created.IsSuccess)
            return Result<ClientContactNoteDto>.Failure(created.Error);

        var note = created.Value!;
        await notes.AddAsync(note, ct);
        await notes.SaveChangesAsync(ct);

        return Result<ClientContactNoteDto>.Success(
            (await ClientContactNoteMapping.ToDtosAsync([note], users, pets, tenantId, userId, permissions, true, ct))[0]);
    }
}

/// <summary>Tüm alanları yeniden yazar; görüşme zamanı verilmezse mevcut zaman korunur.</summary>
public sealed class UpdateClientContactNoteCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Client> clients,
    IReadRepository<Pet> pets,
    IRepository<ClientContactNote> notes,
    IReadRepository<User> users,
    ICurrentUserPermissionChecker permissions,
    TimeProvider timeProvider)
    : IRequestHandler<UpdateClientContactNoteCommand, Result<ClientContactNoteDto>>
{
    public async ValueTask<Result<ClientContactNoteDto>> Handle(UpdateClientContactNoteCommand request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return ClientContactNoteRules.MissingTenant<ClientContactNoteDto>();
        if (clientContext.UserId is not { } userId)
            return ClientContactNoteRules.MissingUser<ClientContactNoteDto>();

        var writable = await ClientContactNoteRules.EnsureClientWritableAsync(clients, tenantId, request.ClientId, ct);
        if (!writable.IsSuccess)
            return Result<ClientContactNoteDto>.Failure(writable.Error);

        var note = await ClientContactNoteRules.FindReadableAsync(
            notes, clinicContext, scopeResolver, tenantId, request.ClientId, request.NoteId, ct);
        if (note is null)
            return Result<ClientContactNoteDto>.Failure(ClientContactNoteRules.NotFound());
        if (!ClientContactNoteRules.CanEdit(note, userId, permissions))
            return Result<ClientContactNoteDto>.Failure(EditForbidden());

        var input = request.Input;
        var petCheck = await ClientContactNoteRules.EnsurePetOfClientAsync(pets, tenantId, request.ClientId, input.PetId, ct);
        if (!petCheck.IsSuccess)
            return Result<ClientContactNoteDto>.Failure(petCheck.Error);

        var contactedAtUtc = input.ContactedAtUtc is { } given ? ClientContactNoteRules.AsUtc(given) : note.ContactedAtUtc;
        var updated = note.Update(
            input.PetId, contactedAtUtc, OperationDayBounds.ToLocalDate(contactedAtUtc), input.Channel, input.Text, input.FollowUpOn,
            userId, timeProvider.GetUtcNow().UtcDateTime);
        if (!updated.IsSuccess)
            return Result<ClientContactNoteDto>.Failure(updated.Error);

        await notes.UpdateAsync(note, ct);
        await notes.SaveChangesAsync(ct);

        return Result<ClientContactNoteDto>.Success(
            (await ClientContactNoteMapping.ToDtosAsync([note], users, pets, tenantId, userId, permissions, true, ct))[0]);
    }

    internal static Error EditForbidden()
        => new("ClientContactNotes.EditForbidden", "Başkasının yazdığı görüşme notunu değiştirme yetkiniz yok.");
}

public sealed class DeleteClientContactNoteCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Client> clients,
    IRepository<ClientContactNote> notes,
    ICurrentUserPermissionChecker permissions,
    TimeProvider timeProvider)
    : IRequestHandler<DeleteClientContactNoteCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteClientContactNoteCommand request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return Result.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        if (clientContext.UserId is not { } userId)
            return Result.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var writable = await ClientContactNoteRules.EnsureClientWritableAsync(clients, tenantId, request.ClientId, ct);
        if (!writable.IsSuccess)
            return writable;

        var note = await ClientContactNoteRules.FindReadableAsync(
            notes, clinicContext, scopeResolver, tenantId, request.ClientId, request.NoteId, ct);
        if (note is null)
            return Result.Failure(ClientContactNoteRules.NotFound());
        if (!ClientContactNoteRules.CanEdit(note, userId, permissions))
            return Result.Failure(UpdateClientContactNoteCommandHandler.EditForbidden());

        note.Delete(userId, timeProvider.GetUtcNow().UtcDateTime);
        await notes.UpdateAsync(note, ct);
        await notes.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>
/// "Arandı": hatırlatmayı kapatır. Yazma izni olan herkes kapatır (geri aramayı çoğu zaman notu yazan değil, resepsiyon yapar); metni
/// düzenleme kuralı (<see cref="ClientContactNoteRules.CanEdit"/>) burada aranmaz. Sonuç notu aynı klinikte, aynı hastayla, şimdiki
/// zamanla yeni kayıt olur; kapatma ve ekleme tek kayıtta yazılır.
/// </summary>
public sealed class CompleteClientContactFollowUpCommandHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Client> clients,
    IReadRepository<Pet> pets,
    IRepository<ClientContactNote> notes,
    IReadRepository<User> users,
    ICurrentUserPermissionChecker permissions,
    TimeProvider timeProvider)
    : IRequestHandler<CompleteClientContactFollowUpCommand, Result<ClientContactFollowUpDoneDto>>
{
    public async ValueTask<Result<ClientContactFollowUpDoneDto>> Handle(CompleteClientContactFollowUpCommand request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return ClientContactNoteRules.MissingTenant<ClientContactFollowUpDoneDto>();
        if (clientContext.UserId is not { } userId)
            return ClientContactNoteRules.MissingUser<ClientContactFollowUpDoneDto>();

        var writable = await ClientContactNoteRules.EnsureClientWritableAsync(clients, tenantId, request.ClientId, ct);
        if (!writable.IsSuccess)
            return Result<ClientContactFollowUpDoneDto>.Failure(writable.Error);

        var note = await ClientContactNoteRules.FindReadableAsync(
            notes, clinicContext, scopeResolver, tenantId, request.ClientId, request.NoteId, ct);
        if (note is null)
            return Result<ClientContactFollowUpDoneDto>.Failure(ClientContactNoteRules.NotFound());

        var input = request.Input;
        var resultText = input?.ResultText?.Trim();
        if (string.IsNullOrEmpty(resultText) && input?.NextFollowUpOn is not null)
        {
            return Result<ClientContactFollowUpDoneDto>.Failure(
                ClientContactNote.ValidationCode, "Yeni tekrar arama günü için sonuç notu yazın.");
        }

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var done = note.MarkFollowUpDone(userId, nowUtc);
        if (!done.IsSuccess)
            return Result<ClientContactFollowUpDoneDto>.Failure(done.Error);

        ClientContactNote? resultNote = null;
        if (!string.IsNullOrEmpty(resultText))
        {
            var created = ClientContactNote.Create(
                tenantId, note.ClinicId, note.ClientId, note.PetId, nowUtc, OperationDayBounds.ToLocalDate(nowUtc),
                input!.Channel ?? ClientContactChannel.Phone, resultText, input.NextFollowUpOn, userId, nowUtc);
            if (!created.IsSuccess)
                return Result<ClientContactFollowUpDoneDto>.Failure(created.Error);

            resultNote = created.Value!;
            await notes.AddAsync(resultNote, ct);
        }

        await notes.UpdateAsync(note, ct);
        await notes.SaveChangesAsync(ct);

        var dtos = await ClientContactNoteMapping.ToDtosAsync(
            resultNote is null ? [note] : [note, resultNote], users, pets, tenantId, userId, permissions, true, ct);
        return Result<ClientContactFollowUpDoneDto>.Success(new ClientContactFollowUpDoneDto(dtos[0], resultNote is null ? null : dtos[1]));
    }
}

/// <summary>Müşterinin notları, görüşme zamanına göre yeniden eskiye; silinmiş müşterinin notları okunur ama düzenlenemez.</summary>
public sealed class GetClientContactNotesQueryHandler(
    ITenantContext tenantContext,
    IClientContext clientContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    IReadRepository<Client> clients,
    IReadRepository<Pet> pets,
    IReadRepository<ClientContactNote> notes,
    IReadRepository<User> users,
    ICurrentUserPermissionChecker permissions)
    : IRequestHandler<GetClientContactNotesQuery, Result<IReadOnlyList<ClientContactNoteDto>>>
{
    public async ValueTask<Result<IReadOnlyList<ClientContactNoteDto>>> Handle(GetClientContactNotesQuery request, CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return ClientContactNoteRules.MissingTenant<IReadOnlyList<ClientContactNoteDto>>();

        var client = await clients.FirstOrDefaultAsync(new ClientByIdSpec(tenantId, request.ClientId), ct);
        if (client is null)
            return Result<IReadOnlyList<ClientContactNoteDto>>.Failure(ClientContactNoteRules.ClientNotFound());

        var scope = await scopeResolver.ResolveAsync(tenantId, clinicContext.ClinicId, ct);
        if (!scope.IsSuccess)
            return Result<IReadOnlyList<ClientContactNoteDto>>.Failure(scope.Error);

        var rows = await notes.ListAsync(new ClientContactNotesByClientSpec(tenantId, request.ClientId, scope.Value!), ct);
        if (rows.Count == 0)
            return Result<IReadOnlyList<ClientContactNoteDto>>.Success([]);

        var writable = !client.IsDeleted && !client.IsWalkIn && permissions.HasPermission(PermissionCatalog.ClientContactNotes.Create);
        return Result<IReadOnlyList<ClientContactNoteDto>>.Success(await ClientContactNoteMapping.ToDtosAsync(
            rows, users, pets, tenantId, clientContext.UserId ?? Guid.Empty, permissions, writable, ct));
    }
}

internal static class ClientContactNoteMapping
{
    /// <param name="writable">Müşteri yazılabilir ve kullanıcının yazma izni var; değilse hiçbir satır düzenlenemez.</param>
    public static async Task<IReadOnlyList<ClientContactNoteDto>> ToDtosAsync(
        IReadOnlyList<ClientContactNote> rows,
        IReadRepository<User> users,
        IReadRepository<Pet> pets,
        Guid tenantId,
        Guid userId,
        ICurrentUserPermissionChecker permissions,
        bool writable,
        CancellationToken ct)
    {
        var userIds = rows.Select(r => r.CreatedByUserId)
            .Concat(rows.Where(r => r.UpdatedByUserId is not null).Select(r => r.UpdatedByUserId!.Value))
            .Concat(rows.Where(r => r.FollowUpDoneByUserId is not null).Select(r => r.FollowUpDoneByUserId!.Value))
            .Distinct()
            .ToArray();
        var names = (await users.ListAsync(new ClientContactNoteUsersSpec(userIds), ct))
            .ToDictionary(u => u.Id, u => UserDisplayName.Resolve(u.DisplayName, u.Email));

        var petIds = rows.Where(r => r.PetId is not null).Select(r => r.PetId!.Value).Distinct().ToArray();
        var petNames = petIds.Length == 0
            ? new Dictionary<Guid, string>()
            : (await pets.ListAsync(new ClientContactNotePetNamesSpec(tenantId, petIds), ct)).ToDictionary(p => p.Id, p => p.Name);

        return rows.Select(r => new ClientContactNoteDto(
                r.Id,
                r.ClientId,
                r.ClinicId,
                r.ContactedAtUtc,
                r.Channel,
                r.Text,
                r.PetId,
                r.PetId is { } petId ? petNames.GetValueOrDefault(petId) : null,
                r.FollowUpOn,
                r.FollowUpDoneAtUtc,
                r.FollowUpDoneByUserId is { } doneBy ? names.GetValueOrDefault(doneBy) : null,
                r.CreatedByUserId,
                names.GetValueOrDefault(r.CreatedByUserId),
                r.CreatedAtUtc,
                r.UpdatedAtUtc,
                r.UpdatedByUserId is { } updatedBy ? names.GetValueOrDefault(updatedBy) : null,
                writable && ClientContactNoteRules.CanEdit(r, userId, permissions)))
            .ToList();
    }
}

public sealed record ClientContactNoteUser(Guid Id, string? DisplayName, string? Email);

public sealed class ClientContactNoteUsersSpec : Specification<User, ClientContactNoteUser>
{
    public ClientContactNoteUsersSpec(IReadOnlyCollection<Guid> userIds)
    {
        Query.AsNoTracking();
        Query.Where(u => userIds.Contains(u.Id));
        Query.Select(u => new ClientContactNoteUser(u.Id, u.DisplayName, u.Email));
    }
}

public sealed record ClientContactNotePet(Guid Id, string Name);

public sealed class ClientContactNotePetNamesSpec : Specification<Pet, ClientContactNotePet>
{
    public ClientContactNotePetNamesSpec(Guid tenantId, IReadOnlyCollection<Guid> petIds)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && petIds.Contains(p.Id));
        Query.Select(p => new ClientContactNotePet(p.Id, p.Name));
    }
}

/// <summary>Müşterinin verilen hastaları (hasta bağı denetimi).</summary>
public sealed class ClientContactNotePetsSpec : Specification<Pet>
{
    public ClientContactNotePetsSpec(Guid tenantId, Guid clientId, IReadOnlyCollection<Guid> petIds)
    {
        Query.AsNoTracking();
        Query.Where(p => p.TenantId == tenantId && p.ClientId == clientId && petIds.Contains(p.Id));
    }
}

public sealed class ClientContactNoteByIdSpec : Specification<ClientContactNote>, ISingleResultSpecification<ClientContactNote>
{
    public ClientContactNoteByIdSpec(Guid tenantId, Guid id)
        => Query.Where(n => n.TenantId == tenantId && n.Id == id);
}

/// <summary>Müşterinin silinmemiş notları (anonimleştirme; kapsamdan bağımsız).</summary>
public sealed class ClientContactNotesOpenByClientSpec : Specification<ClientContactNote>
{
    public ClientContactNotesOpenByClientSpec(Guid tenantId, Guid clientId)
        => Query.Where(n => n.TenantId == tenantId && n.ClientId == clientId && n.DeletedAtUtc == null);
}

public sealed class ClientContactNotesByClientSpec : Specification<ClientContactNote>
{
    public ClientContactNotesByClientSpec(Guid tenantId, Guid clientId, ClinicReadScope scope)
    {
        Query.AsNoTracking();
        Query.Where(n => n.TenantId == tenantId && n.ClientId == clientId && n.DeletedAtUtc == null);
        Query.ApplyClinicScope(scope.SingleClinicId, scope.AccessibleClinicIds);
        Query.OrderByDescending(n => n.ContactedAtUtc).ThenByDescending(n => n.CreatedAtUtc);
    }
}

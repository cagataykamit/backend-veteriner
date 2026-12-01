using System.Text.Json;
using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Clients.Specs;
using Backend.Veteriner.Application.Common;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Auditing;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Application.Clients.WhatsAppConsent;

// Müşteri WhatsApp hatırlatma izni: toplu işaretleme ekranı (ADR-057 K7; docs/WHATSAPP_API_CONTRACT.md §8).

/// <summary>Toplu işaretlemede klinik bu beyanı onaylar; metin denetim kaydına yazılır.</summary>
public static class ClientWhatsAppConsentDeclaration
{
    public const string Text = "Bu müşterilerden WhatsApp ile hatırlatma izni aldığımızı beyan ederiz.";
    public const string RequiredCode = "Clients.WhatsAppConsent.DeclarationRequired";
    public const int MaxClientsPerRequest = 200;
}

/// <param name="Allowed"><c>null</c> = hepsi; true = izinli; false = izinsiz.</param>
/// <param name="PreferredWhatsAppOnly">Yalnız tercih ettiği kanal WhatsApp olanlar. Filtre yokken de bu müşteriler listede önce gelir.</param>
public sealed record GetClientWhatsAppConsentListQuery(PageRequest PageRequest, bool? Allowed, bool PreferredWhatsAppOnly)
    : IRequest<Result<PagedResult<ClientWhatsAppConsentListItemDto>>>;

/// <param name="HasMobilePhone">Telefon geçerli bir Türkiye cep numarası (WhatsApp hatırlatması yalnız buna gider).</param>
public sealed record ClientWhatsAppConsentListItemDto(
    Guid Id,
    string FullName,
    string? Phone,
    bool HasMobilePhone,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ContactChannel PreferredContactChannel,
    bool RemindersOptedOut,
    bool WhatsAppRemindersAllowed,
    DateTime? WhatsAppConsentChangedAtUtc,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppConsentSource? WhatsAppConsentSource);

/// <summary>Seçilen müşterilerde WhatsApp iznini açar; <paramref name="DeclarationAccepted"/> zorunlu.</summary>
public sealed record GrantClientWhatsAppConsentBulkCommand(IReadOnlyList<Guid>? ClientIds, bool DeclarationAccepted)
    : IRequest<Result<ClientWhatsAppConsentBulkResultDto>>;

/// <param name="Changed">İzni yeni açılan müşteri sayısı.</param>
/// <param name="Skipped">Zaten izinli, "Hatırlatma istemiyor", peşin, silinmiş ya da bulunamayan.</param>
public sealed record ClientWhatsAppConsentBulkResultDto(int Requested, int Changed, int Skipped);

public sealed class GetClientWhatsAppConsentListQueryValidator : AbstractValidator<GetClientWhatsAppConsentListQuery>
{
    public GetClientWhatsAppConsentListQueryValidator()
    {
        RuleFor(x => x.PageRequest).NotNull();
        RuleFor(x => x.PageRequest.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageRequest.PageSize).InclusiveBetween(1, 200);
        RuleFor(x => x.PageRequest.Search)
            .MaximumLength(ListQueryTextSearch.MaxTermLength)
            .When(x => x.PageRequest.Search != null);
    }
}

public sealed class GrantClientWhatsAppConsentBulkCommandValidator : AbstractValidator<GrantClientWhatsAppConsentBulkCommand>
{
    public GrantClientWhatsAppConsentBulkCommandValidator()
    {
        RuleFor(x => x.ClientIds)
            .NotEmpty().WithMessage("En az bir müşteri seçin.")
            .Must(ids => ids is null || ids.Count <= ClientWhatsAppConsentDeclaration.MaxClientsPerRequest)
            .WithMessage($"Bir seferde en çok {ClientWhatsAppConsentDeclaration.MaxClientsPerRequest} müşteri işaretlenebilir.");
    }
}

public sealed class GetClientWhatsAppConsentListQueryHandler
    : IRequestHandler<GetClientWhatsAppConsentListQuery, Result<PagedResult<ClientWhatsAppConsentListItemDto>>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Client> _clients;

    public GetClientWhatsAppConsentListQueryHandler(ITenantContext tenantContext, IReadRepository<Client> clients)
    {
        _tenantContext = tenantContext;
        _clients = clients;
    }

    public async ValueTask<Result<PagedResult<ClientWhatsAppConsentListItemDto>>> Handle(
        GetClientWhatsAppConsentListQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<PagedResult<ClientWhatsAppConsentListItemDto>>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var page = Math.Max(1, request.PageRequest.Page);
        var pageSize = Math.Clamp(request.PageRequest.PageSize, 1, 200);
        var term = DailySearchTerm.Create(request.PageRequest.Search);

        var total = await _clients.CountAsync(
            new ClientWhatsAppConsentListSpec(tenantId, term, request.Allowed, request.PreferredWhatsAppOnly, null), ct);
        var items = total == 0
            ? []
            : await _clients.ListAsync(
                new ClientWhatsAppConsentListSpec(tenantId, term, request.Allowed, request.PreferredWhatsAppOnly, (page, pageSize)), ct);

        return Result<PagedResult<ClientWhatsAppConsentListItemDto>>.Success(
            PagedResult<ClientWhatsAppConsentListItemDto>.Create(items, total, page, pageSize));
    }
}

public sealed class GrantClientWhatsAppConsentBulkCommandHandler
    : IRequestHandler<GrantClientWhatsAppConsentBulkCommand, Result<ClientWhatsAppConsentBulkResultDto>>
{
    public const string AuditAction = "Client.WhatsAppConsent.BulkGrant";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IRepository<Client> _clients;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GrantClientWhatsAppConsentBulkCommandHandler> _logger;

    public GrantClientWhatsAppConsentBulkCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IRepository<Client> clients,
        IAuditLogWriter auditLogWriter,
        TimeProvider timeProvider,
        ILogger<GrantClientWhatsAppConsentBulkCommandHandler> logger)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _clients = clients;
        _auditLogWriter = auditLogWriter;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async ValueTask<Result<ClientWhatsAppConsentBulkResultDto>> Handle(GrantClientWhatsAppConsentBulkCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ClientWhatsAppConsentBulkResultDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        if (!request.DeclarationAccepted)
        {
            return Result<ClientWhatsAppConsentBulkResultDto>.Failure(
                ClientWhatsAppConsentDeclaration.RequiredCode,
                "İşaretlemek için müşterilerden izin alındığını beyan etmelisiniz.");
        }

        if (_clientContext.UserId is not { } userId)
            return Result<ClientWhatsAppConsentBulkResultDto>.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");

        Guid[] ids = [.. request.ClientIds!.Distinct()];
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var clients = await _clients.ListAsync(new ClientsForWhatsAppConsentSpec(tenantId, ids), ct);

        // "Hatırlatma istemiyor" müşteriye toplu izin yazılmaz: sahibin reddi beyandan önce gelir.
        var changed = clients
            .Where(c => !c.RemindersOptedOut && c.SetWhatsAppConsent(true, WhatsAppConsentSource.BulkDeclaration, userId, utcNow))
            .Select(c => c.Id)
            .ToList();

        if (changed.Count > 0)
        {
            try
            {
                await _clients.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result<ClientWhatsAppConsentBulkResultDto>.Failure(
                    "Clients.ConcurrencyConflict",
                    "Bazı müşteri kayıtları bu sırada değiştirildi; listeyi yenileyip tekrar deneyin.");
            }
        }

        await WriteAuditAsync(userId, ids.Length, changed, utcNow, ct);
        return Result<ClientWhatsAppConsentBulkResultDto>.Success(
            new ClientWhatsAppConsentBulkResultDto(ids.Length, changed.Count, ids.Length - changed.Count));
    }

    /// <summary>Kim, ne zaman, kaç müşteri ve beyan metni; yalnız gerçekten değişen kayıtlar listelenir.</summary>
    private async Task WriteAuditAsync(Guid userId, int requested, IReadOnlyList<Guid> changed, DateTime utcNow, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(
            new { declaration = ClientWhatsAppConsentDeclaration.Text, requested, changed = changed.Count, clientIds = changed },
            JsonOptions);
        var entry = new AuditLogEntry(
            ActorUserId: userId,
            Action: AuditAction,
            TargetType: nameof(Client),
            TargetId: $"Count={changed.Count}",
            Success: true,
            FailureReason: null,
            Route: _clientContext.Path,
            HttpMethod: _clientContext.Method,
            IpAddress: _clientContext.IpAddress,
            UserAgent: _clientContext.UserAgent,
            CorrelationId: _clientContext.CorrelationId,
            RequestName: nameof(GrantClientWhatsAppConsentBulkCommand),
            RequestPayload: payload,
            OccurredAtUtc: utcNow);

        try
        {
            await _auditLogWriter.WriteAsync(entry, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // AuditBehavior ile aynı: denetim yazımı iş sonucunu bozmaz, hata günlüğe düşer.
            _logger.LogError(ex, "WhatsApp toplu izin denetim kaydı yazılamadı. Count={Count}", changed.Count);
        }
    }
}

public sealed class ClientWhatsAppConsentListSpec : Specification<Client, ClientWhatsAppConsentListItemDto>
{
    public ClientWhatsAppConsentListSpec(Guid tenantId, DailySearchTerm? term, bool? allowed, bool preferredWhatsAppOnly, (int Page, int PageSize)? paging)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId && !c.IsWalkIn);
        Query.Where(Client.NotDeleted);
        if (term is not null)
            Query.WhereDailySearch(term);
        if (allowed is { } value)
            Query.Where(c => c.WhatsAppRemindersAllowed == value);
        if (preferredWhatsAppOnly)
            Query.Where(c => c.PreferredContactChannel == ContactChannel.WhatsApp);

        if (paging is { } p)
        {
            Query
                .OrderByDescending(c => c.PreferredContactChannel == ContactChannel.WhatsApp)
                .ThenBy(c => c.FullName)
                .ThenBy(c => c.Id)
                .Skip((p.Page - 1) * p.PageSize)
                .Take(p.PageSize);
        }

        Query.Select(c => new ClientWhatsAppConsentListItemDto(
            c.Id,
            c.FullName,
            c.Phone,
            c.PhoneNormalized != null,
            c.PreferredContactChannel,
            c.RemindersOptedOut,
            c.WhatsAppRemindersAllowed,
            c.WhatsAppConsentChangedAtUtc,
            c.WhatsAppConsentSource));
    }
}

/// <summary>WhatsApp hatırlatması alabilecek müşteriler (kural <see cref="Client.AcceptsWhatsAppReminders"/>).</summary>
public sealed class ClientsAcceptingWhatsAppSpec : Specification<Client>
{
    public ClientsAcceptingWhatsAppSpec(Guid tenantId)
    {
        Query.AsNoTracking();
        Query.Where(c => c.TenantId == tenantId);
        Query.Where(Client.AcceptsWhatsAppReminders);
    }
}

public sealed class ClientsForWhatsAppConsentSpec : Specification<Client>
{
    public ClientsForWhatsAppConsentSpec(Guid tenantId, IReadOnlyCollection<Guid> ids)
    {
        Query.Where(c => c.TenantId == tenantId && ids.Contains(c.Id));
        Query.Where(Client.NotDeleted);
    }
}

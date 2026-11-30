using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Ardalis.Specification;
using Backend.Veteriner.Application.Administrations.Commands.Create;
using Backend.Veteriner.Application.Administrations.Commands.Void;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Hospitalizations.Access;
using Backend.Veteriner.Application.Hospitalizations.Specs;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Domain.Administrations;
using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Hospitalizations.Medication;

// Yatış günlük uygulama çizelgesi (süreç denetimi bulgu 38; docs/HOSPITALIZATION_MODEL_API_CONTRACT.md §12).

public enum MedicationSlotState
{
    Planned,
    Overdue,
    Administered,
    Skipped,
}

public sealed record MedicationOrderDto(
    Guid Id,
    Guid? ProductId,
    string Name,
    decimal? DoseQuantity,
    string? DoseText,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AdministrationRoute? Route,
    int IntervalHours,
    DateTime FirstDoseAtUtc,
    DateTime? EndsAtUtc,
    string? Notes,
    DateTime? StoppedAtUtc,
    string? StopReason);

/// <param name="DoseId">Uygulanan/atlanan dozun kaydı; planlı dozda boş.</param>
/// <param name="AdministrationId">Ürünlü talimatta stok düşen uygulama kaydı.</param>
public sealed record MedicationSlotDto(
    Guid OrderId,
    DateTime ScheduledAtUtc,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] MedicationSlotState State,
    Guid? DoseId,
    DateTime? PerformedAtUtc,
    Guid? PerformedByUserId,
    string? PerformedByName,
    string? SkipReason,
    string? Note,
    Guid? AdministrationId);

public sealed record MedicationChartDto(
    Guid HospitalizationId,
    DateOnly Date,
    bool IsActive,
    IReadOnlyList<MedicationOrderDto> Orders,
    IReadOnlyList<MedicationSlotDto> Slots);

/// <summary>GET /hospitalizations/{id}/medication-chart?date= (İstanbul günü; boşsa bugün).</summary>
public sealed record GetHospitalizationMedicationChartQuery(Guid HospitalizationId, DateOnly? Date) : IRequest<Result<MedicationChartDto>>;

/// <summary>POST /hospitalizations/{id}/medication-orders.</summary>
public sealed record CreateMedicationOrderCommand(
    Guid HospitalizationId,
    Guid? ProductId,
    string? Name,
    decimal? DoseQuantity,
    string? DoseText,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] AdministrationRoute? Route,
    int IntervalHours,
    DateTime FirstDoseAtUtc,
    DateTime? EndsAtUtc,
    string? Notes) : IRequest<Result<MedicationOrderDto>>, IAuditableRequest
{
    public string AuditAction => "Hospitalization.MedicationOrder.Create";
    public string? AuditTarget => $"HospitalizationId={HospitalizationId}";
}

/// <summary>POST /hospitalizations/{id}/medication-orders/{orderId}/stop.</summary>
public sealed record StopMedicationOrderCommand(Guid HospitalizationId, Guid OrderId, string? Reason) : IRequest<Result>, IAuditableRequest
{
    public string AuditAction => "Hospitalization.MedicationOrder.Stop";
    public string? AuditTarget => $"HospitalizationId={HospitalizationId};OrderId={OrderId}";
}

public enum MedicationDoseAction
{
    Administered,
    Skipped,
}

/// <summary>
/// POST /hospitalizations/{id}/medication-orders/{orderId}/doses: planlı doz uygulandı ya da gerekçeyle atlandı. Ürünlü talimatta
/// uygulama mevcut <see cref="CreateAdministrationCommand"/> ile yazılır (stok düşümü, parti, ücret bekleyen aynı kural; ek izin
/// <c>Administrations.Create</c>). Uygulama yatışın muayenesine bağlanmaz: kesinleşmiş muayene gerekçesi yatış dozunda istenmez.
/// </summary>
public sealed record RecordMedicationDoseCommand(
    Guid HospitalizationId,
    Guid OrderId,
    DateTime ScheduledAtUtc,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] MedicationDoseAction Action,
    DateTime? AdministeredAtUtc = null,
    Guid? BatchId = null,
    string? SkipReason = null,
    string? Note = null) : IRequest<Result<MedicationSlotDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Hospitalization.MedicationDose.Record";
    public string? AuditTarget => $"HospitalizationId={HospitalizationId};OrderId={OrderId};Action={Action}";
}

/// <summary>POST /hospitalizations/{id}/medication-doses/{doseId}/void: yanlış kayıt geri alınır; bağlı uygulama iptal, stok geri.</summary>
public sealed record VoidMedicationDoseCommand(Guid HospitalizationId, Guid DoseId, string? Reason)
    : IRequest<Result>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Hospitalization.MedicationDose.Void";
    public string? AuditTarget => $"HospitalizationId={HospitalizationId};DoseId={DoseId}";
}

/// <summary>Çizelge kuralı: planlı doz, saatinden bu süre geçince "gecikti" görünür.</summary>
public static class MedicationChartRules
{
    public static readonly TimeSpan OverdueAfter = TimeSpan.FromMinutes(60);

    public static MedicationSlotState StateOf(HospitalizationMedicationDose? dose, DateTime scheduledAtUtc, DateTime utcNow)
        => dose?.Status switch
        {
            HospitalizationMedicationDoseStatus.Administered => MedicationSlotState.Administered,
            HospitalizationMedicationDoseStatus.Skipped => MedicationSlotState.Skipped,
            _ => utcNow > scheduledAtUtc + OverdueAfter ? MedicationSlotState.Overdue : MedicationSlotState.Planned,
        };

    /// <summary>Aynı planlı doza tekrar gönderimde aynı uygulama kaydı bulunur (uygulama tekrar koruması).</summary>
    public static Guid AdministrationRequestId(Guid orderId, DateTime scheduledAtUtc)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes($"hospitalization-dose:{orderId:N}:{scheduledAtUtc.Ticks}"));
        return new Guid(hash);
    }
}

internal static class MedicationMapping
{
    public static MedicationOrderDto ToDto(HospitalizationMedicationOrder o)
        => new(o.Id, o.ProductId, o.Name, o.DoseQuantity, o.DoseText, o.Route, o.IntervalHours, o.FirstDoseAtUtc, o.EndsAtUtc, o.Notes,
            o.StoppedAtUtc, o.StopReason);

    public static MedicationSlotDto ToSlot(
        Guid orderId, DateTime scheduledAtUtc, HospitalizationMedicationDose? dose, DateTime utcNow, IReadOnlyDictionary<Guid, string?> names)
        => new(
            orderId,
            scheduledAtUtc,
            MedicationChartRules.StateOf(dose, scheduledAtUtc, utcNow),
            dose?.Id,
            dose?.PerformedAtUtc,
            dose?.PerformedByUserId,
            dose is null ? null : names.GetValueOrDefault(dose.PerformedByUserId),
            dose?.SkipReason,
            dose?.Note,
            dose?.AdministrationId);
}

/// <summary>Yatış okuma/yazma bağlamı: kiracı, kullanıcı ve klinik erişimi.</summary>
internal static class MedicationContext
{
    public static async Task<Result<(Guid TenantId, Hospitalization Hospitalization)>> LoadAsync(
        ITenantContext tenantContext,
        IClinicReadScopeResolver scope,
        IReadRepository<Hospitalization> hospitalizations,
        Guid hospitalizationId,
        CancellationToken ct)
    {
        if (tenantContext.TenantId is not { } tenantId)
            return Result<(Guid, Hospitalization)>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok.");
        var hospitalization = await hospitalizations.FirstOrDefaultAsync(new HospitalizationByIdSpec(tenantId, hospitalizationId), ct);
        if (hospitalization is null)
            return Result<(Guid, Hospitalization)>.Failure("Hospitalizations.NotFound", "Yatış kaydı bulunamadı.");
        var access = await HospitalizationClinicWriteScope.EnsureWriteAccessAsync(scope, tenantId, hospitalization.ClinicId, ct);
        return access.IsSuccess
            ? Result<(Guid, Hospitalization)>.Success((tenantId, hospitalization))
            : Result<(Guid, Hospitalization)>.Failure(access.Error);
    }

    public static DateTime? EndOf(Hospitalization h) => h.DischargedAtUtc ?? h.CancelledAtUtc;
}

public sealed class GetHospitalizationMedicationChartQueryHandler
    : IRequestHandler<GetHospitalizationMedicationChartQuery, Result<MedicationChartDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IReadRepository<Hospitalization> _hospitalizations;
    private readonly IReadRepository<HospitalizationMedicationOrder> _orders;
    private readonly IReadRepository<HospitalizationMedicationDose> _doses;
    private readonly IClinicVeterinarianReader _names;
    private readonly TimeProvider _timeProvider;

    public GetHospitalizationMedicationChartQueryHandler(
        ITenantContext tenantContext,
        IClinicReadScopeResolver scope,
        IReadRepository<Hospitalization> hospitalizations,
        IReadRepository<HospitalizationMedicationOrder> orders,
        IReadRepository<HospitalizationMedicationDose> doses,
        IClinicVeterinarianReader names,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _scope = scope;
        _hospitalizations = hospitalizations;
        _orders = orders;
        _doses = doses;
        _names = names;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<MedicationChartDto>> Handle(GetHospitalizationMedicationChartQuery request, CancellationToken ct)
    {
        var loaded = await MedicationContext.LoadAsync(_tenantContext, _scope, _hospitalizations, request.HospitalizationId, ct);
        if (!loaded.IsSuccess)
            return Result<MedicationChartDto>.Failure(loaded.Error);
        var (tenantId, hospitalization) = loaded.Value;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var date = request.Date ?? OperationDayBounds.ToLocalDate(utcNow);
        var (fromUtc, toUtc) = OperationDayBounds.ForLocalDate(date);

        var orders = await _orders.ListAsync(new MedicationOrdersOfHospitalizationSpec(tenantId, hospitalization.Id), ct);
        var doses = (await _doses.ListAsync(new MedicationDosesBetweenSpec(tenantId, hospitalization.Id, fromUtc, toUtc), ct))
            .ToDictionary(d => (d.OrderId, d.ScheduledAtUtc));
        var names = doses.Count == 0
            ? new Dictionary<Guid, string?>()
            : await _names.GetNamesAsync(doses.Values.Select(d => d.PerformedByUserId).Distinct().ToArray(), ct);

        var end = MedicationContext.EndOf(hospitalization);
        var slots = orders
            .SelectMany(o => o.ScheduledBetween(fromUtc, toUtc, end).Select(at => (Order: o, At: at)))
            .Select(s => MedicationMapping.ToSlot(s.Order.Id, s.At, doses.GetValueOrDefault((s.Order.Id, s.At)), utcNow, names))
            // Talimat sonradan durdurulsa da kayıtlı doz görünür.
            .Concat(doses.Values
                .Where(d => !orders.Any(o => o.Id == d.OrderId && o.ScheduledBetween(d.ScheduledAtUtc, d.ScheduledAtUtc.AddTicks(1), end).Any()))
                .Select(d => MedicationMapping.ToSlot(d.OrderId, d.ScheduledAtUtc, d, utcNow, names)))
            .OrderBy(s => s.ScheduledAtUtc)
            .ThenBy(s => s.OrderId)
            .ToList();

        return Result<MedicationChartDto>.Success(new MedicationChartDto(
            hospitalization.Id, date, hospitalization.IsActive, orders.Select(MedicationMapping.ToDto).ToList(), slots));
    }
}

public sealed class CreateMedicationOrderCommandHandler : IRequestHandler<CreateMedicationOrderCommand, Result<MedicationOrderDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IReadRepository<Hospitalization> _hospitalizations;
    private readonly IReadRepository<Product> _products;
    private readonly IRepository<HospitalizationMedicationOrder> _orders;
    private readonly TimeProvider _timeProvider;

    public CreateMedicationOrderCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicReadScopeResolver scope,
        IReadRepository<Hospitalization> hospitalizations,
        IReadRepository<Product> products,
        IRepository<HospitalizationMedicationOrder> orders,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _scope = scope;
        _hospitalizations = hospitalizations;
        _products = products;
        _orders = orders;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<MedicationOrderDto>> Handle(CreateMedicationOrderCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result<MedicationOrderDto>.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");
        var loaded = await MedicationContext.LoadAsync(_tenantContext, _scope, _hospitalizations, request.HospitalizationId, ct);
        if (!loaded.IsSuccess)
            return Result<MedicationOrderDto>.Failure(loaded.Error);
        var (tenantId, hospitalization) = loaded.Value;

        var name = request.Name;
        if (request.ProductId is { } productId)
        {
            var product = await _products.FirstOrDefaultAsync(new ProductByIdSpec(tenantId, productId), ct);
            if (product is null)
                return Result<MedicationOrderDto>.Failure("Products.NotFound", "Ürün bulunamadı.");
            if (!product.IsActive || !product.IsStockTracked)
                return Result<MedicationOrderDto>.Failure("Products.NotStockTracked", "Talimata yalnız aktif stoklu ürün seçilebilir; hizmet için ürünsüz talimat girin.");
            name = string.IsNullOrWhiteSpace(name) ? product.Name : name;
        }

        var created = HospitalizationMedicationOrder.Create(
            hospitalization, request.ProductId, name, request.DoseQuantity, request.DoseText, request.Route, request.IntervalHours,
            request.FirstDoseAtUtc, request.EndsAtUtc, request.Notes, userId, _timeProvider.GetUtcNow().UtcDateTime);
        if (!created.IsSuccess)
            return Result<MedicationOrderDto>.Failure(created.Error);

        await _orders.AddAsync(created.Value!, ct);
        await _orders.SaveChangesAsync(ct);
        return Result<MedicationOrderDto>.Success(MedicationMapping.ToDto(created.Value!));
    }
}

public sealed class StopMedicationOrderCommandHandler : IRequestHandler<StopMedicationOrderCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IReadRepository<Hospitalization> _hospitalizations;
    private readonly IRepository<HospitalizationMedicationOrder> _orders;
    private readonly TimeProvider _timeProvider;

    public StopMedicationOrderCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicReadScopeResolver scope,
        IReadRepository<Hospitalization> hospitalizations,
        IRepository<HospitalizationMedicationOrder> orders,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _scope = scope;
        _hospitalizations = hospitalizations;
        _orders = orders;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result> Handle(StopMedicationOrderCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");
        var loaded = await MedicationContext.LoadAsync(_tenantContext, _scope, _hospitalizations, request.HospitalizationId, ct);
        if (!loaded.IsSuccess)
            return Result.Failure(loaded.Error);
        var (tenantId, hospitalization) = loaded.Value;

        var order = await _orders.FirstOrDefaultAsync(new MedicationOrderByIdSpec(tenantId, hospitalization.Id, request.OrderId), ct);
        if (order is null)
            return Result.Failure("Hospitalizations.MedicationOrderNotFound", "Talimat bulunamadı.");

        var stopped = order.Stop(request.Reason, userId, _timeProvider.GetUtcNow().UtcDateTime);
        if (!stopped.IsSuccess)
            return stopped;
        await _orders.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class RecordMedicationDoseCommandHandler : IRequestHandler<RecordMedicationDoseCommand, Result<MedicationSlotDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IReadRepository<Hospitalization> _hospitalizations;
    private readonly IReadRepository<HospitalizationMedicationOrder> _orders;
    private readonly IRepository<HospitalizationMedicationDose> _doses;
    private readonly IClinicVeterinarianReader _names;
    private readonly ISender _sender;
    private readonly TimeProvider _timeProvider;

    public RecordMedicationDoseCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        ICurrentUserPermissionChecker permissions,
        IClinicReadScopeResolver scope,
        IReadRepository<Hospitalization> hospitalizations,
        IReadRepository<HospitalizationMedicationOrder> orders,
        IRepository<HospitalizationMedicationDose> doses,
        IClinicVeterinarianReader names,
        ISender sender,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _permissions = permissions;
        _scope = scope;
        _hospitalizations = hospitalizations;
        _orders = orders;
        _doses = doses;
        _names = names;
        _sender = sender;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<MedicationSlotDto>> Handle(RecordMedicationDoseCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result<MedicationSlotDto>.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");
        var loaded = await MedicationContext.LoadAsync(_tenantContext, _scope, _hospitalizations, request.HospitalizationId, ct);
        if (!loaded.IsSuccess)
            return Result<MedicationSlotDto>.Failure(loaded.Error);
        var (tenantId, hospitalization) = loaded.Value;

        var order = await _orders.FirstOrDefaultAsync(new MedicationOrderByIdSpec(tenantId, hospitalization.Id, request.OrderId), ct);
        if (order is null)
            return Result<MedicationSlotDto>.Failure("Hospitalizations.MedicationOrderNotFound", "Talimat bulunamadı.");

        var scheduledAtUtc = DateTime.SpecifyKind(request.ScheduledAtUtc, DateTimeKind.Utc);
        if (await _doses.AnyAsync(new ActiveMedicationDoseSpec(tenantId, order.Id, scheduledAtUtc), ct))
            return Result<MedicationSlotDto>.Failure("Hospitalizations.MedicationDoseAlreadyRecorded", "Bu doz zaten kaydedilmiş; önce kaydı geri alın.");

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        Result<HospitalizationMedicationDose> dose;
        if (request.Action == MedicationDoseAction.Skipped)
        {
            dose = HospitalizationMedicationDose.Skip(order, hospitalization, scheduledAtUtc, request.SkipReason, userId, utcNow);
        }
        else
        {
            var administeredAtUtc = request.AdministeredAtUtc is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : utcNow;
            Guid? administrationId = null;
            if (order.ProductId is { } productId)
            {
                // Stok düşümü uygulama iznidir (aşı kaydıyla aynı kural); doz kaydı planı doğruladıktan sonra yazılır.
                if (!_permissions.HasPermission(PermissionCatalog.Administrations.Create))
                {
                    return Result<MedicationSlotDto>.Failure(
                        "Hospitalizations.AdministrationForbidden", "Stoklu ürünün dozunu kaydetmek için uygulama kaydı yetkisi gerekir.");
                }

                var check = HospitalizationMedicationDose.EnsureRecordable(order, hospitalization, scheduledAtUtc);
                if (!check.IsSuccess)
                    return Result<MedicationSlotDto>.Failure(check.Error);

                var administration = await _sender.Send(
                    new CreateAdministrationCommand(
                        hospitalization.ClinicId,
                        hospitalization.PetId,
                        ExaminationId: null,
                        TreatmentId: null,
                        productId,
                        order.DoseQuantity!.Value,
                        administeredAtUtc,
                        $"Yatış talimatı: {order.Name}",
                        LateEntryReason: null,
                        RequestId: MedicationChartRules.AdministrationRequestId(order.Id, scheduledAtUtc),
                        BatchId: request.BatchId,
                        Route: order.Route,
                        // Çizelge eksik stok onayı sormaz (ADR-056 K6 onayı uygulama ucunda); yetersiz stok InsufficientStock döner.
                        OfferShortageConfirmation: false),
                    ct);
                if (!administration.IsSuccess)
                    return Result<MedicationSlotDto>.Failure(administration.Error);
                administrationId = administration.Value!.Administration.Id;
            }

            dose = HospitalizationMedicationDose.Administer(
                order, hospitalization, scheduledAtUtc, administeredAtUtc, administrationId, request.Note, userId, utcNow);
        }

        if (!dose.IsSuccess)
            return Result<MedicationSlotDto>.Failure(dose.Error);

        await _doses.AddAsync(dose.Value!, ct);
        try
        {
            await _doses.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<MedicationSlotDto>.Failure("Hospitalizations.MedicationDoseAlreadyRecorded", "Bu doz bu sırada başka biri tarafından kaydedildi.");
        }

        var names = await _names.GetNamesAsync([userId], ct);
        return Result<MedicationSlotDto>.Success(MedicationMapping.ToSlot(order.Id, scheduledAtUtc, dose.Value, utcNow, names));
    }
}

public sealed class VoidMedicationDoseCommandHandler : IRequestHandler<VoidMedicationDoseCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IReadRepository<Hospitalization> _hospitalizations;
    private readonly IRepository<HospitalizationMedicationDose> _doses;
    private readonly ISender _sender;
    private readonly TimeProvider _timeProvider;

    public VoidMedicationDoseCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        ICurrentUserPermissionChecker permissions,
        IClinicReadScopeResolver scope,
        IReadRepository<Hospitalization> hospitalizations,
        IRepository<HospitalizationMedicationDose> doses,
        ISender sender,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _permissions = permissions;
        _scope = scope;
        _hospitalizations = hospitalizations;
        _doses = doses;
        _sender = sender;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result> Handle(VoidMedicationDoseCommand request, CancellationToken ct)
    {
        if (_clientContext.UserId is not { } userId)
            return Result.Failure("Auth.Unauthorized.UserContextMissing", "Kullanıcı bağlamı yok.");
        var loaded = await MedicationContext.LoadAsync(_tenantContext, _scope, _hospitalizations, request.HospitalizationId, ct);
        if (!loaded.IsSuccess)
            return Result.Failure(loaded.Error);
        var (tenantId, hospitalization) = loaded.Value;

        var dose = await _doses.FirstOrDefaultAsync(new MedicationDoseByIdSpec(tenantId, hospitalization.Id, request.DoseId), ct);
        if (dose is null)
            return Result.Failure("Hospitalizations.MedicationDoseNotFound", "Doz kaydı bulunamadı.");

        var voided = dose.Void(request.Reason, userId, _timeProvider.GetUtcNow().UtcDateTime);
        if (!voided.IsSuccess)
            return voided;

        if (dose.AdministrationId is { } administrationId)
        {
            // Uygulama iptali düzeltme yetkisidir (yönetici düzeyi); stok geri verilir.
            if (!_permissions.HasPermission(PermissionCatalog.Administrations.Correct))
                return Result.Failure("Hospitalizations.AdministrationForbidden", "Stoklu dozu geri almak için uygulama düzeltme yetkisi gerekir.");
            var administration = await _sender.Send(new VoidAdministrationCommand(administrationId, request.Reason, "StockReturned"), ct);
            if (!administration.IsSuccess)
                return Result.Failure(administration.Error);
        }

        await _doses.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class MedicationOrdersOfHospitalizationSpec : Specification<HospitalizationMedicationOrder>
{
    public MedicationOrdersOfHospitalizationSpec(Guid tenantId, Guid hospitalizationId)
    {
        Query.AsNoTracking();
        Query.Where(o => o.TenantId == tenantId && o.HospitalizationId == hospitalizationId);
        Query.OrderBy(o => o.CreatedAtUtc).ThenBy(o => o.Id);
    }
}

public sealed class MedicationOrderByIdSpec : Specification<HospitalizationMedicationOrder>
{
    public MedicationOrderByIdSpec(Guid tenantId, Guid hospitalizationId, Guid orderId)
        => Query.Where(o => o.TenantId == tenantId && o.HospitalizationId == hospitalizationId && o.Id == orderId);
}

public sealed class MedicationDosesBetweenSpec : Specification<HospitalizationMedicationDose>
{
    public MedicationDosesBetweenSpec(Guid tenantId, Guid hospitalizationId, DateTime fromUtc, DateTime toUtc)
    {
        Query.AsNoTracking();
        Query.Where(d => d.TenantId == tenantId && d.HospitalizationId == hospitalizationId && d.VoidedAtUtc == null
                         && d.ScheduledAtUtc >= fromUtc && d.ScheduledAtUtc < toUtc);
    }
}

public sealed class ActiveMedicationDoseSpec : Specification<HospitalizationMedicationDose>
{
    public ActiveMedicationDoseSpec(Guid tenantId, Guid orderId, DateTime scheduledAtUtc)
    {
        Query.AsNoTracking();
        Query.Where(d => d.TenantId == tenantId && d.OrderId == orderId && d.ScheduledAtUtc == scheduledAtUtc && d.VoidedAtUtc == null);
    }
}

public sealed class MedicationDoseByIdSpec : Specification<HospitalizationMedicationDose>
{
    public MedicationDoseByIdSpec(Guid tenantId, Guid hospitalizationId, Guid doseId)
        => Query.Where(d => d.TenantId == tenantId && d.HospitalizationId == hospitalizationId && d.Id == doseId);
}

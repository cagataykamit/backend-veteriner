using Ardalis.Specification;
using Backend.Veteriner.Application.Appointments.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Examinations.Specs;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Application.Visits.Specs;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Visits;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Examinations.Fees;

/// <summary>Muayene oluşturma/ücret değiştirme seçimi: <see cref="ProductId"/> boş = ücret yok. Seçim hiç verilmezse klinik kuralı uygulanır.</summary>
public sealed record ExaminationFeeChoiceDto(Guid? ProductId);

/// <summary>Ücret hizmeti: ad ve katalog fiyatı (TRY değilse ya da bedelsizse <see cref="UnitPrice"/> boş).</summary>
public sealed record ExaminationFeeOptionDto(Guid ProductId, string Name, decimal? UnitPrice);

/// <summary>
/// Muayenenin ücret durumu: <c>None</c> (ücret kalemi yok), <c>Pending</c> (ücret bekliyor), <c>Converted</c> (ücrete çevrildi),
/// <c>Waived</c> (ücretsiz sayıldı). Karara bağlanmış ücret değiştirilemez; ücret düzeltmesiyle yönetilir.
/// </summary>
public sealed record ExaminationFeeStateDto(ExaminationFeeOptionDto? Fee, string Status, Guid? ChargeSuggestionId);

/// <summary>
/// Muayene ücreti kuralı (ADR-056 K4, süreç denetimi 29) — uygulama tarafında tek yer: klinik ayarından (<see cref="ClinicChargeSettings"/>)
/// varsayılanı çözer, oluşturmada kalemi doğurur, sonradan değişikliği uygular. Ücret hizmeti kiracının aktif hizmet türü ürünüdür.
/// </summary>
public sealed class ExaminationFeeService
{
    public const string FeeAlreadyDecidedCode = "Examinations.FeeAlreadyDecided";

    private readonly IReadRepository<ClinicChargeSettings> _settings;
    private readonly IReadRepository<Product> _products;
    private readonly IRepository<ChargeSuggestion> _suggestions;

    public ExaminationFeeService(
        IReadRepository<ClinicChargeSettings> settings,
        IReadRepository<Product> products,
        IRepository<ChargeSuggestion> suggestions)
    {
        _settings = settings;
        _products = products;
        _suggestions = suggestions;
    }

    /// <summary>Kliniğin bu randevu nedeni (yoksa randevusuz) için önerdiği ücret hizmeti; tanımsız ya da hizmet pasifse <c>null</c>.</summary>
    public async Task<Product?> DefaultFeeAsync(Guid tenantId, Guid clinicId, Guid? appointmentReasonId, CancellationToken ct)
    {
        var settings = await _settings.FirstOrDefaultAsync(new ClinicChargeSettingsByClinicSpec(tenantId, clinicId, track: false), ct);
        if (settings?.ExaminationFeeProductIdFor(appointmentReasonId) is not { } productId)
            return null;

        var product = await _products.FirstOrDefaultAsync(new ProductByIdSpec(tenantId, productId), ct);
        return IsUsableService(product) ? product : null;
    }

    /// <summary>Seçilen ücret hizmetini doğrular: kiracının aktif hizmeti olmalı.</summary>
    public async Task<Result<Product>> ResolveServiceAsync(Guid tenantId, Guid productId, CancellationToken ct)
    {
        var product = await _products.FirstOrDefaultAsync(new ProductByIdSpec(tenantId, productId), ct);
        return IsUsableService(product)
            ? Result<Product>.Success(product!)
            : Result<Product>.Failure("Examinations.FeeServiceInvalid", "Muayene ücreti kiracının aktif bir hizmeti olmalıdır.");
    }

    /// <summary>
    /// Yeni muayenenin ücret kalemi (aynı SaveChanges'te yazılır): seçim verilmişse o (boş = ücret yok), verilmemişse yalnız bugünkü muayenede
    /// klinik kuralı (geçmiş tarihli muayene arşiv kaydıdır, ücret önerilmez). Bedelsiz hizmet kalem doğurmaz.
    /// </summary>
    public async Task<Result> ApplyOnCreateAsync(
        Examination examination, Guid? appointmentReasonId, ExaminationFeeChoiceDto? choice, DateTime utcNow, CancellationToken ct)
    {
        Product? service;
        if (choice is not null)
        {
            if (choice.ProductId is not { } chosenId)
                return Result.Success();

            var resolved = await ResolveServiceAsync(examination.TenantId, chosenId, ct);
            if (!resolved.IsSuccess)
                return Result.Failure(resolved.Error);
            service = resolved.Value;
        }
        else
        {
            if (OperationDayBounds.ToLocalDate(examination.ExaminedAtUtc) != OperationDayBounds.ToLocalDate(utcNow))
                return Result.Success();
            service = await DefaultFeeAsync(examination.TenantId, examination.ClinicId, appointmentReasonId, ct);
        }

        return service is null ? Result.Success() : await AddSuggestionAsync(examination, service, utcNow, ct);
    }

    /// <summary>
    /// Ücreti değiştirir: bekleyen ücret kalemi düşer, yeni hizmet fiyatlıysa yeni kalem doğar. Ücret ücrete çevrilmiş ya da ücretsiz
    /// sayılmışsa değişmez (<see cref="FeeAlreadyDecidedCode"/>).
    /// </summary>
    public async Task<Result> ChangeAsync(Examination examination, Guid? productId, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        var current = await _suggestions.ListAsync(new ExaminationFeeSuggestionsSpec(examination.TenantId, examination.Id, track: true), ct);
        if (current.Any(s => s.Status is ChargeSuggestionStatus.Converted or ChargeSuggestionStatus.Waived))
        {
            return Result.Failure(
                FeeAlreadyDecidedCode,
                "Muayene ücreti ücrete çevrildi ya da ücretsiz sayıldı; değiştirmek için ücret kaydını düzeltin.");
        }

        Product? service = null;
        if (productId is { } id)
        {
            var resolved = await ResolveServiceAsync(examination.TenantId, id, ct);
            if (!resolved.IsSuccess)
                return Result.Failure(resolved.Error);
            service = resolved.Value;
        }

        var pending = current.FirstOrDefault(s => s.IsPending);
        if (pending is not null && pending.ProductId == service?.Id)
            return Result.Success();

        if (pending is not null && pending.CancelForVoidedSource(userId, utcNow))
            await _suggestions.UpdateAsync(pending, ct);

        return service is null ? Result.Success() : await AddSuggestionAsync(examination, service, utcNow, ct);
    }

    /// <summary>Muayenenin geçerli ücret durumu (düşen kalemler hariç; en yeni karar).</summary>
    public async Task<ExaminationFeeStateDto> GetStateAsync(Guid tenantId, Guid examinationId, CancellationToken ct)
    {
        var items = await _suggestions.ListAsync(new ExaminationFeeSuggestionsSpec(tenantId, examinationId, track: false), ct);
        var current = items.OrderByDescending(s => s.CreatedAtUtc).FirstOrDefault();
        return current is null
            ? new ExaminationFeeStateDto(null, "None", null)
            : new ExaminationFeeStateDto(
                new ExaminationFeeOptionDto(current.ProductId ?? Guid.Empty, current.Description, current.SuggestedUnitPrice),
                current.Status.ToString(),
                current.Id);
    }

    public static ExaminationFeeOptionDto ToOption(Product product)
        => new(product.Id, product.Name, ChargeSuggestion.IsChargeable(product) ? product.UnitPrice : null);

    private async Task<Result> AddSuggestionAsync(Examination examination, Product service, DateTime utcNow, CancellationToken ct)
    {
        if (!ChargeSuggestion.IsChargeable(service))
            return Result.Success();

        var suggestion = ChargeSuggestion.ForExaminationFee(examination, service, utcNow);
        if (!suggestion.IsSuccess)
            return Result.Failure(suggestion.Error);

        await _suggestions.AddAsync(suggestion.Value!, ct);
        return Result.Success();
    }

    private static bool IsUsableService(Product? product)
        => product is { Kind: ProductKind.Service, IsActive: true };
}

/// <summary>Kliniğin ücret ayarı (izlenen ya da salt okunur).</summary>
public sealed class ClinicChargeSettingsByClinicSpec : Specification<ClinicChargeSettings>
{
    public ClinicChargeSettingsByClinicSpec(Guid tenantId, Guid clinicId, bool track)
    {
        Query.Where(s => s.TenantId == tenantId && s.ClinicId == clinicId);
        if (!track)
            Query.AsNoTracking();
    }
}

/// <summary>Muayenenin ücret kalemleri (düşenler hariç).</summary>
public sealed class ExaminationFeeSuggestionsSpec : Specification<ChargeSuggestion>
{
    public ExaminationFeeSuggestionsSpec(Guid tenantId, Guid examinationId, bool track)
    {
        Query.Where(s => s.TenantId == tenantId
                         && s.ExaminationId == examinationId
                         && s.SourceType == ChargeSuggestion.ExaminationFeeSource
                         && s.Status != ChargeSuggestionStatus.Cancelled);
        if (!track)
            Query.AsNoTracking();
    }
}

// ---- Uçlar: varsayılan ücret, muayenenin ücreti, ücret değiştirme ----

/// <summary>
/// GET /api/v1/examinations/fee-default?clinicId&amp;appointmentId&amp;visitId — yeni muayene formunun önerilen ücreti. Randevu (doğrudan ya da
/// gelişin randevusu) nedeni kuralı, yoksa klinik varsayılanı. Seçenekler için hizmet listesi ürün uçlarındandır.
/// </summary>
public sealed record GetExaminationFeeDefaultQuery(Guid ClinicId, Guid? AppointmentId, Guid? VisitId) : IRequest<Result<ExaminationFeeOptionDto?>>;

public sealed class GetExaminationFeeDefaultQueryHandler : IRequestHandler<GetExaminationFeeDefaultQuery, Result<ExaminationFeeOptionDto?>>
{
    private readonly IClinicReadScopeResolver _scope;
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<Appointment> _appointments;
    private readonly IReadRepository<Visit> _visits;
    private readonly ExaminationFeeService _fees;

    public GetExaminationFeeDefaultQueryHandler(
        IClinicReadScopeResolver scope,
        ITenantContext tenantContext,
        IReadRepository<Appointment> appointments,
        IReadRepository<Visit> visits,
        ExaminationFeeService fees)
    {
        _scope = scope;
        _tenantContext = tenantContext;
        _appointments = appointments;
        _visits = visits;
        _fees = fees;
    }

    public async ValueTask<Result<ExaminationFeeOptionDto?>> Handle(GetExaminationFeeDefaultQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<ExaminationFeeOptionDto?>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var access = await _scope.ResolveAsync(tenantId, request.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<ExaminationFeeOptionDto?>.Failure(access.Error);

        var appointmentId = request.AppointmentId;
        if (appointmentId is null && request.VisitId is { } visitId)
            appointmentId = (await _visits.FirstOrDefaultAsync(new VisitByIdSpec(tenantId, visitId, asNoTracking: true), ct))?.AppointmentId;

        Guid? reasonId = null;
        if (appointmentId is { } aid)
            reasonId = (await _appointments.FirstOrDefaultAsync(new AppointmentByIdSpec(tenantId, aid), ct))?.ReasonId;

        var product = await _fees.DefaultFeeAsync(tenantId, request.ClinicId, reasonId, ct);
        return Result<ExaminationFeeOptionDto?>.Success(product is null ? null : ExaminationFeeService.ToOption(product));
    }
}

/// <summary>GET /api/v1/examinations/{id}/fee — muayenenin ücret durumu.</summary>
public sealed record GetExaminationFeeQuery(Guid ExaminationId) : IRequest<Result<ExaminationFeeStateDto>>;

public sealed class GetExaminationFeeQueryHandler : IRequestHandler<GetExaminationFeeQuery, Result<ExaminationFeeStateDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IReadRepository<Examination> _examinations;
    private readonly ExaminationFeeService _fees;

    public GetExaminationFeeQueryHandler(
        ITenantContext tenantContext, IClinicReadScopeResolver scope, IReadRepository<Examination> examinations, ExaminationFeeService fees)
    {
        _tenantContext = tenantContext;
        _scope = scope;
        _examinations = examinations;
        _fees = fees;
    }

    public async ValueTask<Result<ExaminationFeeStateDto>> Handle(GetExaminationFeeQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<ExaminationFeeStateDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var exam = await _examinations.FirstOrDefaultAsync(new ExaminationByIdSpec(tenantId, request.ExaminationId), ct);
        if (exam is null || !(await _scope.ResolveAsync(tenantId, exam.ClinicId, ct)).IsSuccess)
            return Result<ExaminationFeeStateDto>.Failure("Examinations.NotFound", "Muayene bulunamadı.");

        return Result<ExaminationFeeStateDto>.Success(await _fees.GetStateAsync(tenantId, exam.Id, ct));
    }
}

/// <summary>
/// PUT /api/v1/examinations/{id}/fee — <c>{ productId }</c> (boş = ücret yok). Bekleyen ücret kalemi yenisiyle değişir; ücrete çevrilmiş ya da
/// ücretsiz sayılmış ücret değişmez (409). Kalem ücret değildir; hekim ücret yazmaz (ADR-012 K2), resepsiyon çevirir.
/// </summary>
public sealed record SetExaminationFeeCommand(Guid ExaminationId, Guid? ProductId)
    : IRequest<Result<ExaminationFeeStateDto>>, ITransactionalRollbackOnFailureRequest, IAuditableRequest
{
    public string AuditAction => "Examination.SetFee";
    public string? AuditTarget => $"ExaminationId={ExaminationId}";
}

public sealed class SetExaminationFeeCommandValidator : AbstractValidator<SetExaminationFeeCommand>
{
    public SetExaminationFeeCommandValidator()
    {
        RuleFor(x => x.ExaminationId).NotEmpty();
        RuleFor(x => x.ProductId).NotEqual(Guid.Empty).When(x => x.ProductId.HasValue);
    }
}

public sealed class SetExaminationFeeCommandHandler : IRequestHandler<SetExaminationFeeCommand, Result<ExaminationFeeStateDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClientContext _clientContext;
    private readonly IClinicReadScopeResolver _scope;
    private readonly IReadRepository<Examination> _examinations;
    private readonly IRepository<ChargeSuggestion> _suggestions;
    private readonly ExaminationFeeService _fees;
    private readonly TimeProvider _timeProvider;

    public SetExaminationFeeCommandHandler(
        ITenantContext tenantContext,
        IClientContext clientContext,
        IClinicReadScopeResolver scope,
        IReadRepository<Examination> examinations,
        IRepository<ChargeSuggestion> suggestions,
        ExaminationFeeService fees,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clientContext = clientContext;
        _scope = scope;
        _examinations = examinations;
        _suggestions = suggestions;
        _fees = fees;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ExaminationFeeStateDto>> Handle(SetExaminationFeeCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<ExaminationFeeStateDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        if (_clientContext.UserId is not { } userId)
            return Result<ExaminationFeeStateDto>.Failure("Auth.UserContextMissing", "Kullanıcı bağlamı bulunamadı.");

        var exam = await _examinations.FirstOrDefaultAsync(new ExaminationByIdSpec(tenantId, request.ExaminationId), ct);
        if (exam is null)
            return Result<ExaminationFeeStateDto>.Failure("Examinations.NotFound", "Muayene bulunamadı.");

        var access = await _scope.ResolveAsync(tenantId, exam.ClinicId, ct);
        if (!access.IsSuccess)
            return Result<ExaminationFeeStateDto>.Failure(access.Error);

        var changed = await _fees.ChangeAsync(exam, request.ProductId, userId, _timeProvider.GetUtcNow().UtcDateTime, ct);
        if (!changed.IsSuccess)
            return Result<ExaminationFeeStateDto>.Failure(changed.Error);

        await _suggestions.SaveChangesAsync(ct);
        return Result<ExaminationFeeStateDto>.Success(await _fees.GetStateAsync(tenantId, exam.Id, ct));
    }
}

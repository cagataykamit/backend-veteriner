using Ardalis.Specification;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Application.Products.Specs;
using Backend.Veteriner.Domain.ChargeSuggestions;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.LabResults.Catalog;

public sealed record LabTestSpeciesRangeDto(Guid SpeciesId, decimal? Low, decimal? High);

public sealed record LabTestParameterDto(string Code, string Name, string? Unit, decimal? ReferenceLow, decimal? ReferenceHigh, IReadOnlyList<LabTestSpeciesRangeDto> SpeciesRanges);

/// <param name="IsSystem">Sistem şablonu: değiştirilemez, kopyalanır.</param>
public sealed record LabTestDefinitionDto(
    Guid Id,
    string Name,
    string? Category,
    bool IsSystem,
    bool IsActive,
    Guid? ServiceProductId,
    IReadOnlyList<LabTestParameterDto> Parameters);

public sealed record LabTestTemplateLineDto(string Name, string? Unit, decimal? ReferenceLow, decimal? ReferenceHigh);

/// <summary>Sonuç formuna dolan şablon: test adı ve hastanın türüne göre satırlar.</summary>
public sealed record LabTestTemplateDto(Guid DefinitionId, string TestName, IReadOnlyList<LabTestTemplateLineDto> Lines);

/// <summary>Kiracının görebildiği tanımlar: sistem şablonları ve kendi tanımları.</summary>
public sealed class VisibleLabTestDefinitionsSpec : Specification<LabTestDefinition>
{
    public VisibleLabTestDefinitionsSpec(Guid tenantId, bool includeInactive)
    {
        Query.AsNoTracking();
        Query.Where(d => d.TenantId == null || d.TenantId == tenantId);
        if (!includeInactive)
            Query.Where(d => d.IsActive);
        Query.OrderBy(d => d.Category).ThenBy(d => d.Name);
    }
}

/// <summary>Kiracının görebildiği tek tanım (izlenen; güncelleme için).</summary>
public sealed class VisibleLabTestDefinitionByIdSpec : Specification<LabTestDefinition>
{
    public VisibleLabTestDefinitionByIdSpec(Guid tenantId, Guid id)
        => Query.Where(d => d.Id == id && (d.TenantId == null || d.TenantId == tenantId));
}

/// <summary>
/// Lab test kataloğu kuralları (ADR-056 K5) — uygulama tarafında tek yer: tanım görünürlüğü, istemin tanıma bağlanması ve ücret kalemi.
/// </summary>
public sealed class LabTestCatalogService
{
    private readonly IReadRepository<LabTestDefinition> _definitions;
    private readonly IReadRepository<Product> _products;
    private readonly IRepository<ChargeSuggestion> _suggestions;

    public LabTestCatalogService(IReadRepository<LabTestDefinition> definitions, IReadRepository<Product> products, IRepository<ChargeSuggestion> suggestions)
    {
        _definitions = definitions;
        _products = products;
        _suggestions = suggestions;
    }

    /// <summary>İstem için kullanılabilir tanım: kiracının görebildiği ve aktif.</summary>
    public async Task<Result<LabTestDefinition>> ResolveForRequestAsync(Guid tenantId, Guid definitionId, CancellationToken ct)
    {
        var definition = await _definitions.FirstOrDefaultAsync(new VisibleLabTestDefinitionByIdSpec(tenantId, definitionId), ct);
        return definition is { IsActive: true }
            ? Result<LabTestDefinition>.Success(definition)
            : Result<LabTestDefinition>.Failure("LabTestDefinitions.NotFound", "Lab testi bulunamadı ya da pasif.");
    }

    /// <summary>İstemi tanıma bağlar; tanımın ücret hizmeti fiyatlıysa istemle aynı SaveChanges'te "ücret bekliyor" kalemi ekler.</summary>
    public async Task<Result> ApplyOnCreateAsync(LabResult labResult, LabTestDefinition definition, CancellationToken ct)
    {
        labResult.LinkDefinition(definition.Id);
        if (definition.ServiceProductId is not { } serviceId)
            return Result.Success();

        var service = await _products.FirstOrDefaultAsync(new ProductByIdSpec(labResult.TenantId, serviceId), ct);
        if (service is not { Kind: ProductKind.Service, IsActive: true } || !ChargeSuggestion.IsChargeable(service))
            return Result.Success();

        var suggestion = ChargeSuggestion.ForLabResult(labResult, service, labResult.VisitId);
        if (!suggestion.IsSuccess)
            return Result.Failure(suggestion.Error);

        await _suggestions.AddAsync(suggestion.Value!, ct);
        return Result.Success();
    }

    public static LabTestDefinitionDto ToDto(LabTestDefinition d)
        => new(
            d.Id,
            d.Name,
            d.Category,
            d.IsSystem,
            d.IsActive,
            d.ServiceProductId,
            d.Parameters
                .Select(p => new LabTestParameterDto(
                    p.Code,
                    p.Name,
                    p.Unit,
                    p.ReferenceLow,
                    p.ReferenceHigh,
                    d.SpeciesRanges.Where(r => r.ParameterCode == p.Code).Select(r => new LabTestSpeciesRangeDto(r.SpeciesId, r.Low, r.High)).ToList()))
                .ToList());
}

// ---- Okuma ----

/// <summary>GET /api/v1/lab-test-definitions?includeInactive — sistem şablonları ve kiracı tanımları. <c>LabResults.Read</c>.</summary>
public sealed record GetLabTestDefinitionsQuery(bool IncludeInactive) : IRequest<Result<IReadOnlyList<LabTestDefinitionDto>>>;

public sealed class GetLabTestDefinitionsQueryHandler : IRequestHandler<GetLabTestDefinitionsQuery, Result<IReadOnlyList<LabTestDefinitionDto>>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<LabTestDefinition> _definitions;

    public GetLabTestDefinitionsQueryHandler(ITenantContext tenantContext, IReadRepository<LabTestDefinition> definitions)
    {
        _tenantContext = tenantContext;
        _definitions = definitions;
    }

    public async ValueTask<Result<IReadOnlyList<LabTestDefinitionDto>>> Handle(GetLabTestDefinitionsQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<IReadOnlyList<LabTestDefinitionDto>>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var rows = await _definitions.ListAsync(new VisibleLabTestDefinitionsSpec(tenantId, request.IncludeInactive), ct);
        return Result<IReadOnlyList<LabTestDefinitionDto>>.Success(rows.Select(LabTestCatalogService.ToDto).ToList());
    }
}

/// <summary>
/// GET /api/v1/lab-test-definitions/{id}/template?petId — sonuç formunun satırları: hastanın türüne göre referans aralığı (türe özel aralık
/// yoksa genel aralık). Kural domain'de (<see cref="LabTestDefinition.TemplateFor"/>).
/// </summary>
public sealed record GetLabTestTemplateQuery(Guid DefinitionId, Guid? PetId) : IRequest<Result<LabTestTemplateDto>>;

public sealed class GetLabTestTemplateQueryHandler : IRequestHandler<GetLabTestTemplateQuery, Result<LabTestTemplateDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<LabTestDefinition> _definitions;
    private readonly IReadRepository<Pet> _pets;

    public GetLabTestTemplateQueryHandler(ITenantContext tenantContext, IReadRepository<LabTestDefinition> definitions, IReadRepository<Pet> pets)
    {
        _tenantContext = tenantContext;
        _definitions = definitions;
        _pets = pets;
    }

    public async ValueTask<Result<LabTestTemplateDto>> Handle(GetLabTestTemplateQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
            return Result<LabTestTemplateDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");

        var definition = await _definitions.FirstOrDefaultAsync(new VisibleLabTestDefinitionByIdSpec(tenantId, request.DefinitionId), ct);
        if (definition is null)
            return Result<LabTestTemplateDto>.Failure("LabTestDefinitions.NotFound", "Lab testi bulunamadı.");

        Guid? speciesId = null;
        if (request.PetId is { } petId)
            speciesId = (await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, petId), ct))?.SpeciesId;

        var lines = definition.TemplateFor(speciesId).Select(l => new LabTestTemplateLineDto(l.Name, l.Unit, l.ReferenceLow, l.ReferenceHigh)).ToList();
        return Result<LabTestTemplateDto>.Success(new LabTestTemplateDto(definition.Id, definition.Name, lines));
    }
}

// ---- Yazma (Clinics.Update: tanımlar yönetici ayarıdır) ----

public sealed record LabTestDefinitionWriteDto(
    string? Name,
    string? Category,
    Guid? ServiceProductId,
    IReadOnlyList<LabTestParameterInput> Parameters);

/// <summary>POST /api/v1/lab-test-definitions — kiracı tanımı.</summary>
public sealed record CreateLabTestDefinitionCommand(LabTestDefinitionWriteDto Body) : IRequest<Result<LabTestDefinitionDto>>, IAuditableRequest
{
    public string AuditAction => "LabTestDefinition.Create";
    public string? AuditTarget => null;
}

/// <summary>PUT /api/v1/lab-test-definitions/{id} — kiracı tanımı (sistem şablonu 409).</summary>
public sealed record UpdateLabTestDefinitionCommand(Guid Id, LabTestDefinitionWriteDto Body, bool IsActive) : IRequest<Result<LabTestDefinitionDto>>, IAuditableRequest
{
    public string AuditAction => "LabTestDefinition.Update";
    public string? AuditTarget => $"LabTestDefinitionId={Id}";
}

/// <summary>POST /api/v1/lab-test-definitions/{id}/copy — sistem şablonundan (ya da kiracı tanımından) düzenlenebilir kopya.</summary>
public sealed record CopyLabTestDefinitionCommand(Guid Id) : IRequest<Result<LabTestDefinitionDto>>, IAuditableRequest
{
    public string AuditAction => "LabTestDefinition.Copy";
    public string? AuditTarget => $"LabTestDefinitionId={Id}";
}

public sealed class LabTestDefinitionWriteValidator : AbstractValidator<LabTestDefinitionWriteDto>
{
    public LabTestDefinitionWriteValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(LabTestDefinition.NameMaxLength);
        RuleFor(x => x.Parameters).NotEmpty();
        RuleFor(x => x.ServiceProductId).NotEqual(Guid.Empty).When(x => x.ServiceProductId.HasValue);
    }
}

public sealed class CreateLabTestDefinitionCommandValidator : AbstractValidator<CreateLabTestDefinitionCommand>
{
    public CreateLabTestDefinitionCommandValidator() => RuleFor(x => x.Body).NotNull().SetValidator(new LabTestDefinitionWriteValidator());
}

public sealed class UpdateLabTestDefinitionCommandValidator : AbstractValidator<UpdateLabTestDefinitionCommand>
{
    public UpdateLabTestDefinitionCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Body).NotNull().SetValidator(new LabTestDefinitionWriteValidator());
    }
}

public sealed class LabTestDefinitionWriteHandlers :
    IRequestHandler<CreateLabTestDefinitionCommand, Result<LabTestDefinitionDto>>,
    IRequestHandler<UpdateLabTestDefinitionCommand, Result<LabTestDefinitionDto>>,
    IRequestHandler<CopyLabTestDefinitionCommand, Result<LabTestDefinitionDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUserPermissionChecker _permissions;
    private readonly IRepository<LabTestDefinition> _definitions;
    private readonly IReadRepository<Product> _products;
    private readonly TimeProvider _timeProvider;

    public LabTestDefinitionWriteHandlers(
        ITenantContext tenantContext,
        ICurrentUserPermissionChecker permissions,
        IRepository<LabTestDefinition> definitions,
        IReadRepository<Product> products,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _permissions = permissions;
        _definitions = definitions;
        _products = products;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<LabTestDefinitionDto>> Handle(CreateLabTestDefinitionCommand request, CancellationToken ct)
    {
        if (Guard() is { } fail)
            return fail;
        var tenantId = _tenantContext.TenantId!.Value;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var created = LabTestDefinition.CreateForTenant(tenantId, request.Body.Name, request.Body.Category, request.Body.Parameters, utcNow);
        if (!created.IsSuccess)
            return Result<LabTestDefinitionDto>.Failure(created.Error);

        var service = await ApplyServiceAsync(created.Value!, request.Body.ServiceProductId, tenantId, utcNow, ct);
        if (!service.IsSuccess)
            return Result<LabTestDefinitionDto>.Failure(service.Error);

        await _definitions.AddAsync(created.Value!, ct);
        await _definitions.SaveChangesAsync(ct);
        return Result<LabTestDefinitionDto>.Success(LabTestCatalogService.ToDto(created.Value!));
    }

    public async ValueTask<Result<LabTestDefinitionDto>> Handle(UpdateLabTestDefinitionCommand request, CancellationToken ct)
    {
        if (Guard() is { } fail)
            return fail;
        var tenantId = _tenantContext.TenantId!.Value;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var definition = await _definitions.FirstOrDefaultAsync(new VisibleLabTestDefinitionByIdSpec(tenantId, request.Id), ct);
        if (definition is null)
            return Result<LabTestDefinitionDto>.Failure("LabTestDefinitions.NotFound", "Lab testi bulunamadı.");

        var updated = definition.Update(request.Body.Name, request.Body.Category, request.Body.Parameters, utcNow);
        if (!updated.IsSuccess)
            return Result<LabTestDefinitionDto>.Failure(updated.Error);

        var active = definition.SetActive(request.IsActive, utcNow);
        if (!active.IsSuccess)
            return Result<LabTestDefinitionDto>.Failure(active.Error);

        var service = await ApplyServiceAsync(definition, request.Body.ServiceProductId, tenantId, utcNow, ct);
        if (!service.IsSuccess)
            return Result<LabTestDefinitionDto>.Failure(service.Error);

        await _definitions.UpdateAsync(definition, ct);
        await _definitions.SaveChangesAsync(ct);
        return Result<LabTestDefinitionDto>.Success(LabTestCatalogService.ToDto(definition));
    }

    public async ValueTask<Result<LabTestDefinitionDto>> Handle(CopyLabTestDefinitionCommand request, CancellationToken ct)
    {
        if (Guard() is { } fail)
            return fail;
        var tenantId = _tenantContext.TenantId!.Value;

        var source = await _definitions.FirstOrDefaultAsync(new VisibleLabTestDefinitionByIdSpec(tenantId, request.Id), ct);
        if (source is null)
            return Result<LabTestDefinitionDto>.Failure("LabTestDefinitions.NotFound", "Lab testi bulunamadı.");

        var copy = source.CopyForTenant(tenantId, _timeProvider.GetUtcNow().UtcDateTime);
        if (!copy.IsSuccess)
            return Result<LabTestDefinitionDto>.Failure(copy.Error);

        await _definitions.AddAsync(copy.Value!, ct);
        await _definitions.SaveChangesAsync(ct);
        return Result<LabTestDefinitionDto>.Success(LabTestCatalogService.ToDto(copy.Value!));
    }

    private Result<LabTestDefinitionDto>? Guard()
    {
        if (_tenantContext.TenantId is null)
            return Result<LabTestDefinitionDto>.Failure("Tenants.ContextMissing", "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        return _permissions.HasPermission(PermissionCatalog.Clinics.Update)
            ? null
            : Result<LabTestDefinitionDto>.Failure("Auth.PermissionDenied", "Lab testi tanımlarını değiştirmek için Clinics.Update yetkisi gerekir.");
    }

    private async Task<Result> ApplyServiceAsync(LabTestDefinition definition, Guid? serviceProductId, Guid tenantId, DateTime utcNow, CancellationToken ct)
    {
        if (serviceProductId == definition.ServiceProductId)
            return Result.Success();

        Product? service = null;
        if (serviceProductId is { } id)
        {
            service = await _products.FirstOrDefaultAsync(new ProductByIdSpec(tenantId, id), ct);
            if (service is null)
                return Result.Failure("Products.NotFound", "Hizmet bulunamadı.");
        }

        return definition.SetService(service, utcNow);
    }
}

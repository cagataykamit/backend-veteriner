using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.LabResults;

/// <summary>
/// Lab test kataloğu tanımı (ADR-056 K5, süreç denetimi 22): test ya da panel şablonu (ör. Hemogram, Biyokimya) ve parametreleri (birim,
/// referans aralığı, türe göre aralık). <see cref="TenantId"/> boşsa sistem şablonudur ve kiracı değiştiremez; kiracı kopyalayıp kendi
/// cihazının aralıklarıyla düzenler. Kiracı tanımı bir hizmete bağlanabilir: istem fiyatlıysa "ücret bekliyor" kalemi doğar.
/// </summary>
public sealed class LabTestDefinition : AggregateRoot
{
    public const int NameMaxLength = 200;
    public const int CodeMaxLength = 50;
    public const int CategoryMaxLength = 100;
    public const int MaxParameters = 60;
    public const string ValidationCode = "LabTestDefinitions.Validation";
    public const string SystemLockedCode = "LabTestDefinitions.SystemLocked";

    public Guid Id { get; private set; } = Guid.NewGuid();

    /// <summary>Boş = sistem şablonu (bütün kiracılar görür, değiştiremez).</summary>
    public Guid? TenantId { get; private set; }

    /// <summary>Sistem şablonunun sabit kodu (seed eşlemesi); kiracı tanımında isteğe bağlı.</summary>
    public string? Code { get; private set; }

    public string Name { get; private set; } = default!;
    public string? Category { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>Kiracı tanımının ücret hizmeti (stoksuz katalog ürünü); sistem şablonunda boş.</summary>
    public Guid? ServiceProductId { get; private set; }

    /// <summary>Kopyalanan sistem şablonu (bilgi amaçlı).</summary>
    public Guid? CopiedFromId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private readonly List<LabTestParameter> _parameters = [];
    private readonly List<LabTestReferenceRange> _speciesRanges = [];

    /// <summary>Parametreler, gösterim sırasıyla.</summary>
    public IReadOnlyCollection<LabTestParameter> Parameters => _parameters.OrderBy(p => p.SortOrder).ToList().AsReadOnly();

    /// <summary>Türe özel referans aralıkları (parametre koduyla eşlenir).</summary>
    public IReadOnlyCollection<LabTestReferenceRange> SpeciesRanges => _speciesRanges.AsReadOnly();

    public bool IsSystem => TenantId is null;

    private LabTestDefinition() { }

    /// <summary>Sistem şablonu (seed).</summary>
    public static LabTestDefinition CreateSystem(string code, string name, string? category, IReadOnlyList<LabTestParameterInput> parameters, DateTime utcNow)
    {
        var definition = new LabTestDefinition { Code = code, IsActive = true, CreatedAtUtc = utcNow };
        var applied = definition.Apply(name, category, parameters);
        return applied.IsSuccess ? definition : throw new ArgumentException(applied.Error.Message);
    }

    public static Result<LabTestDefinition> CreateForTenant(Guid tenantId, string? name, string? category, IReadOnlyList<LabTestParameterInput> parameters, DateTime utcNow)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("TenantId geçersiz.", nameof(tenantId));

        var definition = new LabTestDefinition { TenantId = tenantId, IsActive = true, CreatedAtUtc = utcNow };
        var applied = definition.Apply(name, category, parameters);
        return applied.IsSuccess ? Result<LabTestDefinition>.Success(definition) : Result<LabTestDefinition>.Failure(applied.Error);
    }

    /// <summary>Sistem şablonundan kiracıya kopya: ad, kategori, parametreler ve türe göre aralıklar aynen alınır.</summary>
    public Result<LabTestDefinition> CopyForTenant(Guid tenantId, DateTime utcNow)
    {
        var copy = CreateForTenant(tenantId, Name, Category, ToInputs(), utcNow);
        if (copy.IsSuccess)
            copy.Value!.CopiedFromId = Id;
        return copy;
    }

    public Result Update(string? name, string? category, IReadOnlyList<LabTestParameterInput> parameters, DateTime utcNow)
    {
        if (IsSystem)
            return Result.Failure(SystemLockedCode, "Sistem şablonu değiştirilemez; kopyalayıp düzenleyin.");

        var applied = Apply(name, category, parameters);
        if (applied.IsSuccess)
            UpdatedAtUtc = utcNow;
        return applied;
    }

    public Result SetActive(bool isActive, DateTime utcNow)
    {
        if (IsSystem)
            return Result.Failure(SystemLockedCode, "Sistem şablonu pasifleştirilemez.");

        IsActive = isActive;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>Ücret hizmetini bağlar ya da kaldırır (yalnız kiracı tanımı; hizmet kiracının aktif hizmeti olmalı).</summary>
    public Result SetService(Product? service, DateTime utcNow)
    {
        if (IsSystem)
            return Result.Failure(SystemLockedCode, "Sistem şablonuna ücret bağlanamaz; kopyalayıp bağlayın.");
        if (service is not null && (service.TenantId != TenantId || service.Kind != ProductKind.Service || !service.IsActive))
            return Result.Failure("LabTestDefinitions.ServiceInvalid", "Ücret kiracının aktif bir hizmeti olmalıdır.");

        ServiceProductId = service?.Id;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>
    /// Sonuç satırı şablonu: her parametre için ad, birim ve referans aralığı; türe özel aralık varsa o, yoksa genel aralık (kural tek yer).
    /// </summary>
    public IReadOnlyList<LabTestTemplateLine> TemplateFor(Guid? speciesId)
        => Parameters
            .Select(p =>
            {
                var speciesRange = speciesId is { } sid ? _speciesRanges.FirstOrDefault(r => r.ParameterCode == p.Code && r.SpeciesId == sid) : null;
                return new LabTestTemplateLine(p.Name, p.Unit, speciesRange?.Low ?? p.ReferenceLow, speciesRange?.High ?? p.ReferenceHigh);
            })
            .ToList();

    private IReadOnlyList<LabTestParameterInput> ToInputs()
        => Parameters
            .Select(p => new LabTestParameterInput(
                p.Code,
                p.Name,
                p.Unit,
                p.ReferenceLow,
                p.ReferenceHigh,
                _speciesRanges.Where(r => r.ParameterCode == p.Code).Select(r => new LabTestSpeciesRangeInput(r.SpeciesId, r.Low, r.High)).ToList()))
            .ToList();

    private Result Apply(string? name, string? category, IReadOnlyList<LabTestParameterInput> parameters)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameMaxLength)
            return Result.Failure(ValidationCode, $"Test adı zorunludur (en fazla {NameMaxLength} karakter).");
        if (category?.Trim().Length > CategoryMaxLength)
            return Result.Failure(ValidationCode, $"Kategori en fazla {CategoryMaxLength} karakter olabilir.");
        if (parameters.Count == 0 || parameters.Count > MaxParameters)
            return Result.Failure(ValidationCode, $"Test 1-{MaxParameters} parametre içermelidir.");

        var built = new List<LabTestParameter>(parameters.Count);
        var ranges = new List<LabTestReferenceRange>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var input = parameters[i];
            var parameter = LabTestParameter.Create(input.Code ?? $"P{i + 1}", input.Name, input.Unit, input.ReferenceLow, input.ReferenceHigh, i);
            if (!parameter.IsSuccess)
                return Result.Failure(parameter.Error);
            built.Add(parameter.Value!);

            foreach (var range in input.SpeciesRanges ?? [])
            {
                var r = LabTestReferenceRange.Create(parameter.Value!.Code, range.SpeciesId, range.Low, range.High);
                if (!r.IsSuccess)
                    return Result.Failure(r.Error);
                ranges.Add(r.Value!);
            }
        }

        if (built.Select(p => p.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != built.Count)
            return Result.Failure(ValidationCode, "Parametre kodları test içinde benzersiz olmalıdır.");
        if (ranges.GroupBy(r => (r.ParameterCode, r.SpeciesId)).Any(g => g.Count() > 1))
            return Result.Failure(ValidationCode, "Bir parametre için aynı türe tek aralık girilebilir.");

        Name = name.Trim();
        Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
        _parameters.Clear();
        _parameters.AddRange(built);
        _speciesRanges.Clear();
        _speciesRanges.AddRange(ranges);
        return Result.Success();
    }
}

/// <summary>Test parametresi (ör. WBC): ad, birim, genel referans aralığı.</summary>
public sealed class LabTestParameter
{
    public const int NameMaxLength = 200;
    public const int UnitMaxLength = 50;

    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Unit { get; private set; }
    public decimal? ReferenceLow { get; private set; }
    public decimal? ReferenceHigh { get; private set; }
    public int SortOrder { get; private set; }

    private LabTestParameter() { }

    internal static Result<LabTestParameter> Create(string code, string? name, string? unit, decimal? low, decimal? high, int sortOrder)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length > LabTestDefinition.CodeMaxLength)
            return Result<LabTestParameter>.Failure(LabTestDefinition.ValidationCode, "Parametre kodu geçersiz.");
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameMaxLength)
            return Result<LabTestParameter>.Failure(LabTestDefinition.ValidationCode, $"Parametre adı zorunludur (en fazla {NameMaxLength} karakter).");
        if (unit?.Trim().Length > UnitMaxLength)
            return Result<LabTestParameter>.Failure(LabTestDefinition.ValidationCode, $"Birim en fazla {UnitMaxLength} karakter olabilir.");
        if (low is { } l && high is { } h && l > h)
            return Result<LabTestParameter>.Failure(LabTestDefinition.ValidationCode, $"{name.Trim()}: referans alt sınırı üst sınırdan büyük olamaz.");

        return Result<LabTestParameter>.Success(new LabTestParameter
        {
            Code = code.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            Unit = string.IsNullOrWhiteSpace(unit) ? null : unit.Trim(),
            ReferenceLow = low,
            ReferenceHigh = high,
            SortOrder = sortOrder,
        });
    }
}

/// <summary>Parametrenin türe özel referans aralığı (ör. kedi WBC 2,87–17,02).</summary>
public sealed class LabTestReferenceRange
{
    public string ParameterCode { get; private set; } = default!;
    public Guid SpeciesId { get; private set; }
    public decimal? Low { get; private set; }
    public decimal? High { get; private set; }

    private LabTestReferenceRange() { }

    internal static Result<LabTestReferenceRange> Create(string parameterCode, Guid speciesId, decimal? low, decimal? high)
    {
        if (speciesId == Guid.Empty)
            return Result<LabTestReferenceRange>.Failure(LabTestDefinition.ValidationCode, "Tür geçersiz.");
        if (low is null && high is null)
            return Result<LabTestReferenceRange>.Failure(LabTestDefinition.ValidationCode, "Türe özel aralıkta en az bir sınır girilmelidir.");
        if (low is { } l && high is { } h && l > h)
            return Result<LabTestReferenceRange>.Failure(LabTestDefinition.ValidationCode, "Türe özel aralıkta alt sınır üst sınırdan büyük olamaz.");

        return Result<LabTestReferenceRange>.Success(new LabTestReferenceRange { ParameterCode = parameterCode, SpeciesId = speciesId, Low = low, High = high });
    }
}

public sealed record LabTestSpeciesRangeInput(Guid SpeciesId, decimal? Low, decimal? High);

public sealed record LabTestParameterInput(
    string? Code,
    string? Name,
    string? Unit,
    decimal? ReferenceLow,
    decimal? ReferenceHigh,
    IReadOnlyList<LabTestSpeciesRangeInput>? SpeciesRanges = null);

/// <summary>Sonuç formuna dolan satır: ad, birim, hastanın türüne göre referans aralığı.</summary>
public sealed record LabTestTemplateLine(string Name, string? Unit, decimal? ReferenceLow, decimal? ReferenceHigh);

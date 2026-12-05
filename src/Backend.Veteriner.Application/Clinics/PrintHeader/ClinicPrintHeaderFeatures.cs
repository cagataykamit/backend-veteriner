using Backend.Veteriner.Application.AppointmentRequests.Public;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.ClinicSites;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Clinics.PrintHeader;

/// <summary>
/// Panel çıktılarının (reçete, aşı kartı, muayene özeti) başlığı: kliniğin adı ve iletişim bilgileri ile marka. Marka kliniğin yayındaki
/// sitesinin vurgu rengi ve logosudur (<see cref="OnlineBookingBrandReader"/>; tek kaynak); site yoksa ikisi de boştur ve başlıkta klinik adı
/// yazar. Klinik ayar izni (<c>Clinics.Read</c>) istemez: hekim ve sekreter de çıktı alır; kapı kliniğe erişimdir.
/// </summary>
public sealed record ClinicPrintHeaderDto(
    Guid ClinicId,
    string Name,
    string City,
    string? District,
    string? Address,
    string? Phone,
    string? Email,
    string? AccentColor,
    bool HasLogo);

public sealed record GetClinicPrintHeaderQuery(Guid ClinicId) : IRequest<Result<ClinicPrintHeaderDto>>;

/// <summary>Çıktı logosu; logo yoksa 404 <c>Clinics.PrintLogoNotFound</c>.</summary>
public sealed record GetClinicPrintLogoQuery(Guid ClinicId) : IRequest<Result<ClinicSiteImageContent>>;

public sealed class GetClinicPrintHeaderQueryHandler : IRequestHandler<GetClinicPrintHeaderQuery, Result<ClinicPrintHeaderDto>>
{
    private readonly ClinicPrintHeaderReader _reader;

    public GetClinicPrintHeaderQueryHandler(ClinicPrintHeaderReader reader) => _reader = reader;

    public async ValueTask<Result<ClinicPrintHeaderDto>> Handle(GetClinicPrintHeaderQuery request, CancellationToken ct)
    {
        var read = await _reader.ReadAsync(request.ClinicId, ct);
        if (!read.IsSuccess)
            return Result<ClinicPrintHeaderDto>.Failure(read.Error);

        var (clinic, brand) = read.Value;
        return Result<ClinicPrintHeaderDto>.Success(new ClinicPrintHeaderDto(
            clinic.Id, clinic.Name, clinic.City, clinic.District, clinic.Address, clinic.Phone, clinic.Email,
            brand.AccentColor, brand.Logo is not null));
    }
}

public sealed class GetClinicPrintLogoQueryHandler : IRequestHandler<GetClinicPrintLogoQuery, Result<ClinicSiteImageContent>>
{
    private readonly ClinicPrintHeaderReader _reader;
    private readonly ClinicSiteImageContentReader _images;

    public GetClinicPrintLogoQueryHandler(ClinicPrintHeaderReader reader, ClinicSiteImageContentReader images)
    {
        _reader = reader;
        _images = images;
    }

    public async ValueTask<Result<ClinicSiteImageContent>> Handle(GetClinicPrintLogoQuery request, CancellationToken ct)
    {
        var read = await _reader.ReadAsync(request.ClinicId, ct);
        if (!read.IsSuccess)
            return Result<ClinicSiteImageContent>.Failure(read.Error);

        return read.Value.Brand.Logo is { } logo
            ? await _images.OpenAsync(logo, ct)
            : Result<ClinicSiteImageContent>.Failure("Clinics.PrintLogoNotFound", "Kliniğin yayındaki sitesinde logo yok.");
    }
}

/// <summary>Erişim kapısı (kliniğe erişen kullanıcı), klinik kaydı ve marka; iki uç da bunu kullanır.</summary>
public sealed class ClinicPrintHeaderReader
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly OnlineBookingBrandReader _brand;

    public ClinicPrintHeaderReader(
        ITenantContext tenantContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Clinic> clinics,
        OnlineBookingBrandReader brand)
    {
        _tenantContext = tenantContext;
        _clinicScopeResolver = clinicScopeResolver;
        _clinics = clinics;
        _brand = brand;
    }

    public async Task<Result<(Clinic Clinic, OnlineBookingBrand Brand)>> ReadAsync(Guid clinicId, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<(Clinic, OnlineBookingBrand)>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var scope = await _clinicScopeResolver.ResolveAsync(tenantId, clinicId, ct);
        if (!scope.IsSuccess)
            return Result<(Clinic, OnlineBookingBrand)>.Failure(scope.Error);

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, clinicId), ct);
        if (clinic is null)
            return Result<(Clinic, OnlineBookingBrand)>.Failure("Clinics.NotFound", "Klinik bulunamadı veya kiracıya ait değil.");

        return Result<(Clinic, OnlineBookingBrand)>.Success((clinic, await _brand.ReadAsync(tenantId, clinicId, ct)));
    }
}

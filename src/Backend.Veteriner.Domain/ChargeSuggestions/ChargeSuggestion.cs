using Backend.Veteriner.Domain.Administrations;
using Backend.Veteriner.Domain.Catalog;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.LabResults;
using Backend.Veteriner.Domain.Products;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Treatments;

namespace Backend.Veteriner.Domain.ChargeSuggestions;

/// <summary>
/// "Ücret bekliyor" kalemi (ADR-018): hekimin ücretlendirilebilir işleminden (stoktan düşen uygulama veya muayenede yapılan hizmet) aynı transaction'da doğar,
/// ücret kaydı değildir. Resepsiyon ücrete çevirir veya gerekçeyle ücretsiz sayar; kaynak işlem iptal edilirse kalem düşer.
/// Durum yalnız <see cref="ChargeSuggestionStatus.Pending"/>'den bir kez değişir ve geri dönmez (ücret iptali kalemi yeniden açmaz).
/// Eşzamanlı kararları <see cref="RowVersion"/> ayırır: tek kazanan olur.
/// </summary>
public sealed class ChargeSuggestion : AggregateRoot, IClinicScoped, ITenantOwned
{
    /// <summary>Kaynak türü: stoktan düşen uygulama (aşı kaydıyla yazılanlar dahil).</summary>
    public const string AdministrationSource = "Administration";

    /// <summary>
    /// Kaynak türü: muayenede yapılan hizmet (stoksuz katalog kalemi; bugün yalnız muayene şablonu uygulamasından, ADR-020 S4).
    /// Ayrı bir işlem kaydı yoktur; kalemin kendisi hizmet kaydıdır (<see cref="SourceId"/> = <see cref="Id"/>).
    /// </summary>
    public const string ExaminationServiceSource = "ExaminationService";

    /// <summary>
    /// Kaynak türü: fiyatlı tedavi paketi (EXAM-007): muayeneye uygulanan şablonun paket fiyatı tek kalemdir; ürünü yoktur (<see cref="ProductId"/> boş).
    /// Kalemin kendisi paket kaydıdır (<see cref="SourceId"/> = <see cref="Id"/>); pakete dahil uygulamalar ona bağlanır.
    /// </summary>
    public const string ExaminationPackageSource = "ExaminationPackage";

    /// <summary>
    /// Kaynak türü: hizmet kataloğundan seçilen tedavi (ADR-056 K3, süreç denetimi 16). Tedavi iptal edilirse bekleyen kalem düşer.
    /// </summary>
    public const string TreatmentSource = "Treatment";

    /// <summary>
    /// Kaynak türü: muayene ücreti (ADR-056 K4, süreç denetimi 29). Muayeneyle aynı işlemde klinik ücret kuralından (<c>ClinicChargeSettings</c>) doğar;
    /// muayenede en çok bir bekleyen ücret kalemi olur. Ücret değiştirilince bekleyen kalem düşer ve yenisi doğar (<see cref="SourceId"/> = <see cref="Id"/>).
    /// </summary>
    public const string ExaminationFeeSource = "ExaminationFee";

    /// <summary>Kaynak türü: ücret hizmetine bağlı lab test tanımından istem (ADR-056 K5, süreç denetimi 29). İstem iptal edilince bekleyen kalem düşer.</summary>
    public const string LabResultSource = "LabResult";

    public const string PackageUnit = "Paket";

    public const int MaxSourceTypeLength = 50;
    public const int MaxUnitLength = 50;

    public const string AlreadyConvertedCode = "ChargeSuggestions.AlreadyConverted";
    public const string AlreadyWaivedCode = "ChargeSuggestions.AlreadyWaived";
    public const string SourceVoidedCode = "ChargeSuggestions.SourceAlreadyVoided";
    /// <summary>Fiyatsız kalem toplu çevrilemez; tutar tek tek girilir (ADR-056 K1).</summary>
    public const string PriceRequiredCode = "ChargeSuggestions.PriceRequired";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid PetId { get; private set; }
    public Guid? ExaminationId { get; private set; }

    /// <summary>Muayenenin kalem doğduğu andaki geliş kaydı (Bugün süzgeci); ücrete çevirmede muayenenin güncel geliş bağı kullanılır.</summary>
    public Guid? VisitId { get; private set; }

    public string SourceType { get; private set; } = default!;
    public Guid SourceId { get; private set; }
    /// <summary>Katalog ürünü; paket kaleminde (<see cref="ExaminationPackageSource"/>) boştur.</summary>
    public Guid? ProductId { get; private set; }

    /// <summary>Ücret açıklaması önerisi (ürün/hizmet adı, kalem doğduğu andaki).</summary>
    public string Description { get; private set; } = default!;

    public decimal Quantity { get; private set; }
    public string Unit { get; private set; } = default!;

    /// <summary>Kalem doğduğu andaki katalog birim fiyatı; fiyat yoksa, TRY değilse veya ücret kuralına uymuyorsa <c>null</c> (resepsiyon girer).</summary>
    public decimal? SuggestedUnitPrice { get; private set; }

    public DateTime OccurredAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    public ChargeSuggestionStatus Status { get; private set; }

    /// <summary>Ücrete çevrildiyse oluşan ücret.</summary>
    public Guid? ChargeId { get; private set; }

    /// <summary>Durumu Pending'den çıkaran karar (çevirme, ücretsiz sayma veya kaynak iptali) zamanı ve kullanıcısı.</summary>
    public DateTime? ResolvedAtUtc { get; private set; }
    public Guid? ResolvedByUserId { get; private set; }

    /// <summary>Yalnız <see cref="ChargeSuggestionStatus.Waived"/> iken dolu zorunlu gerekçe.</summary>
    public string? WaiveReason { get; private set; }

    public byte[] RowVersion { get; private set; } = default!;

    public bool IsPending => Status == ChargeSuggestionStatus.Pending;

    private ChargeSuggestion() { }

    /// <summary>Katalogda bedelsiz (fiyat 0) tanımlı ürün ücretlendirilmez, kalem doğurmaz (pilot kuralı, ADR-018).</summary>
    public static bool IsChargeable(Product product) => product.UnitPrice > 0;

    /// <summary>
    /// Uygulama kendi kalemini doğurur mu: fiyatlı ürün ve pakete dahil değil. Fiyatlı pakete dahil uygulamanın ücreti paket kalemindedir
    /// (EXAM-007; ADR-018 "fiyatlı her uygulama kalem doğurur" kuralının tek istisnası).
    /// </summary>
    public static bool IsChargeable(Administration administration, Product product)
        => !administration.IsIncludedInPackage && IsChargeable(product);

    /// <summary>Paket hizmet satırı kendi kalemini doğurur mu: paket fiyatsız ve hizmet fiyatlı (fiyatlı pakette hizmet pakete dahildir).</summary>
    public static bool IsChargeableServiceLine(ExaminationTemplate template, Product product)
        => template.PackagePrice is null && IsChargeable(product);

    /// <summary>Uygulamadan kalem üretir; fiyat ürün kataloğundan (kalem doğduğu andaki) alınır.</summary>
    public static Result<ChargeSuggestion> ForAdministration(Administration administration, Product product, Guid? visitId)
    {
        if (administration.ProductId != product.Id || administration.TenantId != product.TenantId)
            return Result<ChargeSuggestion>.Failure("ChargeSuggestions.Validation", "Uygulama ile ürün uyuşmuyor.");

        return Result<ChargeSuggestion>.Success(new ChargeSuggestion
        {
            TenantId = administration.TenantId,
            ClinicId = administration.ClinicId,
            PetId = administration.PetId,
            ExaminationId = administration.ExaminationId,
            VisitId = visitId == Guid.Empty ? null : visitId,
            SourceType = AdministrationSource,
            SourceId = administration.Id,
            ProductId = product.Id,
            Description = Truncate(product.Name, Charge.MaxDescriptionLength),
            Quantity = administration.Quantity,
            Unit = Truncate(product.Unit, MaxUnitLength),
            SuggestedUnitPrice = CatalogPrice(product),
            OccurredAtUtc = administration.AdministeredAtUtc,
            CreatedAtUtc = administration.CreatedAtUtc,
            Status = ChargeSuggestionStatus.Pending,
        });
    }

    /// <summary>
    /// Muayenede yapılan hizmetten kalem üretir (stok yok); fiyat ürün kataloğundan (kalem doğduğu andaki) alınır.
    /// Bedelsiz hizmet için çağıran <see cref="IsChargeable"/> ile kalem üretmez (uygulamayla aynı kural).
    /// </summary>
    public static Result<ChargeSuggestion> ForExaminationService(
        Examination examination, Product product, decimal quantity, DateTime nowUtc)
    {
        if (product.Kind != ProductKind.Service || examination.TenantId != product.TenantId)
            return Result<ChargeSuggestion>.Failure("ChargeSuggestions.Validation", "Hizmet kalemi yalnız kiracının hizmet ürünüyle oluşur.");

        if (quantity <= 0 || quantity > Charge.MaxQuantity || decimal.Round(quantity, Charge.QuantityDecimals) != quantity)
            return Result<ChargeSuggestion>.Failure("ChargeSuggestions.Validation", "Hizmet miktarı geçersiz.");

        var occurredAtUtc = NormalizeUtc(nowUtc);
        var suggestion = new ChargeSuggestion
        {
            TenantId = examination.TenantId,
            ClinicId = examination.ClinicId,
            PetId = examination.PetId,
            ExaminationId = examination.Id,
            VisitId = examination.VisitId,
            SourceType = ExaminationServiceSource,
            ProductId = product.Id,
            Description = Truncate(product.Name, Charge.MaxDescriptionLength),
            Quantity = quantity,
            Unit = Truncate(product.Unit, MaxUnitLength),
            SuggestedUnitPrice = CatalogPrice(product),
            OccurredAtUtc = occurredAtUtc,
            CreatedAtUtc = occurredAtUtc,
            Status = ChargeSuggestionStatus.Pending,
        };
        suggestion.SourceId = suggestion.Id;
        return Result<ChargeSuggestion>.Success(suggestion);
    }

    /// <summary>
    /// Fiyatlı paketten tek kalem üretir (miktar 1, birim "Paket", açıklama paket adı, fiyat paket fiyatı); paket fiyatsızsa hata.
    /// Paketin stoklu satırları bu kalemin kimliğiyle "pakete dahil" uygulanır, hizmet satırları ayrı kalem doğurmaz.
    /// </summary>
    public static Result<ChargeSuggestion> ForExaminationPackage(Examination examination, ExaminationTemplate template, DateTime nowUtc)
    {
        if (template.PackagePrice is not { } price)
            return Result<ChargeSuggestion>.Failure("ChargeSuggestions.Validation", "Paket fiyatı yok; satırlar kalem kalem ücretlenir.");

        var occurredAtUtc = NormalizeUtc(nowUtc);
        var suggestion = new ChargeSuggestion
        {
            TenantId = examination.TenantId,
            ClinicId = examination.ClinicId,
            PetId = examination.PetId,
            ExaminationId = examination.Id,
            VisitId = examination.VisitId,
            SourceType = ExaminationPackageSource,
            ProductId = null,
            Description = Truncate(template.Name, Charge.MaxDescriptionLength),
            Quantity = 1,
            Unit = PackageUnit,
            SuggestedUnitPrice = price,
            OccurredAtUtc = occurredAtUtc,
            CreatedAtUtc = occurredAtUtc,
            Status = ChargeSuggestionStatus.Pending,
        };
        suggestion.SourceId = suggestion.Id;
        return Result<ChargeSuggestion>.Success(suggestion);
    }

    /// <summary>Muayene ücreti kalemi (miktar 1); fiyat hizmet kataloğundan. Bedelsiz hizmet kalem doğurmaz (çağıran <see cref="IsChargeable(Product)"/> ile denetler).</summary>
    public static Result<ChargeSuggestion> ForExaminationFee(Examination examination, Product service, DateTime nowUtc)
    {
        if (service.Kind != ProductKind.Service || examination.TenantId != service.TenantId)
            return Result<ChargeSuggestion>.Failure("ChargeSuggestions.Validation", "Muayene ücreti yalnız kiracının hizmet ürünüyle oluşur.");

        var occurredAtUtc = NormalizeUtc(nowUtc);
        var suggestion = new ChargeSuggestion
        {
            TenantId = examination.TenantId,
            ClinicId = examination.ClinicId,
            PetId = examination.PetId,
            ExaminationId = examination.Id,
            VisitId = examination.VisitId,
            SourceType = ExaminationFeeSource,
            ProductId = service.Id,
            Description = Truncate(service.Name, Charge.MaxDescriptionLength),
            Quantity = 1,
            Unit = Truncate(service.Unit, MaxUnitLength),
            SuggestedUnitPrice = CatalogPrice(service),
            OccurredAtUtc = occurredAtUtc,
            CreatedAtUtc = occurredAtUtc,
            Status = ChargeSuggestionStatus.Pending,
        };
        suggestion.SourceId = suggestion.Id;
        return Result<ChargeSuggestion>.Success(suggestion);
    }

    /// <summary>Lab isteminden kalem (miktar 1); fiyat tanımın ücret hizmetinden. Bedelsiz hizmet kalem doğurmaz (çağıran denetler).</summary>
    public static Result<ChargeSuggestion> ForLabResult(LabResult labResult, Product service, Guid? visitId)
    {
        if (service.Kind != ProductKind.Service || labResult.TenantId != service.TenantId)
            return Result<ChargeSuggestion>.Failure("ChargeSuggestions.Validation", "Lab ücreti yalnız kiracının hizmet ürünüyle oluşur.");

        return Result<ChargeSuggestion>.Success(new ChargeSuggestion
        {
            TenantId = labResult.TenantId,
            ClinicId = labResult.ClinicId,
            PetId = labResult.PetId,
            ExaminationId = labResult.ExaminationId,
            VisitId = visitId == Guid.Empty ? null : visitId,
            SourceType = LabResultSource,
            SourceId = labResult.Id,
            ProductId = service.Id,
            Description = Truncate(labResult.TestName, Charge.MaxDescriptionLength),
            Quantity = 1,
            Unit = Truncate(service.Unit, MaxUnitLength),
            SuggestedUnitPrice = CatalogPrice(service),
            OccurredAtUtc = labResult.RequestedAtUtc,
            CreatedAtUtc = labResult.CreatedAtUtc,
            Status = ChargeSuggestionStatus.Pending,
        });
    }

    /// <summary>Hizmet seçilen tedaviden kalem üretir; fiyat hizmet kataloğundan (kalem doğduğu andaki). Bedelsiz hizmet kalem doğurmaz (çağıran denetler).</summary>
    public static Result<ChargeSuggestion> ForTreatment(Treatment treatment, Product service, Guid? visitId)
    {
        if (treatment.ServiceProductId != service.Id || treatment.ServiceQuantity is not { } quantity || treatment.TenantId != service.TenantId)
            return Result<ChargeSuggestion>.Failure("ChargeSuggestions.Validation", "Tedavi ile hizmet uyuşmuyor.");

        return Result<ChargeSuggestion>.Success(new ChargeSuggestion
        {
            TenantId = treatment.TenantId,
            ClinicId = treatment.ClinicId,
            PetId = treatment.PetId,
            ExaminationId = treatment.ExaminationId,
            VisitId = visitId == Guid.Empty ? null : visitId,
            SourceType = TreatmentSource,
            SourceId = treatment.Id,
            ProductId = service.Id,
            Description = Truncate(service.Name, Charge.MaxDescriptionLength),
            Quantity = quantity,
            Unit = Truncate(service.Unit, MaxUnitLength),
            SuggestedUnitPrice = CatalogPrice(service),
            OccurredAtUtc = treatment.TreatmentDateUtc,
            CreatedAtUtc = treatment.CreatedAtUtc,
            Status = ChargeSuggestionStatus.Pending,
        });
    }

    /// <summary>Kalem hâlâ karar bekliyor mu; değilse son duruma göre tek hata kodu.</summary>
    public Result EnsurePending()
        => Status switch
        {
            ChargeSuggestionStatus.Pending => Result.Success(),
            ChargeSuggestionStatus.Converted => Result.Failure(AlreadyConvertedCode, "Bu kalem zaten ücrete çevrilmiş."),
            ChargeSuggestionStatus.Waived => Result.Failure(AlreadyWaivedCode, "Bu kalem ücretsiz sayılmış."),
            _ => Result.Failure(SourceVoidedCode, "Kalemin kaynağı olan işlem iptal edilmiş."),
        };

    /// <summary>Kalemi oluşan ücrete bağlar.</summary>
    public Result MarkConverted(Guid chargeId, Guid userId, DateTime nowUtc)
    {
        var pending = EnsurePending();
        if (!pending.IsSuccess)
            return pending;

        if (chargeId == Guid.Empty || userId == Guid.Empty)
            return Result.Failure("ChargeSuggestions.Validation", "Ücret ve kullanıcı kimliği geçerli olmalıdır.");

        Status = ChargeSuggestionStatus.Converted;
        ChargeId = chargeId;
        Resolve(userId, nowUtc);
        return Result.Success();
    }

    /// <summary>Kalemi gerekçeyle ücretsiz sayar; geri alınmaz.</summary>
    public Result Waive(Guid userId, string? reason, DateTime nowUtc)
    {
        var pending = EnsurePending();
        if (!pending.IsSuccess)
            return pending;

        if (userId == Guid.Empty)
            return Result.Failure("ChargeSuggestions.Validation", "Kullanıcı geçersiz.");

        var reasonCheck = CorrectionReason.Validate(reason, "ChargeSuggestions.Validation");
        if (!reasonCheck.IsSuccess)
            return reasonCheck;

        Status = ChargeSuggestionStatus.Waived;
        WaiveReason = reason!.Trim();
        Resolve(userId, nowUtc);
        return Result.Success();
    }

    /// <summary>Kaynak işlem iptal edildi: bekleyen kalem düşer. Zaten karara bağlanmış kalem (ücret kesilmiş/ücretsiz) değişmez.</summary>
    public bool CancelForVoidedSource(Guid userId, DateTime nowUtc)
    {
        if (!IsPending)
            return false;

        Status = ChargeSuggestionStatus.Cancelled;
        Resolve(userId, nowUtc);
        return true;
    }

    private void Resolve(Guid userId, DateTime nowUtc)
    {
        ResolvedAtUtc = NormalizeUtc(nowUtc);
        ResolvedByUserId = userId;
    }

    private static decimal? CatalogPrice(Product product)
    {
        var price = product.UnitPrice;
        var usable = price > 0
            && price <= Charge.MaxUnitPrice
            && decimal.Round(price, Charge.UnitPriceDecimals) == price
            && string.Equals(product.Currency, Charge.DefaultCurrency, StringComparison.OrdinalIgnoreCase);
        return usable ? price : null;
    }

    private static string Truncate(string value, int maxLength)
    {
        var text = value.Trim();
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}

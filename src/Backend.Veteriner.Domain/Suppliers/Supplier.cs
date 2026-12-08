using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Suppliers;

/// <summary>
/// Kliniğin mal ya da hizmet aldığı firma (M5, tedarikçi cari). Kiracı genelindedir (şubeler aynı tedarikçiyi kullanır); borç ve
/// ödeme kayıtları kliniğe bağlıdır. Mal kabuldeki serbest metin firma adı (<c>StockBatchDetails.SupplierName</c>) yerinde kalır;
/// tedarikçi seçilen mal kabulde o ad tedarikçinin adıyla dolar. Silinmez; kullanılmayan tedarikçi pasife alınır.
/// </summary>
public sealed class Supplier : ITenantOwned
{
    public const int MaxNameLength = 200;
    public const int MaxPhoneLength = 30;
    public const int MaxEmailLength = 200;
    public const int MaxAddressLength = 500;
    public const int MaxNotesLength = 1000;
    public const string ValidationCode = "Suppliers.Validation";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Ad mükerrer anahtarı (<see cref="TurkishTextKey.Normalize"/>); kiracıda benzersiz.</summary>
    public string NameKey { get; private set; } = string.Empty;

    /// <summary>Vergi kimlik numarası (10 hane) ya da T.C. kimlik numarası (11 hane, şahıs firması); resmî sağlamayla doğrulanır.</summary>
    public string? TaxIdentity { get; private set; }

    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public string? Address { get; private set; }
    public string? Notes { get; private set; }
    public bool IsActive { get; private set; } = true;

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private Supplier() { }

    public static Result<Supplier> Create(
        Guid tenantId,
        string? name,
        string? taxIdentity,
        string? phone,
        string? email,
        string? address,
        string? notes,
        Guid createdByUserId,
        DateTime nowUtc)
    {
        if (tenantId == Guid.Empty)
            return Result<Supplier>.Failure(ValidationCode, "Kiracı belirlenmelidir.");
        if (createdByUserId == Guid.Empty)
            return Result<Supplier>.Failure(ValidationCode, "Kaydeden kullanıcı geçersiz.");

        var supplier = new Supplier
        {
            TenantId = tenantId,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        };
        var applied = supplier.Apply(name, taxIdentity, phone, email, address, notes);
        return applied.IsSuccess ? Result<Supplier>.Success(supplier) : Result<Supplier>.Failure(applied.Error);
    }

    /// <summary>Tüm alanlar yeniden yazılır (boş gelen alan temizlenir); geçmiş borç ve ödemeler etkilenmez.</summary>
    public Result Update(
        string? name,
        string? taxIdentity,
        string? phone,
        string? email,
        string? address,
        string? notes,
        bool isActive,
        DateTime nowUtc)
    {
        var applied = Apply(name, taxIdentity, phone, email, address, notes);
        if (!applied.IsSuccess)
            return applied;

        IsActive = isActive;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        return Result.Success();
    }

    /// <summary>Pasif tedarikçiye yeni borç ya da ödeme yazılmaz; eski kayıtlar ve ekstre açık kalır.</summary>
    public Result EnsureActive()
        => IsActive
            ? Result.Success()
            : Result.Failure("Suppliers.Inactive", "Tedarikçi pasif; önce tedarikçi kartından aktif yapın.");

    public static string? NormalizeTaxIdentity(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private Result Apply(string? name, string? taxIdentity, string? phone, string? email, string? address, string? notes)
    {
        var trimmedName = Normalize(name);
        if (trimmedName is null)
            return Invalid("Tedarikçi adı girilmelidir.");
        if (trimmedName.Length > MaxNameLength)
            return Invalid($"Tedarikçi adı en fazla {MaxNameLength} karakter olabilir.");

        var identity = NormalizeTaxIdentity(taxIdentity);
        if (identity is not null && !TurkishTaxIdentity.IsValidTaxpayerIdentity(identity))
            return Invalid("Vergi numarası 10 haneli geçerli bir VKN ya da 11 haneli geçerli bir T.C. kimlik numarası olmalıdır.");

        var trimmedPhone = Normalize(phone);
        if (trimmedPhone?.Length > MaxPhoneLength)
            return Invalid($"Telefon en fazla {MaxPhoneLength} karakter olabilir.");

        var trimmedEmail = Normalize(email)?.ToLowerInvariant();
        if (trimmedEmail?.Length > MaxEmailLength)
            return Invalid($"E-posta en fazla {MaxEmailLength} karakter olabilir.");

        var trimmedAddress = Normalize(address);
        if (trimmedAddress?.Length > MaxAddressLength)
            return Invalid($"Adres en fazla {MaxAddressLength} karakter olabilir.");

        var trimmedNotes = Normalize(notes);
        if (trimmedNotes?.Length > MaxNotesLength)
            return Invalid($"Not en fazla {MaxNotesLength} karakter olabilir.");

        Name = trimmedName;
        NameKey = TurkishTextKey.Normalize(trimmedName);
        TaxIdentity = identity;
        Phone = trimmedPhone;
        Email = trimmedEmail;
        Address = trimmedAddress;
        Notes = trimmedNotes;
        return Result.Success();
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Result Invalid(string message) => Result.Failure(ValidationCode, message);
}

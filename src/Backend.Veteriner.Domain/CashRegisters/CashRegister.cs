using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.CashRegisters;

/// <summary>
/// Klinik kasası (TIER-008; docs/CASH_REGISTERS_API_CONTRACT.md). Her klinikte silinemeyen ve pasife alınamayan tek "Ana kasa" vardır;
/// kasa belirtilmeyen nakit hareket (eski kayıtlar dahil) Ana kasanındır. Kasa silinmez; pasif kasaya yeni hareket girilmez, geçmişi kalır.
/// Banka ve POS hesapları da kasadır (M3, <see cref="CashRegisterKind"/>): kart POS'a, havale bankaya yazılır; türünün klinikteki varsayılan
/// hesabı (<see cref="IsDefault"/>) hesap seçilmeyen kart/havale işleminin hesabıdır. Nakdin varsayılanı Ana kasadır.
/// </summary>
public sealed class CashRegister : ITenantOwned, IClinicScoped
{
    public const string MainCode = "ANA";
    public const string MainName = "Ana kasa";
    public const int MaxCodeLength = 20;
    public const int MaxNameLength = 100;
    public const string ValidationCode = "CashRegisters.Validation";
    public const string InactiveCode = "CashRegisters.Inactive";
    public const string MethodMismatchCode = "CashRegisters.MethodMismatch";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }

    /// <summary>Klinikte benzersiz kısa kod (büyük harf).</summary>
    public string Code { get; private set; } = default!;

    public string Name { get; private set; } = default!;
    public bool IsMain { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>Nakit kasa, banka ya da POS hesabı; sonradan değişmez.</summary>
    public CashRegisterKind Kind { get; private set; } = CashRegisterKind.Cash;

    /// <summary>Türünün klinikteki varsayılan hesabı; yalnız aktif banka ve POS hesabında (klinikte tür başına tek).</summary>
    public bool IsDefault { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private CashRegister() { }

    public static CashRegister CreateMain(Guid tenantId, Guid clinicId, DateTime nowUtc)
    {
        if (tenantId == Guid.Empty || clinicId == Guid.Empty)
            throw new ArgumentException("Ana kasa için kiracı ve klinik zorunludur.");

        return new CashRegister
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            Code = MainCode,
            Name = MainName,
            IsMain = true,
            IsActive = true,
            Kind = CashRegisterKind.Cash,
            CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        };
    }

    public static Result<CashRegister> Create(
        Guid tenantId, Guid clinicId, string? code, string? name, DateTime nowUtc, CashRegisterKind kind = CashRegisterKind.Cash)
    {
        if (tenantId == Guid.Empty)
            return Invalid("TenantId geçersiz.");
        if (clinicId == Guid.Empty)
            return Invalid("ClinicId geçersiz.");
        if (!Enum.IsDefined(kind))
            return Invalid("Hesap türü geçersiz.");

        var register = new CashRegister
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            IsMain = false,
            IsActive = true,
            Kind = kind,
            CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        };
        var set = register.SetCodeAndName(code, name);
        return set.IsSuccess ? Result<CashRegister>.Success(register) : Result<CashRegister>.Failure(set.Error);
    }

    /// <summary>
    /// Ad, kod ve durum değişir; Ana kasa pasife alınamaz (kasa belirtilmeyen nakit hareket ona yazılır). Pasife alınan hesap varsayılan
    /// olmaktan çıkar.
    /// </summary>
    public Result Update(string? code, string? name, bool isActive, DateTime nowUtc)
    {
        if (IsMain && !isActive)
            return Result.Failure("CashRegisters.MainRegisterLocked", "Ana kasa pasife alınamaz.");

        var set = SetCodeAndName(code, name);
        if (!set.IsSuccess)
            return set;

        IsActive = isActive;
        if (!isActive)
            IsDefault = false;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        return Result.Success();
    }

    /// <summary>
    /// Banka ya da POS hesabını türünün varsayılanı yapar ya da çıkarır. Klinikteki önceki varsayılanı çağıran kaldırır (tür başına tek;
    /// benzersiz indeks de korur). Nakit kasanın varsayılanı her zaman Ana kasadır.
    /// </summary>
    public Result SetDefault(bool isDefault, DateTime nowUtc)
    {
        if (isDefault == IsDefault)
            return Result.Success();
        if (isDefault && Kind == CashRegisterKind.Cash)
            return Result.Failure(ValidationCode, "Nakit kasada varsayılan Ana kasadır; varsayılan yalnız banka ve POS hesabında seçilir.");
        if (isDefault && !IsActive)
            return Result.Failure(InactiveCode, $"\"{Name}\" pasif; varsayılan yapılamaz.");

        IsDefault = isDefault;
        UpdatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        return Result.Success();
    }

    /// <summary>Yeni nakit hareket (tahsilat, iade, giriş/çıkış, aktarım, sayım) yalnız aktif kasaya girilir.</summary>
    public Result EnsureAcceptsMovements()
        => IsActive ? Result.Success() : Result.Failure(InactiveCode, $"\"{Name}\" pasif; bu kasaya yeni hareket girilemez.");

    /// <summary>Ödeme yöntemi bu hesaba yazılabilir mi: nakit kasaya, kart POS'a, havale bankaya.</summary>
    public Result EnsureAcceptsMethod(PaymentMethod method)
        => CashRegisterKinds.For(method) == Kind
            ? Result.Success()
            : Result.Failure(MethodMismatchCode, method switch
            {
                PaymentMethod.Card => "Kart işlemi yalnız POS hesabına yazılır.",
                PaymentMethod.Transfer => "Havale işlemi yalnız banka hesabına yazılır.",
                _ => "Nakit işlem yalnız nakit kasaya yazılır.",
            });

    /// <summary>Gün sonu sayımı yalnız nakit kasada yapılır; banka ve POS hesabı sayılmaz.</summary>
    public Result EnsureCountable()
        => Kind == CashRegisterKind.Cash
            ? Result.Success()
            : Result.Failure(ValidationCode, "Sayım yalnız nakit kasada yapılır.");

    private Result SetCodeAndName(string? code, string? name)
    {
        var c = code?.Trim().ToUpperInvariant();
        var n = name?.Trim();
        if (string.IsNullOrEmpty(c) || c.Length > MaxCodeLength)
            return Result.Failure(ValidationCode, $"Kasa kodu zorunludur ve en fazla {MaxCodeLength} karakter olabilir.");
        if (string.IsNullOrEmpty(n) || n.Length > MaxNameLength)
            return Result.Failure(ValidationCode, $"Kasa adı zorunludur ve en fazla {MaxNameLength} karakter olabilir.");

        Code = c;
        Name = n;
        return Result.Success();
    }

    private static Result<CashRegister> Invalid(string message) => Result<CashRegister>.Failure(ValidationCode, message);
}

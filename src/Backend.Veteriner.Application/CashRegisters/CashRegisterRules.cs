using Ardalis.Specification;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Reports.DailyTransactions;
using Backend.Veteriner.Application.Tenants;
using Backend.Veteriner.Domain.CashRegisters;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;

namespace Backend.Veteriner.Application.CashRegisters;

/// <summary>
/// Kasanın (banka ve POS hesabı dahil, M3) bir dönemdeki hareket toplamları. Beklenen nakdin ve hesap bakiyesinin tek hesap yeri
/// (<see cref="NetAmount"/>): hesaba yazılan tahsilat neti (<see cref="CashNetAmount"/>: tahsilat − iptal − kredi iadesi; nakit kasada
/// nakit, banka ve POS'ta kart/havale; gün sonu kasa özetiyle aynı kaynak) + giriş − çıkış + gelen aktarım − giden aktarım. İptal edilen
/// kasa hareketi toplama girmez.
/// </summary>
public sealed record CashRegisterTotalsDto(
    decimal CashNetAmount,
    decimal InAmount,
    decimal OutAmount,
    decimal TransferInAmount,
    decimal TransferOutAmount)
{
    public decimal NetAmount => CashNetAmount + InAmount - OutAmount + TransferInAmount - TransferOutAmount;

    public static CashRegisterTotalsDto From(decimal cashNetAmount, IEnumerable<CashMovementAmount> movements)
    {
        var list = movements.ToList();
        decimal Sum(CashMovementKind kind) => list.Where(m => m.Kind == kind).Sum(m => m.Amount);
        return new CashRegisterTotalsDto(
            cashNetAmount,
            Sum(CashMovementKind.In),
            Sum(CashMovementKind.Out),
            Sum(CashMovementKind.TransferIn),
            Sum(CashMovementKind.TransferOut));
    }
}

public sealed record CashMovementAmount(CashMovementKind Kind, decimal Amount);

/// <summary>Çözülmüş kasa: <c>Register</c> boşsa klinikte henüz Ana kasa kaydı yoktur (yalnız kasasız nakit okunur).</summary>
public sealed record ResolvedCashRegister(CashRegister? Register, CashRegisterScope Scope)
{
    public Guid? Id => Register?.Id;
    public string Name => Register?.Name ?? CashRegister.MainName;
    public bool IsMain => Register?.IsMain ?? true;
}

public sealed class CashRegistersByClinicSpec : Specification<CashRegister>
{
    public CashRegistersByClinicSpec(Guid tenantId, Guid clinicId, bool includeInactive)
    {
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId && r.ClinicId == clinicId);
        if (!includeInactive)
            Query.Where(r => r.IsActive);
        Query.OrderByDescending(r => r.IsMain).ThenBy(r => r.Kind).ThenBy(r => r.Name);
    }
}

public sealed class CashRegistersByClinicsSpec : Specification<CashRegister>
{
    public CashRegistersByClinicsSpec(Guid tenantId, IReadOnlyCollection<Guid> clinicIds)
    {
        Query.AsNoTracking();
        Query.Where(r => r.TenantId == tenantId && clinicIds.Contains(r.ClinicId));
    }
}

/// <summary>Nakit ödemenin kasası; <c>Id</c> boşsa klinikte henüz Ana kasa kaydı yoktur.</summary>
public sealed record PaymentCashRegister(Guid? Id, string Name);

public sealed class CashRegisterByIdSpec : Specification<CashRegister>
{
    public CashRegisterByIdSpec(Guid tenantId, Guid id) => Query.Where(r => r.TenantId == tenantId && r.Id == id);
}

public sealed class MainCashRegisterSpec : Specification<CashRegister>
{
    public MainCashRegisterSpec(Guid tenantId, Guid clinicId) => Query.Where(r => r.TenantId == tenantId && r.ClinicId == clinicId && r.IsMain);
}

/// <summary>Klinikte türün varsayılan banka ya da POS hesabı (tür başına en çok bir; izlenir, varsayılan değişiminde kaldırılır).</summary>
public sealed class DefaultCashRegisterSpec : Specification<CashRegister>
{
    public DefaultCashRegisterSpec(Guid tenantId, Guid clinicId, CashRegisterKind kind)
        => Query.Where(r => r.TenantId == tenantId && r.ClinicId == clinicId && r.Kind == kind && r.IsDefault);
}

/// <summary>Kasa hareketleri: kasa boşsa klinikteki tüm kasalar; varsayılan iptal edilenler hariç.</summary>
public sealed class CashMovementsSpec : Specification<CashMovement>
{
    public CashMovementsSpec(Guid tenantId, Guid clinicId, Guid? cashRegisterId, DateOnly? from, DateOnly toInclusive, bool includeVoided)
    {
        Query.AsNoTracking();
        Query.Where(m => m.TenantId == tenantId && m.ClinicId == clinicId && m.BusinessDate <= toInclusive);
        if (from is { } f)
            Query.Where(m => m.BusinessDate >= f);
        if (cashRegisterId is { } registerId)
            Query.Where(m => m.CashRegisterId == registerId);
        if (!includeVoided)
            Query.Where(m => m.VoidedAtUtc == null);
        Query.OrderBy(m => m.BusinessDate).ThenBy(m => m.CreatedAtUtc).ThenBy(m => m.Kind).ThenBy(m => m.Id);
    }
}

/// <summary>Devreden bakiye ve gün neti için yalnız tür ve tutar (iptal edilenler hariç).</summary>
public sealed class CashMovementAmountsSpec : Specification<CashMovement, CashMovementAmount>
{
    public CashMovementAmountsSpec(Guid tenantId, Guid clinicId, Guid? cashRegisterId, DateOnly? from, DateOnly toInclusive)
    {
        Query.AsNoTracking();
        Query.Where(m => m.TenantId == tenantId && m.ClinicId == clinicId && m.BusinessDate <= toInclusive && m.VoidedAtUtc == null);
        if (from is { } f)
            Query.Where(m => m.BusinessDate >= f);
        if (cashRegisterId is { } registerId)
            Query.Where(m => m.CashRegisterId == registerId);
        Query.Select(m => new CashMovementAmount(m.Kind, m.Amount));
    }
}

/// <summary>
/// Kasa kuralları tek yerde: klinik kapsamı (gün sonu raporlarıyla aynı çözümleyici), Ana kasa, kasa seçimi ve paket kilidi.
/// Kasası boş nakit tahsilat ve iade kliniğin Ana kasasınındır (eski kayıtlar, örnek veri); okuma bu kuralla yapılır.
/// </summary>
internal static class CashRegisterRules
{
    public const string NotFoundCode = "CashRegisters.NotFound";

    public static async Task<Result<FinanceEventFilter>> ResolveClinicAsync(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver scopeResolver,
        DateOnly from,
        DateOnly to,
        Guid? clinicId,
        string module,
        CancellationToken ct)
    {
        var filter = await DailyTransactionsReportFilter.ResolveAsync(
            tenantContext, clinicContext, scopeResolver, from, to, clinicId, null, null, null, ct);
        if (!filter.IsSuccess)
            return filter;

        return filter.Value!.ClinicId is null
            ? Result<FinanceEventFilter>.Failure(
                $"{module}.ClinicScopeRequired",
                "İşlem için klinik belirlenemedi (clinicId veya aktif klinik bağlamı gerekir).")
            : filter;
    }

    /// <summary>
    /// Okuma için kasa: verilmezse Ana kasa (kaydı yoksa sanal Ana kasa). Başka klinik ya da kiracının kasası bulunmaz.
    /// </summary>
    public static async Task<Result<ResolvedCashRegister>> ResolveAsync(
        IReadRepositoryBase<CashRegister> registers, Guid tenantId, Guid clinicId, Guid? cashRegisterId, CancellationToken ct)
    {
        if (cashRegisterId is { } id)
        {
            var register = await registers.FirstOrDefaultAsync(new CashRegisterByIdSpec(tenantId, id), ct);
            return register is null || register.ClinicId != clinicId
                ? Result<ResolvedCashRegister>.Failure(NotFoundCode, "Kasa bulunamadı.")
                : Result<ResolvedCashRegister>.Success(ToResolved(register));
        }

        var main = await registers.FirstOrDefaultAsync(new MainCashRegisterSpec(tenantId, clinicId), ct);
        return Result<ResolvedCashRegister>.Success(main is null ? new ResolvedCashRegister(null, new CashRegisterScope(null, true)) : ToResolved(main));
    }

    public static ResolvedCashRegister ToResolved(CashRegister register)
        => new(register, new CashRegisterScope(register.Id, register.IsMain));

    /// <summary>
    /// Kliniğin Ana kasası; yoksa (migration sonrası açılan ve uygulama yolu dışında kurulan klinik) oluşturulur. Yeni klinikte
    /// <see cref="CashRegister.CreateMain"/> klinikle birlikte yazılır; bu yol yalnız eksik kalanı tamamlar. Eksikse klinik kilidi
    /// altında yeniden okunur: eşzamanlı iki çağrıdan ikincisi ilkinin oluşturduğu kasayı alır, benzersiz indekse çarpmaz. Çağıran
    /// komut transaction içinde olmalı.
    /// </summary>
    public static async Task<CashRegister> EnsureMainAsync(
        IRepositoryBase<CashRegister> registers, ITransactionLock locks, Guid tenantId, Guid clinicId, DateTime nowUtc, CancellationToken ct)
    {
        var main = await registers.FirstOrDefaultAsync(new MainCashRegisterSpec(tenantId, clinicId), ct);
        if (main is not null)
            return main;

        await locks.AcquireAsync($"cash-register-main:{tenantId:N}:{clinicId:N}", ct);
        main = await registers.FirstOrDefaultAsync(new MainCashRegisterSpec(tenantId, clinicId), ct);
        if (main is not null)
            return main;

        main = CashRegister.CreateMain(tenantId, clinicId, nowUtc);
        await registers.AddAsync(main, ct);
        await registers.SaveChangesAsync(ct);
        return main;
    }

    /// <summary>
    /// Tahsilat, kredi iadesi ve giderin hesabı (tek kural). Nakit: verilmezse boş kalır, okuma kuralıyla kliniğin Ana kasasıdır (eski
    /// istek bugünkü gibi çalışır, ek sorgu yok); Ana kasa dışındaki kasa kasa yönetimi paketini ister. Kart ve havale (M3): kasa yönetimi
    /// paketinde verilmezse türün varsayılan hesabı (kartta POS, havalede banka), varsayılan yoksa hesapsız; Temel'de hesapsız (bugünkü
    /// gibi), hesap verilirse 403. Verilen hesap aynı klinikte, aktif ve yönteme uygun türde olmalı.
    /// </summary>
    public static async Task<Result<Guid?>> ResolveForPaymentAsync(
        IReadRepositoryBase<CashRegister> registers,
        TenantPlanFeatureEvaluator planFeatures,
        Guid tenantId,
        Guid clinicId,
        PaymentMethod method,
        Guid? cashRegisterId,
        CancellationToken ct)
    {
        if (cashRegisterId is null)
        {
            if (method == PaymentMethod.Cash || !await planFeatures.IsAllowedAsync(tenantId, PlanFeature.CashManagement, ct))
                return Result<Guid?>.Success(null);

            var fallback = await registers.FirstOrDefaultAsync(new DefaultCashRegisterSpec(tenantId, clinicId, CashRegisterKinds.For(method)), ct);
            return Result<Guid?>.Success(fallback is { IsActive: true } ? fallback.Id : null);
        }

        var resolved = await ResolveAsync(registers, tenantId, clinicId, cashRegisterId, ct);
        if (!resolved.IsSuccess)
            return Result<Guid?>.Failure(resolved.Error);
        var register = resolved.Value!.Register!;

        var accepts = register.EnsureAcceptsMovements();
        if (!accepts.IsSuccess)
            return Result<Guid?>.Failure(accepts.Error);

        var methodFits = register.EnsureAcceptsMethod(method);
        if (!methodFits.IsSuccess)
            return Result<Guid?>.Failure(methodFits.Error);

        if (!register.IsMain)
        {
            var planAllows = await planFeatures.EnsureAllowedAsync(tenantId, PlanFeature.CashManagement, ct);
            if (!planAllows.IsSuccess)
                return Result<Guid?>.Failure(planAllows.Error);
        }

        return Result<Guid?>.Success(register.Id);
    }

    /// <summary>Devreden bakiyenin başladığı gün; öncesinde kayıt yoktur (yalnız sorgu penceresi alt sınırı).</summary>
    public static readonly DateOnly LedgerStart = new(2000, 1, 1);

    /// <summary>
    /// Hesabın dönem toplamları (<paramref name="from"/> boşsa başlangıçtan): hesaba yazılan tahsilat neti (nakit kasada nakit, banka ve
    /// POS'ta kart/havale) ve iptal edilmemiş kasa hareketleri. <paramref name="register"/> boşsa klinikteki tüm hesaplar (aktarımlar
    /// birbirini götürür; hesapsız kart/havale girmez). Sanal Ana kasada (klinikte kasa kaydı yok) hareket de yoktur.
    /// </summary>
    public static async Task<CashRegisterTotalsDto> LoadTotalsAsync(
        ICashEventsReader cashEvents,
        IReadRepositoryBase<CashMovement> movements,
        Guid tenantId,
        Guid clinicId,
        ResolvedCashRegister? register,
        DateOnly? from,
        DateOnly to,
        CancellationToken ct)
    {
        var filter = DailyTransactionsReportFilter.ForScope(tenantId, clinicId, null, from ?? LedgerStart, to) with
        {
            CashRegister = register?.Scope ?? CashRegisterScope.AllAccounts,
        };

        var cash = await cashEvents.SumAsync(filter, ct);
        var amounts = await movements.ListAsync(new CashMovementAmountsSpec(tenantId, clinicId, register?.Id, from, to), ct);
        return CashRegisterTotalsDto.From(cash.NetAmount, amounts);
    }

    /// <summary>
    /// Ödemelerin hesabı (ödeme kimliğine göre): kayıtlı hesap; nakitte boşsa kliniğin Ana kasası. Hesapsız kart/havale yer almaz.
    /// Tek toplu sorgu.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, PaymentCashRegister>> LoadForPaymentsAsync(
        IReadRepositoryBase<CashRegister> registers,
        Guid tenantId,
        IEnumerable<(Guid Id, Guid ClinicId, PaymentMethod Method, Guid? CashRegisterId)> payments,
        CancellationToken ct)
    {
        var tracked = payments.Where(p => p.Method == PaymentMethod.Cash || p.CashRegisterId is not null).ToList();
        if (tracked.Count == 0)
            return new Dictionary<Guid, PaymentCashRegister>();

        var clinicRegisters = await registers.ListAsync(
            new CashRegistersByClinicsSpec(tenantId, tracked.Select(p => p.ClinicId).Distinct().ToArray()), ct);
        var byId = clinicRegisters.ToDictionary(r => r.Id);
        var mainByClinic = clinicRegisters.Where(r => r.IsMain).ToDictionary(r => r.ClinicId);

        var result = new Dictionary<Guid, PaymentCashRegister>();
        foreach (var p in tracked.DistinctBy(p => p.Id))
        {
            if (p.CashRegisterId is { } id && byId.TryGetValue(id, out var register))
                result[p.Id] = new PaymentCashRegister(register.Id, register.Name);
            else if (p.Method == PaymentMethod.Cash)
                result[p.Id] = mainByClinic.TryGetValue(p.ClinicId, out var main)
                    ? new PaymentCashRegister(main.Id, main.Name)
                    : new PaymentCashRegister(null, CashRegister.MainName);
        }

        return result;
    }

    public static Error MovementNotFound() => new("CashMovements.NotFound", "Kasa hareketi bulunamadı.");
}

using Backend.Veteriner.Domain.Administrations;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Hospitalizations;

/// <summary>
/// Yatıştaki ilaç ya da tedavi talimatı (süreç denetimi bulgu 38): ilk dozdan itibaren her <see cref="IntervalHours"/> saatte bir doz.
/// Planlı dozlar saklanmaz, talimattan hesaplanır (<see cref="ScheduledBetween"/>); yalnız uygulanan ya da atlanan doz
/// <see cref="HospitalizationMedicationDose"/> olarak yazılır. Stoklu ürünlü talimatın dozu mevcut uygulama kaydıyla (stok düşümü ve
/// ücret bekleyen aynı kuralla) uygulanır; ürünsüz talimat (ör. sıvı tedavisi, pansuman) yalnız doz kaydıdır.
/// </summary>
public sealed class HospitalizationMedicationOrder : ITenantOwned, IClinicScoped
{
    public const int NameMaxLength = 200;
    public const int DoseTextMaxLength = 100;
    public const int NotesMaxLength = 1000;
    public const int StopReasonMaxLength = 500;
    public const int MinIntervalHours = 1;
    public const int MaxIntervalHours = 168;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public Guid HospitalizationId { get; private set; }
    public Guid PetId { get; private set; }

    /// <summary>Stoklu ürün; doluysa doz uygulama kaydıyla stoktan düşer.</summary>
    public Guid? ProductId { get; private set; }

    /// <summary>Çizelgede görünen ad (ürün adı ya da serbest metin).</summary>
    public string Name { get; private set; } = default!;

    /// <summary>Ürünlü talimatta doz başına stok miktarı (ürünün biriminde); ürünsüzde boş.</summary>
    public decimal? DoseQuantity { get; private set; }

    /// <summary>Hekimin yazdığı doz metni (ör. "5 mg/kg", "250 ml").</summary>
    public string? DoseText { get; private set; }

    public AdministrationRoute? Route { get; private set; }
    public int IntervalHours { get; private set; }
    public DateTime FirstDoseAtUtc { get; private set; }

    /// <summary>Son doz zamanı (dahil); boşsa durdurulana ya da taburcuya kadar.</summary>
    public DateTime? EndsAtUtc { get; private set; }

    public string? Notes { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime? StoppedAtUtc { get; private set; }
    public Guid? StoppedByUserId { get; private set; }
    public string? StopReason { get; private set; }

    public bool IsStopped => StoppedAtUtc.HasValue;

    private HospitalizationMedicationOrder() { }

    public static Result<HospitalizationMedicationOrder> Create(
        Hospitalization hospitalization,
        Guid? productId,
        string? name,
        decimal? doseQuantity,
        string? doseText,
        AdministrationRoute? route,
        int intervalHours,
        DateTime firstDoseAtUtc,
        DateTime? endsAtUtc,
        string? notes,
        Guid userId,
        DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(hospitalization);
        if (!hospitalization.IsActive)
            return Invalid("Hospitalizations.NotActive", "Taburcu edilmiş ya da iptal edilmiş yatışa talimat eklenemez.");

        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName) || trimmedName.Length > NameMaxLength)
            return Invalid($"Talimat adı 1-{NameMaxLength} karakter olmalıdır.");
        if (productId is not null && doseQuantity is not > 0)
            return Invalid("Ürünlü talimatta doz başına miktar sıfırdan büyük olmalıdır.");
        if (productId is null && doseQuantity is not null)
            return Invalid("Doz miktarı yalnız ürünlü talimatta girilir; ürünsüzde doz metnini kullanın.");
        if (doseText?.Trim() is { Length: > DoseTextMaxLength })
            return Invalid($"Doz metni en çok {DoseTextMaxLength} karakter olabilir.");
        if (notes?.Trim() is { Length: > NotesMaxLength })
            return Invalid($"Not en çok {NotesMaxLength} karakter olabilir.");
        if (route is { } r && !Enum.IsDefined(r))
            return Invalid("Uygulama yolu geçersiz.");
        if (intervalHours < MinIntervalHours || intervalHours > MaxIntervalHours)
            return Invalid($"Doz aralığı {MinIntervalHours}-{MaxIntervalHours} saat olmalıdır.");

        var first = Utc(firstDoseAtUtc);
        if (first < hospitalization.AdmittedAtUtc)
            return Invalid("İlk doz yatıştan önce olamaz.");
        var ends = endsAtUtc is { } e ? Utc(e) : (DateTime?)null;
        if (ends is { } end && end < first)
            return Invalid("Bitiş zamanı ilk dozdan önce olamaz.");

        return Result<HospitalizationMedicationOrder>.Success(new HospitalizationMedicationOrder
        {
            TenantId = hospitalization.TenantId,
            ClinicId = hospitalization.ClinicId,
            HospitalizationId = hospitalization.Id,
            PetId = hospitalization.PetId,
            ProductId = productId,
            Name = trimmedName,
            DoseQuantity = doseQuantity,
            DoseText = string.IsNullOrWhiteSpace(doseText) ? null : doseText.Trim(),
            Route = route,
            IntervalHours = intervalHours,
            FirstDoseAtUtc = first,
            EndsAtUtc = ends,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            CreatedAtUtc = Utc(utcNow),
            CreatedByUserId = userId,
        });
    }

    /// <summary>Talimatı durdurur; durdurma anından sonraki planlı dozlar çizelgeden kalkar, kayıtlı dozlar korunur.</summary>
    public Result Stop(string? reason, Guid userId, DateTime utcNow)
    {
        if (IsStopped)
            return Result.Failure("Hospitalizations.MedicationOrderStopped", "Talimat zaten durdurulmuş.");
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > StopReasonMaxLength)
            return Result.Failure("Hospitalizations.Validation", $"Durdurma gerekçesi 1-{StopReasonMaxLength} karakter olmalıdır.");

        StoppedAtUtc = Utc(utcNow);
        StoppedByUserId = userId;
        StopReason = text;
        return Result.Success();
    }

    /// <summary>
    /// Planlı doz anları (tek kural): ilk dozdan aralık adımlarıyla, <paramref name="fromUtc"/> dahil <paramref name="toUtc"/> hariç;
    /// bitiş, durdurma ve <paramref name="hospitalizationEndUtc"/> (taburcu/iptal) sonrası doz yoktur.
    /// </summary>
    public IEnumerable<DateTime> ScheduledBetween(DateTime fromUtc, DateTime toUtc, DateTime? hospitalizationEndUtc)
    {
        var limit = new[] { EndsAtUtc, StoppedAtUtc, hospitalizationEndUtc }.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(DateTime.MaxValue).Min();
        var step = TimeSpan.FromHours(IntervalHours);
        var start = fromUtc <= FirstDoseAtUtc
            ? FirstDoseAtUtc
            : FirstDoseAtUtc + TimeSpan.FromTicks((long)Math.Ceiling((fromUtc - FirstDoseAtUtc).Ticks / (double)step.Ticks) * step.Ticks);
        for (var at = start; at < toUtc && at <= limit; at += step)
            yield return at;
    }

    /// <summary>Verilen an bu talimatın planlı dozu mu (doz kaydı yalnız planlı ana yazılır).</summary>
    public bool IsScheduledAt(DateTime atUtc, DateTime? hospitalizationEndUtc)
    {
        var at = Utc(atUtc);
        return ScheduledBetween(at, at.AddTicks(1), hospitalizationEndUtc).Any();
    }

    private static Result<HospitalizationMedicationOrder> Invalid(string message) => Invalid("Hospitalizations.Validation", message);

    private static Result<HospitalizationMedicationOrder> Invalid(string code, string message)
        => Result<HospitalizationMedicationOrder>.Failure(code, message);

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}

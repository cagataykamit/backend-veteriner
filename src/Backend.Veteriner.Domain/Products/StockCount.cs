using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.Products;

public enum StockCountStatus
{
    Draft = 0,
    Completed = 1,
    Cancelled = 2,
}

/// <summary>
/// Stok sayım oturumu (ADR-055 K7, süreç denetimi 45). Başlarken her ürünün parti ve partisiz bakiyesi beklenen miktar olarak saklanır;
/// personel sayılanı girer. Tamamlanınca her satırın farkı (<c>sayılan − beklenen</c>) o andaki bakiyeye bir düzeltme hareketiyle uygulanır;
/// sayım sırasında olan uygulama ve girişler böylece kaybolmaz. Sayımda bulunan, sistemde olmayan parti yeni parti olarak girilir.
/// Tüm satırları sayılan ürünün "sayım gerekli" işareti (ADR-055 K6) kalkar. Klinikte aynı anda tek taslak sayım olur.
/// </summary>
public sealed class StockCount : AggregateRoot, ITenantOwned, IClinicScoped
{
    public const int MaxLines = 2000;
    public const int MaxNoteLength = 500;
    public const string ValidationCode = "StockCounts.Validation";
    public const string NotDraftCode = "StockCounts.NotDraft";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }
    public Guid ClinicId { get; private set; }
    public StockCountStatus Status { get; private set; }
    public string? Note { get; private set; }

    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public Guid? CompletedByUserId { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public Guid? CancelledByUserId { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public string? CancelReason { get; private set; }

    public byte[] RowVersion { get; private set; } = default!;

    private readonly List<StockCountLine> _lines = [];
    public IReadOnlyList<StockCountLine> Lines => _lines.AsReadOnly();

    private StockCount() { }

    public static Result<StockCount> Start(
        Guid tenantId,
        Guid clinicId,
        string? note,
        IReadOnlyList<StockCountExpectation> expectations,
        Guid userId,
        DateTime utcNow)
    {
        if (tenantId == Guid.Empty || clinicId == Guid.Empty)
            throw new ArgumentException("Kiracı ve klinik zorunludur.");
        if (expectations.Count == 0)
            return Result<StockCount>.Failure(ValidationCode, "Sayılacak ürün yok.");
        if (expectations.Count > MaxLines)
            return Result<StockCount>.Failure(ValidationCode, $"Bir sayımda en çok {MaxLines} satır olabilir; kategoriye göre bölün.");
        if (note?.Trim().Length > MaxNoteLength)
            return Result<StockCount>.Failure(ValidationCode, $"Not en fazla {MaxNoteLength} karakter olabilir.");

        var count = new StockCount
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            Status = StockCountStatus.Draft,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            CreatedByUserId = userId,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
        };
        count._lines.AddRange(expectations.Select(e => StockCountLine.Expected(e)));
        return Result<StockCount>.Success(count);
    }

    /// <summary>Sayılan miktarları yazar; <c>null</c> satırı sayılmamışa döndürür. Kısmi kayıt serbesttir.</summary>
    public Result Record(IReadOnlyList<StockCountEntry> entries, Guid userId, DateTime utcNow)
    {
        if (Status != StockCountStatus.Draft)
            return NotDraft();

        foreach (var entry in entries)
        {
            var line = _lines.FirstOrDefault(l => l.Id == entry.LineId);
            if (line is null)
                return Result.Failure(ValidationCode, "Sayım satırı bulunamadı.");
            var recorded = line.Record(entry.CountedQuantity, userId, utcNow);
            if (!recorded.IsSuccess)
                return recorded;
        }

        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>Sistemde olmayan, sayımda bulunan parti (lot zorunlu). Ürün sayımın kapsamında olmalıdır.</summary>
    public Result<StockCountLine> AddFoundBatch(Guid productId, string? lotNumber, DateOnly? expiryDate, decimal countedQuantity, Guid userId, DateTime utcNow)
    {
        if (Status != StockCountStatus.Draft)
            return Result<StockCountLine>.Failure(NotDraft().Error);
        if (_lines.All(l => l.ProductId != productId))
            return Result<StockCountLine>.Failure(ValidationCode, "Ürün bu sayımın kapsamında değil.");
        if (string.IsNullOrWhiteSpace(lotNumber) || lotNumber.Trim().Length > StockBatch.MaxLotNumberLength)
            return Result<StockCountLine>.Failure(ValidationCode, $"Bulunan parti için seri/lot no zorunludur (en fazla {StockBatch.MaxLotNumberLength} karakter).");
        if (countedQuantity <= 0)
            return Result<StockCountLine>.Failure(ValidationCode, "Bulunan partinin sayılan miktarı sıfırdan büyük olmalıdır.");

        var lot = lotNumber.Trim();
        if (_lines.Any(l => l.ProductId == productId && string.Equals(l.LotNumber, lot, StringComparison.OrdinalIgnoreCase)))
            return Result<StockCountLine>.Failure(ValidationCode, "Bu seri/lot no sayımda zaten var; o satıra yazın.");

        var line = StockCountLine.FoundBatch(productId, lot, expiryDate, countedQuantity, userId, utcNow);
        _lines.Add(line);
        UpdatedAtUtc = utcNow;
        return Result<StockCountLine>.Success(line);
    }

    /// <summary>Bulunan parti satırını kaldırır (yalnız taslakta, yalnız sayımda eklenmiş satır).</summary>
    public Result RemoveFoundBatch(Guid lineId, DateTime utcNow)
    {
        if (Status != StockCountStatus.Draft)
            return NotDraft();
        var line = _lines.FirstOrDefault(l => l.Id == lineId);
        if (line is null || !line.IsFoundBatch)
            return Result.Failure(ValidationCode, "Yalnız sayımda eklenen parti satırı kaldırılabilir.");

        _lines.Remove(line);
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>Tamamlanabilir mi: taslak ve en az bir satır sayılmış.</summary>
    public Result EnsureCanComplete()
    {
        if (Status != StockCountStatus.Draft)
            return NotDraft();
        return _lines.Any(l => l.IsCounted)
            ? Result.Success()
            : Result.Failure(ValidationCode, "Tamamlamak için en az bir satır sayılmalıdır.");
    }

    /// <summary>Farklar uygulandıktan sonra çağrılır; sayılmamış satırlar değişmeden kalır.</summary>
    public Result Complete(Guid userId, DateTime utcNow)
    {
        var can = EnsureCanComplete();
        if (!can.IsSuccess)
            return can;

        Status = StockCountStatus.Completed;
        CompletedByUserId = userId;
        CompletedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public Result Cancel(string? reason, Guid userId, DateTime utcNow)
    {
        if (Status != StockCountStatus.Draft)
            return NotDraft();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length is < 3 or > MaxNoteLength)
            return Result.Failure(ValidationCode, $"İptal gerekçesi 3-{MaxNoteLength} karakter olmalıdır.");

        Status = StockCountStatus.Cancelled;
        CancelledByUserId = userId;
        CancelledAtUtc = utcNow;
        CancelReason = reason.Trim();
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    /// <summary>Tüm satırları sayılmış ürünler: "sayım gerekli" işaretleri bunlarda kalkar.</summary>
    public IReadOnlyList<Guid> FullyCountedProductIds()
        => _lines.GroupBy(l => l.ProductId).Where(g => g.All(l => l.IsCounted)).Select(g => g.Key).ToList();

    public void SetExpectedRowVersion(byte[] expectedRowVersion)
    {
        if (expectedRowVersion is null || expectedRowVersion.Length == 0)
            throw new ArgumentException("RowVersion geçersiz.", nameof(expectedRowVersion));

        RowVersion = expectedRowVersion;
    }

    private static Result NotDraft()
        => Result.Failure(NotDraftCode, "Sayım tamamlanmış ya da iptal edilmiş; değiştirilemez.");
}

/// <summary>
/// Sayım satırı: bir parti (<see cref="BatchId"/>), partisiz bakiye (<see cref="BatchId"/> ve <see cref="IsFoundBatch"/> yok) ya da sayımda
/// bulunan yeni parti. Beklenen miktar başlangıçtaki bakiyedir (partisiz bakiye eksi olabilir).
/// </summary>
public sealed class StockCountLine
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid ProductId { get; private set; }
    public Guid? BatchId { get; private set; }
    public string? LotNumber { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public bool IsFoundBatch { get; private set; }
    public decimal ExpectedQuantity { get; private set; }
    public decimal? CountedQuantity { get; private set; }
    public Guid? CountedByUserId { get; private set; }
    public DateTime? CountedAtUtc { get; private set; }

    /// <summary>Tamamlamada yazılan düzeltme (ya da bulunan parti girişi) hareketi; fark yoksa boş.</summary>
    public Guid? AppliedMovementId { get; private set; }

    public bool IsCounted => CountedQuantity.HasValue;
    public decimal? Difference => CountedQuantity - ExpectedQuantity;
    public bool IsUnbatched => BatchId is null && !IsFoundBatch;

    private StockCountLine() { }

    internal static StockCountLine Expected(StockCountExpectation e) => new()
    {
        ProductId = e.ProductId,
        BatchId = e.BatchId,
        LotNumber = e.LotNumber,
        ExpiryDate = e.ExpiryDate,
        ExpectedQuantity = e.ExpectedQuantity,
    };

    internal static StockCountLine FoundBatch(Guid productId, string lotNumber, DateOnly? expiryDate, decimal counted, Guid userId, DateTime utcNow) => new()
    {
        ProductId = productId,
        LotNumber = lotNumber,
        ExpiryDate = expiryDate,
        IsFoundBatch = true,
        ExpectedQuantity = 0,
        CountedQuantity = counted,
        CountedByUserId = userId,
        CountedAtUtc = utcNow,
    };

    internal Result Record(decimal? counted, Guid userId, DateTime utcNow)
    {
        if (counted is < 0 or > StockMovement.MaxQuantity)
            return Result.Failure(StockCount.ValidationCode, "Sayılan miktar 0 ile en fazla 1.000.000 arasında olmalıdır.");
        if (IsFoundBatch && counted is null or 0m)
            return Result.Failure(StockCount.ValidationCode, "Bulunan parti satırı boş bırakılamaz; gerekmiyorsa satırı kaldırın.");

        CountedQuantity = counted;
        CountedByUserId = counted.HasValue ? userId : null;
        CountedAtUtc = counted.HasValue ? utcNow : null;
        return Result.Success();
    }

    /// <summary>Tamamlamada farkı uygulayan hareket bağlanır.</summary>
    public void MarkApplied(Guid movementId) => AppliedMovementId = movementId;
}

/// <summary>Sayım başlarken bir satırın beklenen bakiyesi.</summary>
public sealed record StockCountExpectation(Guid ProductId, Guid? BatchId, string? LotNumber, DateOnly? ExpiryDate, decimal ExpectedQuantity);

/// <summary>Sayılan miktar girişi; <c>null</c> = sayılmadı.</summary>
public sealed record StockCountEntry(Guid LineId, decimal? CountedQuantity);

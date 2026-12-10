using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Domain.CardDocuments;

/// <summary>
/// Hasta ya da müşteri kartına eklenen belge (P4-2; CARD_DOCUMENTS_API_CONTRACT.md): tahlil PDF'i, fotoğraf, imzalı onam formu,
/// eski programdan gelen kayıt. İçerik tek bir <see cref="Files.StoredFile"/>'dır (sahip türü <c>CardDocument</c>); ad, boyut ve
/// içerik türü dosyadadır, burada yalnız kartla bağı, tür ve açıklama durur. Belge yükleyen klinikte açılır; silme yumuşaktır.
/// </summary>
public sealed class CardDocument : ITenantOwned, IClinicScoped
{
    public const int MaxDescriptionLength = 500;
    public const string ValidationCode = "CardDocuments.Validation";

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid TenantId { get; private set; }

    /// <summary>Belgenin eklendiği klinik (okuma kapsamı); hasta ve müşteri kiracı genelidir, belge klinik kaydıdır.</summary>
    public Guid ClinicId { get; private set; }

    public CardDocumentSubject Subject { get; private set; }

    /// <summary>Hasta (<see cref="CardDocumentSubject.Pet"/>) ya da müşteri (<see cref="CardDocumentSubject.Client"/>) kimliği.</summary>
    public Guid SubjectId { get; private set; }

    public CardDocumentCategory Category { get; private set; }
    public string? Description { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    public Guid? DeletedByUserId { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    private CardDocument() { }

    public static Result<CardDocument> Create(
        Guid tenantId,
        Guid clinicId,
        CardDocumentSubject subject,
        Guid subjectId,
        CardDocumentCategory category,
        string? description,
        Guid createdByUserId,
        DateTime nowUtc)
    {
        if (tenantId == Guid.Empty || clinicId == Guid.Empty)
            return Invalid("Kiracı ve klinik belirlenmelidir.");
        if (!Enum.IsDefined(subject) || subjectId == Guid.Empty)
            return Invalid("Belgenin ekleneceği kart geçersiz.");
        if (!Enum.IsDefined(category))
            return Invalid("Belge türü geçersiz.");
        if (createdByUserId == Guid.Empty)
            return Invalid("Yükleyen kullanıcı geçersiz.");

        var text = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (text?.Length > MaxDescriptionLength)
            return Invalid($"Açıklama en fazla {MaxDescriptionLength} karakter olabilir.");

        return Result<CardDocument>.Success(new CardDocument
        {
            TenantId = tenantId,
            ClinicId = clinicId,
            Subject = subject,
            SubjectId = subjectId,
            Category = category,
            Description = text,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
        });
    }

    /// <summary>Yumuşak silme: belge listeden kalkar, dosyasının erişimi ayrıca kapatılır. Tekrar çağrı etkisizdir.</summary>
    public void Delete(Guid deletedByUserId, DateTime nowUtc)
    {
        if (IsDeleted)
            return;

        DeletedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        DeletedByUserId = deletedByUserId;
    }

    private static Result<CardDocument> Invalid(string message) => Result<CardDocument>.Failure(ValidationCode, message);
}

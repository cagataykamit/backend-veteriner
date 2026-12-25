namespace Backend.Veteriner.Domain.Files;

/// <summary>Dosyanın bağlı olduğu kayıt türü; erişim her zaman sahip kaydın izni ve klinik kapsamıyla denetlenir.</summary>
public enum StoredFileOwnerType
{
    ImagingRecord = 1,
    LabResult = 2,
    Expense = 3,

    /// <summary>Hasta ya da müşteri kartı belgesi (P4-2); belge başına tek dosya.</summary>
    CardDocument = 4,

    /// <summary>Klinik–hasta sahibi mesajının eki (ADR-060); sahibi mesaj kaydıdır.</summary>
    ConversationMessage = 5
}

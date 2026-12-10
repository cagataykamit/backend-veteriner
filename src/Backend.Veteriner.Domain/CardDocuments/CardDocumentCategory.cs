namespace Backend.Veteriner.Domain.CardDocuments;

/// <summary>Belge türü; listede filtre ve rozet olarak görünür. Sayısal değerler kalıcıdır, yeni tür <see cref="Other"/>'dan önce eklenir.</summary>
public enum CardDocumentCategory
{
    /// <summary>Tahlil sonucu (dış laboratuvar PDF'i vb.).</summary>
    LabResult = 1,

    /// <summary>Fotoğraf (yara takibi, öncesi/sonrası).</summary>
    Photo = 2,

    /// <summary>Onam ya da izin formu (imzalı tarama).</summary>
    Consent = 3,

    /// <summary>Eski programdan ya da başka klinikten gelen kayıt.</summary>
    PreviousRecord = 4,

    /// <summary>Rapor ya da sevk yazısı.</summary>
    Report = 5,

    Other = 99
}

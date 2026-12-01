namespace Backend.Veteriner.Domain.Clients;

/// <summary>WhatsApp'tan hatırlatma izninin son değişikliğinin kaynağı (ADR-057 K7). Sayısal değerler stabildir.</summary>
public enum WhatsAppConsentSource
{
    /// <summary>Personel müşteri kaydında ya da kartında işaretledi.</summary>
    Staff = 0,

    /// <summary>Klinik müşteri listesinde toplu işaretledi; izin alındığını beyan etti.</summary>
    BulkDeclaration = 1,

    /// <summary>Hasta sahibi portal tercihlerinden.</summary>
    Portal = 2,

    /// <summary>Hasta sahibi WhatsApp yanıtıyla ("İPTAL", "DUR") kapattı.</summary>
    Reply = 3,
}

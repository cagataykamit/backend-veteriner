namespace Backend.Veteriner.Domain.Messaging;

/// <summary>Konuşmanın durumu. Sayısal değerler stabildir (açık konuşma tekilliği bu değerle süzülür).</summary>
public enum ConversationStatus
{
    Open = 0,
    Closed = 1,
}

/// <summary>Sıradaki adımı atacak taraf.</summary>
public enum ConversationTurn
{
    Clinic = 0,
    Owner = 1,
}

/// <summary>Zaman çizgisi kaydının türü. Sayısal değerler stabildir.</summary>
public enum ConversationEntryKind
{
    OwnerMessage = 1,
    ClinicMessage = 2,

    /// <summary>Klinik kapalıyken gelen mesajdan sonra hasta sahibine gösterilen açılış notu.</summary>
    AfterHoursNotice = 3,

    /// <summary>Üstlenme (hedef yok) ya da devir (hedef kullanıcı).</summary>
    Assigned = 4,

    Closed = 5,
    Reopened = 6,
    PetLinked = 7,
    AppointmentCreated = 8,
    FollowUpCreated = 9,
}

namespace Backend.Veteriner.Domain.Appointments;

/// <summary>
/// Yetkili kullanıcının gerekçeyle aştığı planlama kuralları (süreç denetimi bulgu 5 ve 52): acil ya da çift randevu, mesai dışı,
/// kapalı gün. Hayvan çakışması, oda/cihaz kapasitesi ve slot hizası aşılamaz. Sayısal değerler stabildir.
/// </summary>
[Flags]
public enum AppointmentRuleOverrides
{
    None = 0,
    ClinicTimeConflict = 1,
    VeterinarianTimeConflict = 2,
    OutsideWorkingHours = 4,
    ClinicClosed = 8,
    BreakTimeConflict = 16,
}

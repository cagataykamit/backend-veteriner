namespace Backend.Veteriner.Domain.Charges;

/// <summary>Ücret oluşturulurken verilen vade (M7) ve sınır denetimi için İstanbul takvimine göre bugün.</summary>
public readonly record struct ChargeDueDate(DateOnly Date, DateOnly Today);

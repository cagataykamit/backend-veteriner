namespace Backend.Veteriner.Domain.Shared;

/// <summary>
/// KVKK anonimleştirmesinde zorunlu alanlara yazılan sabit, kimliksiz değerler (ADR-055 K2). Tek yer: müşteri, hasta ve
/// kopyaların (davet, randevu talebi, hatırlatma günlüğü) anonimleştirmesi bunları kullanır.
/// </summary>
public static class AnonymizedValues
{
    public const string ClientFullName = "Anonim müşteri";
    public const string PetName = "Anonim hasta";

    /// <summary>Zorunlu e-posta alanları için; <c>.invalid</c> alan adı hiçbir zaman teslim edilemez (RFC 2606).</summary>
    public const string Email = "anonim@anonim.invalid";
}

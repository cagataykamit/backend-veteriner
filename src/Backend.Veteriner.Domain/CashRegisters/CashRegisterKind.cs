using Backend.Veteriner.Domain.Payments;

namespace Backend.Veteriner.Domain.CashRegisters;

/// <summary>
/// Hesap türü (M3): nakit kasa, banka hesabı ya da POS hesabı. Her yöntem tek türe yazılır: nakit kasaya, kart POS'a, havale bankaya
/// (<see cref="CashRegisterKinds.For"/>). Tür sonradan değişmez.
/// </summary>
public enum CashRegisterKind
{
    Cash = 1,
    Bank = 2,
    Pos = 3,
}

public static class CashRegisterKinds
{
    /// <summary>Ödeme yönteminin yazıldığı hesap türü (tek kural).</summary>
    public static CashRegisterKind For(PaymentMethod method) => method switch
    {
        PaymentMethod.Card => CashRegisterKind.Pos,
        PaymentMethod.Transfer => CashRegisterKind.Bank,
        _ => CashRegisterKind.Cash,
    };
}

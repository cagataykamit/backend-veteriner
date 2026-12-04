using Backend.Veteriner.Domain.Payments;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Payments;

/// <summary>
/// TIER-008, M3: tahsilatın hesabı (nakitte kasa, kartta POS, havalede banka; yöntem-tür uyumu uygulama kuralında); yöntem ya da klinik
/// değişince bağ kalkar (nakit Ana kasaya düşer, kart/havale hesapsız kalır).
/// </summary>
public sealed class PaymentCashRegisterTests
{
    private static readonly DateTime Now = new(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);

    private static Payment New(PaymentMethod method, Guid clinicId)
        => new(Guid.NewGuid(), clinicId, Guid.NewGuid(), null, null, null, 100m, "TRY", method, Now, null);

    [Fact]
    public void Update_Should_Drop_The_Register_When_Method_Or_Clinic_Changes()
    {
        var clinicId = Guid.NewGuid();
        var payment = New(PaymentMethod.Cash, clinicId);
        payment.AssignCashRegister(Guid.NewGuid());

        payment.UpdateDetails(clinicId, payment.ClientId, null, null, null, 100m, "TRY", PaymentMethod.Cash, Now, "not").IsSuccess.Should().BeTrue();
        payment.CashRegisterId.Should().NotBeNull("yalnız not değişti");

        payment.UpdateDetails(clinicId, payment.ClientId, null, null, null, 100m, "TRY", PaymentMethod.Card, Now, null).IsSuccess.Should().BeTrue();
        payment.CashRegisterId.Should().BeNull();

        var card = New(PaymentMethod.Card, clinicId);
        card.AssignCashRegister(Guid.NewGuid());
        card.UpdateDetails(clinicId, card.ClientId, null, null, null, 100m, "TRY", PaymentMethod.Card, Now, "not").IsSuccess.Should().BeTrue();
        card.CashRegisterId.Should().NotBeNull("kartın POS hesabı yöntem değişmedikçe kalır");
        card.UpdateDetails(clinicId, card.ClientId, null, null, null, 100m, "TRY", PaymentMethod.Transfer, Now, null).IsSuccess.Should().BeTrue();
        card.CashRegisterId.Should().BeNull("POS hesabı havaleye uymaz");

        var moved = New(PaymentMethod.Cash, clinicId);
        moved.AssignCashRegister(Guid.NewGuid());
        moved.UpdateDetails(Guid.NewGuid(), moved.ClientId, null, null, null, 100m, "TRY", PaymentMethod.Cash, Now, null).IsSuccess.Should().BeTrue();
        moved.CashRegisterId.Should().BeNull("başka kliniğin kasası olamaz");
    }
}

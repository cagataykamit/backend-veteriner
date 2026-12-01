using Backend.Veteriner.Application.Payments;
using Backend.Veteriner.Application.Payments.Contracts.Dtos;
using Backend.Veteriner.Domain.Charges;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Payments;

/// <summary>Fazla ödeme önce açık ücretlere (en eskiden), kalanı krediye (süreç denetimi 31).</summary>
public sealed class OverpaymentDistributionTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ClinicId = Guid.NewGuid();
    private static readonly Guid ClientId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private static Charge ChargeAt(decimal amount, DateTime createdAtUtc, decimal paid = 0m)
    {
        var charge = Charge.Create(TenantId, ClinicId, ClientId, null, null, null, "Ücret", 1, amount, Guid.NewGuid(), createdAtUtc, null).Value!;
        if (paid > 0m)
            charge.ApplyAllocation(paid, createdAtUtc).IsSuccess.Should().BeTrue();
        return charge;
    }

    [Fact]
    public void Excess_Should_Pay_Oldest_Open_Charges_First_Then_Remainder_To_Credit()
    {
        var selected = ChargeAt(500m, Now);
        var older = ChargeAt(200m, Now.AddDays(-10), paid: 50m); // açık 150
        var oldest = ChargeAt(100m, Now.AddDays(-20));
        var paidOff = ChargeAt(300m, Now.AddDays(-30), paid: 300m);

        var plan = OverpaymentDistribution.Apply([new PaymentAllocationLineDto(selected.Id, 500m)], 400m, [selected, older, paidOff, oldest]);

        plan.Added.Should().Equal(new PaymentAllocationLineDto(oldest.Id, 100m), new PaymentAllocationLineDto(older.Id, 150m));
        plan.CreditAmount.Should().Be(150m);
        plan.Allocations.Sum(l => l.Amount).Should().Be(750m);
    }

    [Fact]
    public void Selected_Charges_Remaining_Open_Part_Is_Also_Debt()
    {
        var selected = ChargeAt(500m, Now);

        var plan = OverpaymentDistribution.Apply([new PaymentAllocationLineDto(selected.Id, 300m)], 100m, [selected]);

        plan.Allocations.Should().Equal(new PaymentAllocationLineDto(selected.Id, 400m));
        plan.CreditAmount.Should().Be(0m);
    }

    [Fact]
    public void Prepayment_And_No_Open_Debt_Should_Stay_As_Credit()
    {
        var selected = ChargeAt(500m, Now);
        var other = ChargeAt(100m, Now.AddDays(-1));

        OverpaymentDistribution.Apply([], 200m, [other]).CreditAmount.Should().Be(200m, "avans dağıtılmaz");
        var noDebt = OverpaymentDistribution.Apply([new PaymentAllocationLineDto(selected.Id, 500m)], 50m, [selected]);
        noDebt.Added.Should().BeEmpty();
        noDebt.CreditAmount.Should().Be(50m);
    }
}

using Backend.Veteriner.Domain.Charges;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Charges;

/// <summary>Borç vadesi (M7): sınırlar, kaldırma, kapalı ve iptal edilmiş ücret, vadesi geçmiş kuralı.</summary>
public sealed class ChargeDueDateTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static Backend.Veteriner.Domain.Shared.Result<Charge> Create(ChargeDueDate? dueDate = null, decimal unitPrice = 750m)
        => Charge.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, null, "Ameliyat", 1m, unitPrice, Guid.NewGuid(), Now, null,
            dueDate: dueDate);

    [Fact]
    public void Create_Should_Be_Without_Due_Date_By_Default_And_Accept_Today_Up_To_A_Year()
    {
        Create().Value!.DueDate.Should().BeNull();
        Create(new ChargeDueDate(Today, Today)).Value!.DueDate.Should().Be(Today);
        Create(new ChargeDueDate(Today.AddDays(Charge.MaxDueDateDaysAhead), Today)).IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(Charge.MaxDueDateDaysAhead + 1)]
    public void Create_Should_Reject_Past_Or_Too_Far_Due_Date(int days)
    {
        var result = Create(new ChargeDueDate(Today.AddDays(days), Today));

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Charges.DueDateInvalid");
    }

    [Fact]
    public void SetDueDate_Should_Set_Change_And_Clear_And_Bump_Mutation_Only_On_Change()
    {
        var charge = Create().Value!;

        charge.SetDueDate(Today.AddDays(30), Today).IsSuccess.Should().BeTrue();
        charge.DueDate.Should().Be(Today.AddDays(30));
        charge.MutationSequence.Should().Be(1);

        charge.SetDueDate(Today.AddDays(30), Today).IsSuccess.Should().BeTrue();
        charge.MutationSequence.Should().Be(1, "aynı vade değişiklik sayılmaz");

        charge.SetDueDate(null, Today).IsSuccess.Should().BeTrue();
        charge.DueDate.Should().BeNull();
        charge.MutationSequence.Should().Be(2);
    }

    [Fact]
    public void SetDueDate_Should_Reject_Past_Date_And_Paid_Charge_But_Allow_Clearing_Paid_Charge()
    {
        var charge = Create().Value!;
        var past = charge.SetDueDate(Today.AddDays(-1), Today);
        past.IsSuccess.Should().BeFalse();
        past.Error.Code.Should().Be("Charges.DueDateInvalid");

        charge.SetDueDate(Today.AddDays(10), Today).IsSuccess.Should().BeTrue();
        charge.ApplyAllocation(750m, Now).IsSuccess.Should().BeTrue();

        var paid = charge.SetDueDate(Today.AddDays(20), Today);
        paid.IsSuccess.Should().BeFalse();
        paid.Error.Code.Should().Be("Charges.DueDateNotOpen");
        charge.SetDueDate(null, Today).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void SetDueDate_Should_Reject_Voided_Charge()
    {
        var charge = Create().Value!;
        charge.Void(Guid.NewGuid(), "Yanlış kayıt", Now).IsSuccess.Should().BeTrue();

        charge.SetDueDate(Today, Today).Error.Code.Should().Be("Charges.AlreadyVoided");
    }

    [Fact]
    public void IsOverdueOn_Should_Start_The_Day_After_Due_Date_And_End_When_Paid()
    {
        var charge = Create(new ChargeDueDate(Today, Today)).Value!;
        var overdue = Charge.OverdueOn(Today.AddDays(1)).Compile();

        charge.IsOverdueOn(Today).Should().BeFalse("vade günü gecikme sayılmaz");
        charge.IsOverdueOn(Today.AddDays(1)).Should().BeTrue();
        overdue(charge).Should().BeTrue("sorgu ifadesi bellekteki kuralla aynıdır");

        charge.ApplyAllocation(700m, Now);
        charge.IsOverdueOn(Today.AddDays(1)).Should().BeTrue("kısmi ödeme gecikmeyi kapatmaz");
        charge.ApplyAllocation(50m, Now);
        charge.IsOverdueOn(Today.AddDays(1)).Should().BeFalse();
        overdue(charge).Should().BeFalse();
        Create().Value!.IsOverdueOn(Today.AddDays(400)).Should().BeFalse("vadesiz ücret vadesi geçmiş sayılmaz");
    }
}

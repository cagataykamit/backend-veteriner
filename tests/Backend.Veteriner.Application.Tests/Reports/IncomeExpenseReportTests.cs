using Backend.Veteriner.Application.Reports.IncomeExpense;
using Backend.Veteriner.Domain.Payments;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Reports;

/// <summary>M2: net = tahsilat − gider; tahsilat görülmüyorsa net boş; türe göre tutar azalan; dışa aktarmada önceki dönem ve fark.</summary>
public sealed class IncomeExpenseReportTests
{
    private static readonly DateOnly From = new(2026, 12, 1);
    private static readonly DateOnly To = new(2026, 12, 3);
    private static readonly Guid Rent = Guid.NewGuid();
    private static readonly Guid Power = Guid.NewGuid();
    private static readonly Guid Salary = Guid.NewGuid();

    private static readonly Dictionary<Guid, string> Names = new() { [Rent] = "Kira", [Power] = "Elektrik", [Salary] = "Maaş" };

    [Fact]
    public void Build_Should_Net_Collections_And_Group_By_Category_And_Method()
    {
        var period = IncomeExpenseLoader.Build(From, To, 5_000m,
        [
            new(Power, PaymentMethod.Cash, 300m),
            new(Rent, PaymentMethod.Transfer, 1_000m),
            new(Power, PaymentMethod.Card, 200m),
        ], Names);

        period.ExpenseAmount.Should().Be(1_500m);
        period.ExpenseCount.Should().Be(3);
        period.NetAmount.Should().Be(3_500m);
        period.ByCategory.Select(c => (c.Name, c.Amount, c.Count)).Should().Equal(("Kira", 1_000m, 1), ("Elektrik", 500m, 2));
        period.ByMethod.Select(m => (m.Method, m.Amount)).Should()
            .Equal((PaymentMethod.Cash, 300m), (PaymentMethod.Card, 200m), (PaymentMethod.Transfer, 1_000m));
    }

    [Fact]
    public void Build_Should_Leave_Net_Empty_When_Collections_Are_Hidden()
    {
        var period = IncomeExpenseLoader.Build(From, To, null, [new(Rent, PaymentMethod.Cash, 100m)], Names);

        period.CollectedAmount.Should().BeNull();
        period.NetAmount.Should().BeNull();
        period.ExpenseAmount.Should().Be(100m);
    }

    [Fact]
    public void Export_Rows_Should_Compare_With_Previous_Including_Categories_Missing_Now()
    {
        var current = IncomeExpenseLoader.Build(From, To, 2_000m, [new(Rent, PaymentMethod.Transfer, 1_000m)], Names);
        var previous = IncomeExpenseLoader.Build(From.AddDays(-3), From.AddDays(-1), 1_500m,
            [new(Rent, PaymentMethod.Transfer, 900m), new(Salary, PaymentMethod.Transfer, 400m)], Names);

        var rows = IncomeExpenseLoader.ToExportRows(new IncomeExpenseReportDto("TRY", current, previous));

        rows.Should().ContainEquivalentOf(new IncomeExpenseExportRow("Özet", "Net", 1_000m, 200m));
        rows.Should().ContainEquivalentOf(new IncomeExpenseExportRow("Türe göre gider", "Kira", 1_000m, 900m));
        rows.Should().ContainEquivalentOf(new IncomeExpenseExportRow("Türe göre gider", "Maaş", 0m, 400m));
        rows.Should().ContainEquivalentOf(new IncomeExpenseExportRow("Yönteme göre gider", "Havale-EFT", 1_000m, 1_300m));
    }
}

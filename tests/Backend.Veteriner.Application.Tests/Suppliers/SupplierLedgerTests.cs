using Backend.Veteriner.Application.Suppliers;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Suppliers;

/// <summary>M5 tedarikçi cari kuralı: bakiye, ödemenin en eski alıştan kapatması, vadesi geçen tutar, ekstre açılışı ve yürüyen bakiye.</summary>
public sealed class SupplierLedgerTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);
    private static readonly Guid SupplierId = Guid.NewGuid();
    private static readonly Guid ClinicId = Guid.NewGuid();

    private static SupplierLedgerEntry Purchase(int day, decimal amount, int? dueDay = null, int minute = 0)
        => new(Guid.NewGuid(), SupplierId, ClinicId, SupplierStatementLineKind.Purchase, Today.AddDays(day),
            new DateTime(2026, 12, 1, 9, minute, 0, DateTimeKind.Utc), "Alış", null, amount, dueDay is { } d ? Today.AddDays(d) : null);

    private static SupplierLedgerEntry Payment(int day, decimal amount)
        => new(Guid.NewGuid(), SupplierId, ClinicId, SupplierStatementLineKind.Payment, Today.AddDays(day),
            new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), "Ödeme", null, amount, null);

    [Fact]
    public void Position_Should_Be_Empty_Without_Entries()
        => SupplierLedger.Position([], Today).Should().Be(SupplierPosition.Empty);

    [Fact]
    public void Payments_Should_Close_Oldest_Purchase_First()
    {
        var old = Purchase(-20, 500m, dueDay: -5);
        var mid = Purchase(-10, 300m, dueDay: -1);
        var fresh = Purchase(-1, 200m, dueDay: 10);
        var entries = new[] { fresh, old, mid, Payment(-2, 600m) };

        var open = SupplierLedger.OpenAmounts(entries);
        (open[old.ReferenceId], open[mid.ReferenceId], open[fresh.ReferenceId]).Should().Be((0m, 200m, 200m));

        var position = SupplierLedger.Position(entries, Today);
        position.Balance.Should().Be(400m);
        position.OverdueAmount.Should().Be(200m, "vadesi geçen yalnız ikinci alışın kalanı");
        position.OldestOverdueDueDate.Should().Be(Today.AddDays(-1), "ilk alış tamamen ödendi");
        position.NextDueDate.Should().Be(Today.AddDays(10));
        position.LastMovementDate.Should().Be(Today.AddDays(-1));
    }

    [Fact]
    public void Due_Today_Should_Not_Be_Overdue_And_No_Due_Date_Never_Overdue()
    {
        var position = SupplierLedger.Position([Purchase(-3, 100m, dueDay: 0), Purchase(-30, 50m)], Today);

        position.OverdueAmount.Should().Be(0m);
        position.OldestOverdueDueDate.Should().BeNull();
        position.NextDueDate.Should().Be(Today);
        position.Balance.Should().Be(150m);
    }

    [Fact]
    public void Same_Day_Purchases_Should_Be_Closed_By_Creation_Time()
    {
        var first = Purchase(-1, 100m, minute: 1);
        var second = Purchase(-1, 100m, minute: 2);

        var open = SupplierLedger.OpenAmounts([second, first, Payment(-1, 150m)]);

        (open[first.ReferenceId], open[second.ReferenceId]).Should().Be((0m, 50m));
    }

    [Fact]
    public void Build_Should_Carry_Opening_Run_Balance_And_Ignore_Later_Entries()
    {
        var before = Purchase(-20, 1_000m);
        var inside = Purchase(-5, 400m);
        var entries = new[] { before, Payment(-15, 300m), inside, Payment(-5, 100m), Purchase(1, 999m) };

        var result = SupplierLedger.Build(entries, from: Today.AddDays(-10), to: Today);

        result.OpeningBalance.Should().Be(700m);
        result.Lines.Select(l => (l.Kind, l.Balance)).Should().Equal(
            (SupplierStatementLineKind.Purchase, 1_100m),
            (SupplierStatementLineKind.Payment, 1_000m));
        result.PurchaseTotal.Should().Be(400m);
        result.PaymentTotal.Should().Be(100m);
        result.ClosingBalance.Should().Be(1_000m);
        result.Lines[0].OpenAmount.Should().NotBeNull();
        result.Lines[1].OpenAmount.Should().BeNull("ödeme satırında kalan tutar yok");
    }

    [Fact]
    public void Build_Without_From_Should_Start_At_Zero()
    {
        var result = SupplierLedger.Build([Purchase(-20, 250m), Payment(-3, 250m)], from: null, to: Today);

        result.OpeningBalance.Should().Be(0m);
        result.Lines.Should().HaveCount(2);
        result.ClosingBalance.Should().Be(0m);
        result.Lines[0].OpenAmount.Should().Be(0m);
    }
}

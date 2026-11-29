using Backend.Veteriner.Domain.Products;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Products;

/// <summary>ADR-055 K6/K7 (süreç denetimi 26, 45): eksi stok ve "sayım gerekli" işareti; sayım oturumu kuralları.</summary>
public sealed class StockShortageAndCountTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ClinicId = Guid.NewGuid();
    private static readonly Guid ProductA = Guid.NewGuid();
    private static readonly Guid ProductB = Guid.NewGuid();

    [Fact]
    public void ConsumeAllowingShortage_Should_Go_Negative_And_Flag_Only_When_Short()
    {
        var stock = new ProductStock(TenantId, ClinicId, ProductA, 4m, 0m, Now);

        stock.ConsumeAllowingShortage(3m, Now).Should().Be(0m);
        stock.CountRequired.Should().BeFalse("stok yettiyse işaret yok");

        stock.ConsumeAllowingShortage(3m, Now.AddMinutes(1)).Should().Be(2m);
        stock.QuantityOnHand.Should().Be(-2m);
        stock.CountRequiredSinceUtc.Should().Be(Now.AddMinutes(1));

        stock.ConsumeAllowingShortage(1m, Now.AddMinutes(2)).Should().Be(1m, "eksideyken tümü eksiktir");
        stock.CountRequiredSinceUtc.Should().Be(Now.AddMinutes(1), "ilk işaret zamanı korunur");

        stock.MarkCounted(Now.AddMinutes(3));
        stock.CountRequired.Should().BeFalse();
    }

    [Fact]
    public void Shortage_Is_Kept_Only_On_Unbatched_Out_Movement()
    {
        var movement = new StockMovement(TenantId, ClinicId, ProductA, StockMovementType.Out, 6m, Now, Now);
        movement.MarkShortage(2m);
        movement.ShortageQuantity.Should().Be(2m);

        var entry = new StockMovement(TenantId, ClinicId, ProductA, StockMovementType.In, 6m, Now, Now);
        var act = () => entry.MarkShortage(1m);
        act.Should().Throw<InvalidOperationException>();
    }

    private static StockCount NewCount() => StockCount.Start(
        TenantId,
        ClinicId,
        "Ay sonu",
        [
            new StockCountExpectation(ProductA, Guid.NewGuid(), "LOT-1", new DateOnly(2027, 1, 1), 5m),
            new StockCountExpectation(ProductA, null, null, null, -2m),
            new StockCountExpectation(ProductB, null, null, null, 10m),
        ],
        Guid.NewGuid(),
        Now).Value!;

    [Fact]
    public void Record_Should_Compute_Difference_And_Report_Fully_Counted_Products()
    {
        var count = NewCount();
        var lines = count.Lines;

        count.EnsureCanComplete().IsSuccess.Should().BeFalse("hiç sayılmamış sayım tamamlanmaz");
        count.Record([new StockCountEntry(lines[0].Id, 3m), new StockCountEntry(lines[1].Id, 0m)], Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();

        lines[0].Difference.Should().Be(-2m);
        lines[1].Difference.Should().Be(2m);
        lines[2].IsCounted.Should().BeFalse();
        count.FullyCountedProductIds().Should().Equal(ProductA);

        count.Record([new StockCountEntry(lines[1].Id, null)], Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        count.FullyCountedProductIds().Should().BeEmpty("satır sayılmamışa döndü");

        count.Record([new StockCountEntry(lines[0].Id, -1m)], Guid.NewGuid(), Now).IsSuccess.Should().BeFalse();
        count.Record([new StockCountEntry(Guid.NewGuid(), 1m)], Guid.NewGuid(), Now).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Found_Batch_Should_Require_Lot_Scope_And_Be_Unique()
    {
        var count = NewCount();

        count.AddFoundBatch(Guid.NewGuid(), "X", null, 1m, Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("kapsam dışı ürün");
        count.AddFoundBatch(ProductA, " ", null, 1m, Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("lot zorunlu");
        count.AddFoundBatch(ProductA, "LOT-1", null, 1m, Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("aynı lot var");
        count.AddFoundBatch(ProductA, "LOT-9", null, 0m, Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("sayılan sıfır olamaz");

        var found = count.AddFoundBatch(ProductA, "LOT-9", null, 2m, Guid.NewGuid(), Now).Value!;
        found.IsFoundBatch.Should().BeTrue();
        found.Difference.Should().Be(2m);
        count.Record([new StockCountEntry(found.Id, null)], Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("bulunan parti boşaltılamaz");

        count.RemoveFoundBatch(count.Lines[0].Id, Now).IsSuccess.Should().BeFalse("yalnız bulunan parti kaldırılır");
        count.RemoveFoundBatch(found.Id, Now).IsSuccess.Should().BeTrue();
        count.Lines.Should().HaveCount(3);
    }

    [Fact]
    public void Completed_Or_Cancelled_Count_Should_Be_Locked()
    {
        var count = NewCount();
        count.Record([new StockCountEntry(count.Lines[2].Id, 10m)], Guid.NewGuid(), Now);
        count.Complete(Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        count.Status.Should().Be(StockCountStatus.Completed);
        count.Record([new StockCountEntry(count.Lines[2].Id, 9m)], Guid.NewGuid(), Now).Error.Code.Should().Be(StockCount.NotDraftCode);
        count.Cancel("Gerek yok", Guid.NewGuid(), Now).Error.Code.Should().Be(StockCount.NotDraftCode);

        var other = NewCount();
        other.Cancel("x", Guid.NewGuid(), Now).IsSuccess.Should().BeFalse("gerekçe en az 3 karakter");
        other.Cancel("Yanlış başlatıldı", Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        other.Status.Should().Be(StockCountStatus.Cancelled);
    }
}

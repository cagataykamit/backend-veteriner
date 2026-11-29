using Backend.Veteriner.Domain.Hospitalizations;
using AwesomeAssertions;

namespace Backend.Veteriner.Domain.Tests.Hospitalizations;

/// <summary>Süreç denetimi bulgu 38: yatış ilaç talimatı ve doz kaydı.</summary>
public sealed class HospitalizationMedicationTests
{
    private static readonly DateTime Admitted = new(2026, 11, 30, 6, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();

    private static Hospitalization Hospitalization()
        => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Admitted, null, "Gastroenterit", null, Admitted);

    private static HospitalizationMedicationOrder Order(Hospitalization h, int intervalHours = 8, DateTime? ends = null, Guid? productId = null)
        => HospitalizationMedicationOrder.Create(h, productId, "Antiemetik", productId is null ? null : 1m, "1 mg/kg", null, intervalHours,
            Admitted.AddHours(1), ends, null, UserId, Admitted).Value!;

    [Fact]
    public void Schedule_Should_Step_From_First_Dose_And_Respect_End()
    {
        var order = Order(Hospitalization(), ends: Admitted.AddHours(17));

        order.ScheduledBetween(Admitted, Admitted.AddDays(1), null)
            .Should().Equal(Admitted.AddHours(1), Admitted.AddHours(9), Admitted.AddHours(17));
        order.ScheduledBetween(Admitted.AddHours(2), Admitted.AddHours(10), null).Should().Equal(Admitted.AddHours(9));
    }

    [Fact]
    public void Stop_And_Discharge_Should_End_Schedule()
    {
        var order = Order(Hospitalization());
        order.Stop("Kusma durdu", UserId, Admitted.AddHours(10)).IsSuccess.Should().BeTrue();

        order.ScheduledBetween(Admitted, Admitted.AddDays(2), null).Should().Equal(Admitted.AddHours(1), Admitted.AddHours(9));
        Order(Hospitalization()).ScheduledBetween(Admitted, Admitted.AddDays(2), Admitted.AddHours(5)).Should().Equal(Admitted.AddHours(1));
        order.Stop("tekrar", UserId, Admitted.AddHours(11)).Error.Code.Should().Be("Hospitalizations.MedicationOrderStopped");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(169)]
    public void Create_Should_Validate_Interval(int interval)
        => HospitalizationMedicationOrder.Create(Hospitalization(), null, "Sıvı", null, null, null, interval, Admitted, null, null, UserId, Admitted)
            .Error.Code.Should().Be("Hospitalizations.Validation");

    [Fact]
    public void Create_Should_Require_Quantity_For_Product_And_Reject_Before_Admission()
    {
        var h = Hospitalization();
        HospitalizationMedicationOrder.Create(h, Guid.NewGuid(), "Ürün", null, null, null, 8, Admitted, null, null, UserId, Admitted)
            .Error.Code.Should().Be("Hospitalizations.Validation");
        HospitalizationMedicationOrder.Create(h, null, "Sıvı", null, null, null, 8, Admitted.AddHours(-1), null, null, UserId, Admitted)
            .Error.Code.Should().Be("Hospitalizations.Validation");
    }

    [Fact]
    public void Dose_Should_Be_Recorded_Only_On_Scheduled_Time_With_Skip_Reason()
    {
        var h = Hospitalization();
        var order = Order(h);

        HospitalizationMedicationDose.Skip(order, h, Admitted.AddHours(2), "Hasta uyuyordu", UserId, Admitted.AddHours(3))
            .Error.Code.Should().Be("Hospitalizations.MedicationDoseNotScheduled");
        HospitalizationMedicationDose.Skip(order, h, Admitted.AddHours(1), "  ", UserId, Admitted.AddHours(3))
            .Error.Code.Should().Be("Hospitalizations.Validation");

        var skipped = HospitalizationMedicationDose.Skip(order, h, Admitted.AddHours(1), "Hasta kustu, ağızdan verilemedi", UserId, Admitted.AddHours(2)).Value!;
        skipped.Status.Should().Be(HospitalizationMedicationDoseStatus.Skipped);
        skipped.PerformedByUserId.Should().Be(UserId);

        var given = HospitalizationMedicationDose.Administer(order, h, Admitted.AddHours(9), Admitted.AddHours(9).AddMinutes(10), null, "Sorunsuz", UserId, Admitted.AddHours(10)).Value!;
        given.Status.Should().Be(HospitalizationMedicationDoseStatus.Administered);
        given.PerformedAtUtc.Should().Be(Admitted.AddHours(9).AddMinutes(10));

        given.Void("Yanlış hastaya girildi", UserId, Admitted.AddHours(11)).IsSuccess.Should().BeTrue();
        given.IsVoided.Should().BeTrue();
    }

    [Fact]
    public void Dose_Should_Not_Be_Recorded_After_Discharge()
    {
        var h = Hospitalization();
        var order = Order(h);
        h.Discharge(Admitted.AddHours(4), null, Admitted.AddHours(4));

        HospitalizationMedicationDose.Skip(order, h, Admitted.AddHours(1), "Taburcu sonrası", UserId, Admitted.AddHours(5))
            .Error.Code.Should().Be("Hospitalizations.NotActive");
    }
}

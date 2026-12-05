using Backend.Veteriner.Application.Common.Printing;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Common;

public sealed class PrintedDocumentNumberTests
{
    private static readonly Guid Id = Guid.Parse("3f9a2c71-0000-4000-8000-000000000001");

    [Fact]
    public void Number_is_prefix_istanbul_day_and_first_six_id_digits()
        => PrintedDocumentNumber.For(PrintedDocumentNumber.PrescriptionPrefix, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc), Id)
            .Should().Be("R-261206-3F9A2C");

    [Fact]
    public void Day_is_istanbul_day_not_utc_day()
        => PrintedDocumentNumber.For(PrintedDocumentNumber.ExaminationPrefix, new DateTime(2026, 12, 5, 22, 30, 0, DateTimeKind.Utc), Id)
            .Should().Be("M-261206-3F9A2C");
}

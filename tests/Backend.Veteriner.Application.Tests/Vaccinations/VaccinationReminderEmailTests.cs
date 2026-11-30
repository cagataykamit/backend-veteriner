using Backend.Veteriner.Application.Vaccinations;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Vaccinations;

/// <summary>Aşı hatırlatma e-postası metni (süreç denetimi 65): doğal cümle, klinik telefonu, varsa randevu bağlantısı.</summary>
public sealed class VaccinationReminderEmailTests
{
    [Fact]
    public void Next_Dose_Text_Should_Be_Natural_And_Carry_Phone_And_Booking_Link()
    {
        var body = VaccinationReminderEmail.Body(
            "Ali Veli", "Pamuk", "Kedi Karma (FVRCP)", isPlanned: false, "05.12.2026", "Merkez Klinik", "0212 555 00 00",
            "https://portal.example.com/randevu/ABC");

        body.Should().Contain("Pamuk için Kedi Karma (FVRCP) aşısının sonraki dozu 05.12.2026 tarihinde yapılmalı.");
        body.Should().Contain("Randevu almak için:\nhttps://portal.example.com/randevu/ABC");
        body.Should().Contain("0212 555 00 00");
        body.Should().EndWith("Merkez Klinik");
        body.Should().NotContain("olduğunu hatırlatırız");
    }

    [Fact]
    public void Planned_Text_Without_Booking_Or_Phone_Should_Still_Read_Well()
    {
        var body = VaccinationReminderEmail.Body("Ali Veli", "Karabaş", "Kuduz", isPlanned: true, "05.12.2026 10:30", "Klinik", null, null);

        body.Should().Contain("Karabaş için Kuduz aşısı 05.12.2026 10:30 tarihine planlandı.");
        body.Should().NotContain("Randevu almak için");
        body.Should().Contain("kliniğimizle iletişime geçebilirsiniz");
    }
}

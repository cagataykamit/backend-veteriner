using Backend.Veteriner.Infrastructure.Imports;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;

namespace Backend.IntegrationTests.Imports;

/// <summary>
/// Doğrulama işçisinin geçici hata kuralı (K-35, Kolayvet denetimi 2026-11-30): yüklü makinede satır sonuçları yazılırken komut zaman
/// aşımı partiyi "Doğrulama başarısız" yapıyordu; geçici hatada iş bir kez baştan denenir. Veritabanı gerektirmez.
/// </summary>
public sealed class ImportValidationProcessorTransientTests
{
    [Fact]
    public void Timeout_Directly_Or_As_Inner_Exception_Should_Be_Transient()
    {
        ImportValidationProcessor.IsTransient(new TimeoutException()).Should().BeTrue();
        ImportValidationProcessor.IsTransient(new DbUpdateException("kayıt", new InvalidOperationException("dış", new TimeoutException()))).Should().BeTrue();
    }

    [Fact]
    public void Other_Errors_Should_Not_Be_Retried()
    {
        ImportValidationProcessor.IsTransient(new InvalidOperationException()).Should().BeFalse();
        ImportValidationProcessor.IsTransient(new DbUpdateException("kayıt", new ArgumentException())).Should().BeFalse();
    }
}

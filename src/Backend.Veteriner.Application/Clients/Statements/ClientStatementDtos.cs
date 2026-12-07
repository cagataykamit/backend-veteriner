using System.Text.Json.Serialization;

namespace Backend.Veteriner.Application.Clients.Statements;

/// <summary>Ekstre satırının türü (M4). Borç: ücret, kredi iadesi; alacak: tahsilat, kredi (devir alacağı).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClientStatementLineKind
{
    /// <summary>Ücret (devir bakiyesi dahil); borç.</summary>
    Charge = 0,

    /// <summary>Tahsilat (fazla ödeme ve avans dahil; tutar alınan paradır); alacak.</summary>
    Payment = 1,

    /// <summary>Eski programdan devreden alacak (ödemesi yoktur); alacak.</summary>
    Credit = 2,

    /// <summary>Kredi iadesi: müşteriye geri verilen para; borç.</summary>
    Refund = 3,
}

/// <summary>
/// GET /clients/{id}/statement (M4). Tarih aralığındaki ücret, tahsilat, kredi ve iade satırları, yürüyen bakiye ile.
/// Bakiye artı ise müşteri borçlu, eksi ise alacaklıdır. Açılış bakiyesi <see cref="From"/> gününden önceki tüm hareketlerdir.
/// Eski program hareketleri bakiyeye katılmaz; <see cref="LegacyEntries"/> yalnız bilgi notudur.
/// </summary>
public sealed record ClientStatementDto(
    Guid ClientId,
    string ClientName,
    Guid? ClinicId,
    string Currency,
    DateOnly? From,
    DateOnly To,
    decimal OpeningBalance,
    decimal DebitTotal,
    decimal CreditTotal,
    decimal ClosingBalance,
    IReadOnlyList<ClientStatementLineDto> Lines,
    ClientStatementLegacyEntriesDto LegacyEntries);

/// <param name="ReferenceId">Kaynak kayıt: ücret, ödeme ya da kredi kimliği.</param>
/// <param name="Debit">Borç tutarı (ücret, iade); diğerlerinde 0.</param>
/// <param name="Credit">Alacak tutarı (tahsilat, kredi); diğerlerinde 0.</param>
/// <param name="Balance">Bu satırdan sonraki yürüyen bakiye.</param>
/// <param name="IsImported">Eski programdan devreden ücret ya da alacak.</param>
/// <param name="DueDate">Ücretin ödeme vadesi (M7); diğer türlerde ve vadesiz ücrette null.</param>
public sealed record ClientStatementLineDto(
    Guid ReferenceId,
    ClientStatementLineKind Kind,
    DateTime OccurredAtUtc,
    string Description,
    string? PetName,
    decimal Debit,
    decimal Credit,
    decimal Balance,
    bool IsImported,
    DateOnly? DueDate = null);

/// <summary>Eski programdan aktarılan hesap hareketleri (ADR-048 T4): yalnız bilgi, bakiyeye katılmaz. Tüm dönemlerin özeti.</summary>
public sealed record ClientStatementLegacyEntriesDto(
    int Count,
    decimal DebitTotal,
    decimal CreditTotal,
    DateOnly? FirstOccurredOn,
    DateOnly? LastOccurredOn);

/// <summary>POST /clients/{id}/statement/send-email yanıtı.</summary>
/// <param name="MaskedEmail">Gönderilen adresin maskeli hâli (ör. <c>a***@example.com</c>).</param>
public sealed record ClientStatementEmailResultDto(DateTime SentAtUtc, string MaskedEmail);

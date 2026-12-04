using System.Text;
using Backend.Veteriner.Application.Clients.Statements;
using Backend.Veteriner.Application.Reports.Pdf;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.ClientCredits;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Payments;
using AwesomeAssertions;

namespace Backend.Veteriner.Application.Tests.Clients.Statements;

public sealed class ClientStatementLedgerTests
{
    private static readonly DateTime D0 = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime D1 = new(2026, 3, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime D2 = new(2026, 3, 12, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime D3 = new(2026, 3, 20, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime End = new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _clinicId = Guid.NewGuid();
    private readonly Guid _clientId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _petId = Guid.NewGuid();

    [Fact]
    public void Build_Should_Run_Balance_Over_Charge_Payment_Credit_And_Refund()
    {
        var entries = Entries();

        var result = ClientStatementLedger.Build(entries, fromUtc: null, End);

        result.OpeningBalance.Should().Be(0m);
        result.Lines.Select(l => (l.Kind, l.Debit, l.Credit, l.Balance)).Should().Equal(
            (ClientStatementLineKind.Credit, 0m, 200m, -200m),
            (ClientStatementLineKind.Charge, 1000m, 0m, 800m),
            (ClientStatementLineKind.Payment, 0m, 1500m, -700m),
            (ClientStatementLineKind.Refund, 200m, 0m, -500m));
        result.DebitTotal.Should().Be(1200m);
        result.CreditTotal.Should().Be(1700m);
        result.ClosingBalance.Should().Be(-500m);
    }

    [Fact]
    public void Build_With_From_Should_Carry_Earlier_Entries_As_Opening_And_Drop_Later_Ones()
    {
        var result = ClientStatementLedger.Build(Entries(), fromUtc: D1, toUtcExclusive: D3);

        result.OpeningBalance.Should().Be(-200m, "devir alacağı başlangıçtan önce");
        result.Lines.Select(l => l.Kind).Should().Equal(ClientStatementLineKind.Charge, ClientStatementLineKind.Payment);
        result.Lines[0].Balance.Should().Be(800m);
        result.ClosingBalance.Should().Be(-700m, "iade bitişten sonra, dönem dışı");
    }

    [Fact]
    public void Entries_Should_Skip_Voided_Charge_And_Foreign_Currency_Payment()
    {
        var voided = NewCharge(300m, D1);
        voided.Void(_userId, "Yanlış kayıt girildi", D2).IsSuccess.Should().BeTrue();
        var usd = new Payment(_tenantId, _clinicId, _clientId, null, null, null, 50m, "USD", PaymentMethod.Cash, D2, null);

        var entries = ClientStatementLedger.Entries([voided], [usd], [], new Dictionary<Guid, string>());

        entries.Should().BeEmpty();
    }

    [Fact]
    public void Same_Instant_Should_List_Charge_Before_Payment()
    {
        var charge = NewCharge(100m, D1);
        var payment = new Payment(_tenantId, _clinicId, _clientId, null, null, null, 100m, "TRY", PaymentMethod.Card, D1, null);

        var result = ClientStatementLedger.Build(ClientStatementLedger.Entries([charge], [payment], [], new Dictionary<Guid, string>()), null, End);

        result.Lines.Select(l => l.Balance).Should().Equal(100m, 0m);
        result.Lines[1].Description.Should().Be("Tahsilat (Kart)");
    }

    [Fact]
    public void Charge_Line_Should_Carry_Pet_Name_And_Import_Flag()
    {
        var entries = Entries();

        var charge = ClientStatementLedger.Build(entries, null, End).Lines.Single(l => l.Kind == ClientStatementLineKind.Charge);
        var credit = ClientStatementLedger.Build(entries, null, End).Lines.Single(l => l.Kind == ClientStatementLineKind.Credit);

        charge.PetName.Should().Be("Pamuk");
        charge.IsImported.Should().BeFalse();
        credit.Description.Should().Be(ClientStatementLedger.OpeningCreditDescription);
        credit.IsImported.Should().BeTrue();
    }

    [Fact]
    public void Pdf_Should_Render_Statement_With_Legacy_Note()
    {
        Assert.SkipUnless(ReportPdfFonts.IsAvailable, "Sunucuda Türkçe destekli yazı tipi yok.");
        var ledger = ClientStatementLedger.Build(Entries(), D1, End);
        var statement = new ClientStatementDto(
            _clientId, "Deneme Müşteri", _clinicId, "TRY", new DateOnly(2026, 3, 10), new DateOnly(2026, 3, 31),
            ledger.OpeningBalance, ledger.DebitTotal, ledger.CreditTotal, ledger.ClosingBalance, ledger.Lines,
            new ClientStatementLegacyEntriesDto(3, 900m, 400m, new DateOnly(2024, 1, 5), new DateOnly(2025, 6, 1)));
        var document = new ClientStatementDocument(
            statement, new ClientStatementIssuer("Örnek Klinik", "0212 000 00 00", "İstanbul"), new Client(_tenantId, "Deneme Müşteri", D0));

        var pdf = ClientStatementPdfWriter.Write(document, End);

        Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");
        ClientStatementPdfWriter.FileName(statement).Should().Be("hesap-ekstresi-2026-03-10-2026-03-31.pdf");
        ClientStatementPdfWriter.LegacyNote(statement.LegacyEntries)
            .Should().Contain("3 hesap hareketi").And.Contain("borç 900,00 TL").And.Contain("bakiyesine katılmaz");
    }

    [Theory]
    [InlineData(1250, "1.250,00 TL borç")]
    [InlineData(-300, "300,00 TL alacak")]
    [InlineData(0, "0,00 TL")]
    public void BalanceText_Should_Name_Direction(decimal balance, string expected)
        => ClientStatementPdfWriter.BalanceText(balance).Should().Be(expected);

    private IReadOnlyList<ClientStatementEntry> Entries()
    {
        var charge = NewCharge(1000m, D1, _petId);
        var payment = new Payment(_tenantId, _clinicId, _clientId, null, null, null, 1500m, "TRY", PaymentMethod.Cash, D2, null);
        var opening = ClientCredit.FromImport(_tenantId, _clinicId, _clientId, 200m, _userId, D0, Guid.NewGuid()).Value!;
        opening.Refund(_userId, "Müşteri iade istedi", PaymentMethod.Cash, D3).IsSuccess.Should().BeTrue();

        return ClientStatementLedger.Entries([charge], [payment], [opening], new Dictionary<Guid, string> { [_petId] = "Pamuk" });
    }

    private Charge NewCharge(decimal amount, DateTime createdAtUtc, Guid? petId = null)
        => Charge.Create(_tenantId, _clinicId, _clientId, petId, null, null, "Muayene", 1m, amount, _userId, createdAtUtc, null).Value!;
}

using System.Globalization;
using Backend.Veteriner.Application.Clients.Statements;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Reports;
using Backend.Veteriner.Application.Reports.Pdf;
using Backend.Veteriner.Application.Reports.Registers;
using Backend.Veteriner.Domain.CashCounts;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Shared;
using Backend.Veteriner.Domain.Tenants;
using ClosedXML.Excel;
using FluentValidation;
using Mediator;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using Unit = MigraDoc.DocumentObjectModel.Unit;

namespace Backend.Veteriner.Application.Suppliers;

/// <summary>GET /suppliers/{id}/statement (M5): tarih aralığında yürüyen bakiyeli tedarikçi hesap ekstresi.</summary>
public sealed record GetSupplierStatementQuery(Guid SupplierId, DateOnly? From, DateOnly? To) : IRequest<Result<SupplierStatementDto>>;

/// <summary>GET /suppliers/{id}/statement/pdf ve /statement/export-xlsx: aynı ekstre, dosya olarak.</summary>
public sealed record ExportSupplierStatementQuery(Guid SupplierId, DateOnly? From, DateOnly? To, RegisterExportFormat Format)
    : IRequest<Result<RegisterExportResult>>, IAuditableRequest
{
    public string AuditAction => "Suppliers.StatementExport";
    public string? AuditTarget => $"SupplierId={SupplierId};From={From:yyyy-MM-dd};To={To:yyyy-MM-dd};Format={Format}";
}

public sealed class GetSupplierStatementQueryValidator : AbstractValidator<GetSupplierStatementQuery>
{
    public GetSupplierStatementQueryValidator() => RuleFor(x => x.SupplierId).NotEmpty();
}

public sealed class ExportSupplierStatementQueryValidator : AbstractValidator<ExportSupplierStatementQuery>
{
    public ExportSupplierStatementQueryValidator()
    {
        RuleFor(x => x.SupplierId).NotEmpty();
        RuleFor(x => x.Format).Must(f => f is RegisterExportFormat.Pdf or RegisterExportFormat.Xlsx);
    }
}

/// <summary>Ekstre ve onu dosyaya taşımak için düzenleyen bilgisi.</summary>
public sealed record SupplierStatementDocument(SupplierStatementDto Statement, ClientStatementIssuer Issuer);

/// <summary>
/// Tedarikçi ekstresini okur. Kapsam müşteri ekstresiyle aynı çözümleyicidir (aktif klinik bağlamı varsa o klinik, yoksa erişilebilir
/// klinikler). Hesap kuralı <see cref="SupplierLedger"/> içindedir; burada yalnız veri yüklenir.
/// </summary>
public sealed class SupplierStatementReader(
    ITenantContext tenantContext,
    IClinicContext clinicContext,
    IClinicReadScopeResolver scopeResolver,
    SupplierReaders readers,
    IReadRepository<Clinic> clinics,
    IReadRepository<Tenant> tenants,
    TimeProvider timeProvider)
{
    /// <summary>Yazdırılabilir belge sınırı; müşteri ekstresiyle aynı.</summary>
    public const int MaxLines = ClientStatementReader.MaxLines;

    public async Task<Result<SupplierStatementDocument>> ReadAsync(Guid supplierId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var resolved = await SupplierRules.ResolveReadScopeAsync(tenantContext, clinicContext, scopeResolver, null, ct);
        if (!resolved.IsSuccess)
            return Result<SupplierStatementDocument>.Failure(resolved.Error);
        var (tenantId, scope) = resolved.Value;

        var lastDay = to ?? OperationDayBounds.ToLocalDate(timeProvider.GetUtcNow().UtcDateTime);
        if (from is { } first && first > lastDay)
            return Fail("SupplierStatements.Validation", "Başlangıç tarihi bitiş tarihinden sonra olamaz.");

        var supplier = await SupplierRules.FindAsync(readers.Suppliers, tenantId, supplierId, ct);
        if (!supplier.IsSuccess)
            return Result<SupplierStatementDocument>.Failure(supplier.Error);

        var entries = await SupplierRules.LoadEntriesAsync(
            readers.Bills, readers.Expenses, tenantId, supplierId, scope.SingleClinicId, scope.AccessibleClinicIds, ct);
        var ledger = SupplierLedger.Build(entries.ToList(), from, lastDay);
        if (ledger.Lines.Count > MaxLines)
            return Fail("SupplierStatements.TooManyRows", $"Ekstre en fazla {MaxLines} satır gösterebilir; tarih aralığını daraltın.");

        var s = supplier.Value!;
        var statement = new SupplierStatementDto(
            s.Id, s.Name, s.TaxIdentity, scope.SingleClinicId, CashCount.DefaultCurrency, from, lastDay,
            ledger.OpeningBalance, ledger.PurchaseTotal, ledger.PaymentTotal, ledger.ClosingBalance, ledger.Lines);
        var issuer = await ClientStatementReader.IssuerAsync(clinics, tenants, tenantId, scope.SingleClinicId, ct);
        return Result<SupplierStatementDocument>.Success(new SupplierStatementDocument(statement, issuer));
    }

    private static Result<SupplierStatementDocument> Fail(string code, string message)
        => Result<SupplierStatementDocument>.Failure(code, message);
}

public sealed class GetSupplierStatementQueryHandler(SupplierStatementReader reader)
    : IRequestHandler<GetSupplierStatementQuery, Result<SupplierStatementDto>>
{
    public async ValueTask<Result<SupplierStatementDto>> Handle(GetSupplierStatementQuery request, CancellationToken ct)
    {
        var read = await reader.ReadAsync(request.SupplierId, request.From, request.To, ct);
        return read.IsSuccess
            ? Result<SupplierStatementDto>.Success(read.Value!.Statement)
            : Result<SupplierStatementDto>.Failure(read.Error);
    }
}

public sealed class ExportSupplierStatementQueryHandler(SupplierStatementReader reader, TimeProvider timeProvider)
    : IRequestHandler<ExportSupplierStatementQuery, Result<RegisterExportResult>>
{
    public async ValueTask<Result<RegisterExportResult>> Handle(ExportSupplierStatementQuery request, CancellationToken ct)
    {
        var read = await reader.ReadAsync(request.SupplierId, request.From, request.To, ct);
        if (!read.IsSuccess)
            return Result<RegisterExportResult>.Failure(read.Error);

        var document = read.Value!;
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        return Result<RegisterExportResult>.Success(request.Format == RegisterExportFormat.Pdf
            ? new RegisterExportResult(SupplierStatementFiles.WritePdf(document, nowUtc), SupplierStatementFiles.FileName(document.Statement, "pdf"))
            : new RegisterExportResult(SupplierStatementFiles.WriteXlsx(document, nowUtc), SupplierStatementFiles.FileName(document.Statement, "xlsx")));
    }
}

/// <summary>
/// Tedarikçi ekstresi dosyaları (M5). PDF müşteri ekstresinin düzenidir (A4 dikey, özet, yürüyen bakiyeli tablo, başlık her sayfada);
/// Excel aynı satırları tek sayfada verir. Sütunlar: Tarih, İşlem, Açıklama, Belge No, Vade, Alış, Ödeme, Bakiye.
/// </summary>
internal static class SupplierStatementFiles
{
    public const string SheetName = "Ekstre";
    public const string Legend = "Bakiye artı ise tedarikçiye borcumuz, eksi ise alacağımızdır. Tutarlar Türk lirasıdır.";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Unit PageMargin = Unit.FromCentimeter(1.5);
    private static readonly Unit PortraitPageWidth = Unit.FromCentimeter(21.0);
    private static readonly Color HeaderShading = new(0xEE, 0xEE, 0xEE);
    private static readonly Color MutedText = new(0x55, 0x55, 0x55);

    private static readonly int[] LineWeights = [10, 8, 27, 11, 10, 11, 11, 12];

    /// <summary>Excel satırı; ilk satır açılış bakiyesidir (yalnız <c>from</c> verilmişse).</summary>
    internal sealed record Row(DateOnly Date, string Kind, string Description, string? DocumentNumber, DateOnly? DueDate, decimal? Purchase, decimal? Payment, decimal Balance);

    private static readonly IReadOnlyList<RegisterColumn<Row>> Columns =
    [
        RegisterColumn<Row>.CalendarDate(null, "Tarih", r => r.Date),
        RegisterColumn<Row>.Text(null, "İşlem", r => r.Kind),
        RegisterColumn<Row>.Text(null, "Açıklama", r => r.Description),
        RegisterColumn<Row>.Text(null, "Belge No", r => r.DocumentNumber),
        RegisterColumn<Row>.CalendarDate(null, "Vade", r => r.DueDate),
        RegisterColumn<Row>.Money(null, "Alış", r => r.Purchase),
        RegisterColumn<Row>.Money(null, "Ödeme", r => r.Payment),
        RegisterColumn<Row>.Money(null, "Bakiye", r => r.Balance),
    ];

    public static string FileName(SupplierStatementDto statement, string extension)
        => statement.From is { } from
            ? $"tedarikci-ekstresi-{from:yyyy-MM-dd}-{statement.To:yyyy-MM-dd}.{extension}"
            : $"tedarikci-ekstresi-{statement.To:yyyy-MM-dd}.{extension}";

    public static string PeriodText(SupplierStatementDto statement)
        => statement.From is { } from
            ? $"{Day(from)} – {Day(statement.To)}"
            : $"İlk hareketten {Day(statement.To)} tarihine kadar";

    /// <summary>Bakiye metni: artı borcumuz, eksi alacağımız (ör. <c>1.250,00 TL borcumuz</c>).</summary>
    public static string BalanceText(decimal balance)
        => balance switch
        {
            > 0 => $"{Money(balance)} TL borcumuz",
            < 0 => $"{Money(-balance)} TL alacağımız",
            _ => "0,00 TL",
        };

    public static IReadOnlyList<Row> Rows(SupplierStatementDto statement)
    {
        var rows = new List<Row>(statement.Lines.Count + 1);
        if (statement.From is { } from)
            rows.Add(new Row(from, string.Empty, "Açılış bakiyesi", null, null, null, null, statement.OpeningBalance));
        rows.AddRange(statement.Lines.Select(l => new Row(
            l.Date, SupplierLedger.KindLabel(l.Kind), l.Description, l.DocumentNumber, l.DueDate,
            l.PurchaseAmount == 0m ? null : l.PurchaseAmount, l.PaymentAmount == 0m ? null : l.PaymentAmount, l.Balance)));
        return rows;
    }

    public static byte[] WriteXlsx(SupplierStatementDocument document, DateTime generatedAtUtc)
    {
        var statement = document.Statement;
        using var wb = new XLWorkbook();
        RegisterXlsxWriter.AddSheet(wb, SheetName, Columns, Rows(statement),
        [
            "Tedarikçi Hesap Ekstresi",
            $"Düzenleyen: {document.Issuer.Name}",
            $"Tedarikçi: {statement.SupplierName}" + (statement.TaxIdentity is { } id ? $" (VKN/TCKN {id})" : string.Empty),
            $"Dönem: {PeriodText(statement)}",
            $"Alış: {Money(statement.PurchaseTotal)} TL · Ödeme: {Money(statement.PaymentTotal)} TL · Dönem sonu: {BalanceText(statement.ClosingBalance)}",
            $"Hazırlanma: {OperationDayBounds.ToLocal(generatedAtUtc).ToString("dd.MM.yyyy HH:mm", Turkish)} · {Legend}",
        ]);
        return RegisterXlsxWriter.Save(wb);
    }

    public static byte[] WritePdf(SupplierStatementDocument document, DateTime generatedAtUtc)
    {
        ReportPdfFonts.EnsureConfigured();
        var statement = document.Statement;

        var pdf = new Document();
        pdf.Info.Title = "Tedarikçi hesap ekstresi";
        pdf.Info.Author = "Vetinity";
        var normal = pdf.Styles[StyleNames.Normal]!;
        normal.Font.Name = ReportPdfFonts.FamilyName;
        normal.Font.Size = 8.5;

        var section = pdf.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.A4;
        setup.Orientation = Orientation.Portrait;
        setup.TopMargin = setup.BottomMargin = setup.LeftMargin = setup.RightMargin = PageMargin;
        setup.FooterDistance = Unit.FromCentimeter(0.7);

        var title = section.AddParagraph("Tedarikçi hesap ekstresi");
        title.Format.Font.Size = 14;
        title.Format.Font.Bold = true;
        title.Format.SpaceAfter = Unit.FromPoint(4);

        var issuer = section.AddParagraph(document.Issuer.Name);
        issuer.Format.Font.Bold = true;
        var contact = string.Join(" · ", new[] { document.Issuer.Phone, document.Issuer.Address }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (contact.Length > 0)
            Muted(section.AddParagraph(contact));

        var who = section.AddParagraph();
        who.Format.SpaceBefore = Unit.FromPoint(8);
        who.AddFormattedText("Tedarikçi: ", TextFormat.Bold);
        who.AddText(statement.TaxIdentity is { } id ? $"{statement.SupplierName} (VKN/TCKN {id})" : statement.SupplierName);
        var period = section.AddParagraph();
        period.AddFormattedText("Dönem: ", TextFormat.Bold);
        period.AddText(PeriodText(statement));
        period.Format.SpaceAfter = Unit.FromPoint(8);

        AddSummary(section, statement);
        AddLines(section, statement);

        var legend = section.AddParagraph(Legend);
        legend.Format.SpaceBefore = Unit.FromPoint(6);
        Muted(legend);

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 7;
        footer.Format.Font.Color = MutedText;
        footer.AddText($"Vetinity · Oluşturma: {OperationDayBounds.ToLocal(generatedAtUtc).ToString("dd.MM.yyyy HH:mm", Turkish)} · Sayfa ");
        footer.AddPageField();
        footer.AddText(" / ");
        footer.AddNumPagesField();

        var renderer = new PdfDocumentRenderer { Document = pdf };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    private static void AddSummary(Section section, SupplierStatementDto statement)
    {
        var table = NewTable(section, [25, 25, 25, 25]);
        var head = table.AddRow();
        head.Shading.Color = HeaderShading;
        head.Format.Font.Bold = true;
        string[] labels = ["Açılış bakiyesi", "Alış", "Ödeme", "Dönem sonu bakiyesi"];
        decimal[] values = [statement.OpeningBalance, statement.PurchaseTotal, statement.PaymentTotal, statement.ClosingBalance];
        var row = table.AddRow();
        for (var c = 0; c < labels.Length; c++)
        {
            head.Cells[c].AddParagraph(labels[c]);
            var text = c is 0 or 3 ? BalanceText(values[c]) : $"{Money(values[c])} TL";
            var cell = row.Cells[c].AddParagraph(text);
            if (c == 3)
                cell.Format.Font.Bold = true;
        }

        section.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
    }

    private static void AddLines(Section section, SupplierStatementDto statement)
    {
        var rows = Rows(statement);
        if (rows.Count == 0)
        {
            section.AddParagraph("Bu dönemde hareket yok.");
            return;
        }

        var table = NewTable(section, LineWeights);
        var head = table.AddRow();
        head.HeadingFormat = true;
        head.Shading.Color = HeaderShading;
        head.Format.Font.Bold = true;
        string[] titles = ["Tarih", "İşlem", "Açıklama", "Belge No", "Vade", "Alış", "Ödeme", "Bakiye"];
        for (var c = 0; c < titles.Length; c++)
        {
            var p = head.Cells[c].AddParagraph(titles[c]);
            if (c >= 5)
                p.Format.Alignment = ParagraphAlignment.Right;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var row = table.AddRow();
            row.Format.Font.Bold = statement.From is not null && i == 0;
            row.Cells[0].AddParagraph(Day(r.Date));
            row.Cells[1].AddParagraph(r.Kind);
            row.Cells[2].AddParagraph(r.Description);
            row.Cells[3].AddParagraph(r.DocumentNumber ?? string.Empty);
            row.Cells[4].AddParagraph(r.DueDate is { } due ? Day(due) : string.Empty);
            Right(row.Cells[5].AddParagraph(r.Purchase is { } p ? Money(p) : string.Empty));
            Right(row.Cells[6].AddParagraph(r.Payment is { } q ? Money(q) : string.Empty));
            Right(row.Cells[7].AddParagraph(Money(r.Balance)));
        }

        if (statement.Lines.Count == 0)
        {
            var empty = table.AddRow();
            empty.Cells[0].MergeRight = LineWeights.Length - 1;
            Muted(empty.Cells[0].AddParagraph("Bu dönemde hareket yok."));
        }
    }

    private static Table NewTable(Section section, int[] weights)
    {
        var table = section.AddTable();
        table.Borders.Width = 0.25;
        table.Borders.Color = Colors.Gray;
        table.LeftPadding = table.RightPadding = Unit.FromPoint(3);
        table.TopPadding = table.BottomPadding = Unit.FromPoint(2);
        var usable = PortraitPageWidth.Point - (2 * PageMargin.Point);
        var total = weights.Sum();
        foreach (var weight in weights)
            table.AddColumn(Unit.FromPoint(usable * weight / total));
        return table;
    }

    private static void Right(Paragraph paragraph) => paragraph.Format.Alignment = ParagraphAlignment.Right;

    private static void Muted(Paragraph paragraph)
    {
        paragraph.Format.Font.Size = 8;
        paragraph.Format.Font.Color = MutedText;
    }

    private static string Money(decimal value) => value.ToString("#,##0.00", Turkish);

    private static string Day(DateOnly day) => day.ToString("dd.MM.yyyy", Turkish);
}

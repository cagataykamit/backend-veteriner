using System.Globalization;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Reports.Pdf;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace Backend.Veteriner.Application.Clients.Statements;

/// <summary>
/// Hesap ekstresi PDF'i (M4): A4 dikey; düzenleyen ve müşteri, dönem, özet (açılış, borç, alacak, dönem sonu), yürüyen bakiyeli
/// satır tablosu (başlık her sayfada), eski program bilgi notu. Yazı tipi ve altbilgi rapor PDF'iyle aynıdır (REPORT-007).
/// </summary>
internal static class ClientStatementPdfWriter
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Unit PageMargin = Unit.FromCentimeter(1.5);
    private static readonly Unit PortraitPageWidth = Unit.FromCentimeter(21.0);
    private static readonly Color HeaderShading = new(0xEE, 0xEE, 0xEE);
    private static readonly Color MutedText = new(0x55, 0x55, 0x55);

    /// <summary>Tarih, İşlem, Açıklama, Borç, Alacak, Bakiye sütun oranları.</summary>
    private static readonly int[] LineWeights = [11, 10, 37, 14, 14, 14];

    public static string FileName(ClientStatementDto statement)
        => statement.From is { } from
            ? $"hesap-ekstresi-{from:yyyy-MM-dd}-{statement.To:yyyy-MM-dd}.pdf"
            : $"hesap-ekstresi-{statement.To:yyyy-MM-dd}.pdf";

    public static string PeriodText(ClientStatementDto statement)
        => statement.From is { } from
            ? $"{Day(from)} – {Day(statement.To)}"
            : $"İlk hareketten {Day(statement.To)} tarihine kadar";

    /// <summary>Bakiye metni: artı borç, eksi alacak (ör. <c>1.250,00 TL borç</c>).</summary>
    public static string BalanceText(decimal balance)
        => balance switch
        {
            > 0 => $"{Money(balance)} TL borç",
            < 0 => $"{Money(-balance)} TL alacak",
            _ => "0,00 TL",
        };

    public static byte[] Write(ClientStatementDocument document, DateTime generatedAtUtc)
    {
        ReportPdfFonts.EnsureConfigured();
        var statement = document.Statement;

        var pdf = new Document();
        pdf.Info.Title = "Hesap ekstresi";
        pdf.Info.Author = "Vetinity";
        var normal = pdf.Styles[StyleNames.Normal]!;
        normal.Font.Name = ReportPdfFonts.FamilyName;
        normal.Font.Size = 9;

        var section = pdf.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.A4;
        setup.Orientation = Orientation.Portrait;
        setup.TopMargin = setup.BottomMargin = setup.LeftMargin = setup.RightMargin = PageMargin;
        setup.FooterDistance = Unit.FromCentimeter(0.7);

        var title = section.AddParagraph("Hesap ekstresi");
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
        who.AddFormattedText("Müşteri: ", TextFormat.Bold);
        who.AddText(statement.ClientName);
        var period = section.AddParagraph();
        period.AddFormattedText("Dönem: ", TextFormat.Bold);
        period.AddText(PeriodText(statement));
        period.Format.SpaceAfter = Unit.FromPoint(8);

        AddSummary(section, statement);
        AddLines(section, statement);

        var legend = section.AddParagraph("Bakiye artı ise borç, eksi ise alacaktır. Tutarlar Türk lirasıdır.");
        legend.Format.SpaceBefore = Unit.FromPoint(6);
        Muted(legend);

        if (statement.LegacyEntries.Count > 0)
            Muted(section.AddParagraph(LegacyNote(statement.LegacyEntries)));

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

    /// <summary>Eski program hareketleri notu (bakiyeye katılmaz); PDF ve panel aynı metni kullanır.</summary>
    public static string LegacyNote(ClientStatementLegacyEntriesDto legacy)
    {
        var range = legacy.FirstOccurredOn is { } first && legacy.LastOccurredOn is { } last
            ? first == last ? $"{Day(first)}; " : $"{Day(first)} – {Day(last)}; "
            : string.Empty;
        return $"Eski programdan aktarılan {legacy.Count} hesap hareketi ({range}borç {Money(legacy.DebitTotal)} TL, " +
               $"tahsilat {Money(legacy.CreditTotal)} TL) bu ekstrenin bakiyesine katılmaz; yalnız bilgi içindir.";
    }

    private static void AddSummary(Section section, ClientStatementDto statement)
    {
        var table = NewTable(section, [25, 25, 25, 25]);
        var head = table.AddRow();
        head.Shading.Color = HeaderShading;
        head.Format.Font.Bold = true;
        string[] labels = ["Açılış bakiyesi", "Borç", "Alacak", "Dönem sonu bakiyesi"];
        decimal[] values = [statement.OpeningBalance, statement.DebitTotal, statement.CreditTotal, statement.ClosingBalance];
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

    private static void AddLines(Section section, ClientStatementDto statement)
    {
        if (statement.Lines.Count == 0 && statement.From is null)
        {
            section.AddParagraph("Bu dönemde hareket yok.");
            return;
        }

        var table = NewTable(section, LineWeights);
        var head = table.AddRow();
        head.HeadingFormat = true;
        head.Shading.Color = HeaderShading;
        head.Format.Font.Bold = true;
        string[] titles = ["Tarih", "İşlem", "Açıklama", "Borç", "Alacak", "Bakiye"];
        for (var c = 0; c < titles.Length; c++)
        {
            var p = head.Cells[c].AddParagraph(titles[c]);
            if (c >= 3)
                p.Format.Alignment = ParagraphAlignment.Right;
        }

        if (statement.From is { } from)
            AddRow(table, Day(from), string.Empty, "Açılış bakiyesi", null, null, statement.OpeningBalance, bold: true);

        foreach (var line in statement.Lines)
        {
            var description = line.PetName is { Length: > 0 } pet ? $"{line.Description} · {pet}" : line.Description;
            if (line.DueDate is { } due)
                description += $" · Vade {Day(due)}";
            AddRow(
                table,
                Day(OperationDayBounds.ToLocalDate(line.OccurredAtUtc)),
                ClientStatementLedger.KindLabel(line.Kind),
                description,
                line.Debit == 0 ? null : line.Debit,
                line.Credit == 0 ? null : line.Credit,
                line.Balance,
                bold: false);
        }

        if (statement.Lines.Count == 0)
        {
            var empty = table.AddRow();
            empty.Cells[0].MergeRight = LineWeights.Length - 1;
            Muted(empty.Cells[0].AddParagraph("Bu dönemde hareket yok."));
        }
    }

    private static void AddRow(Table table, string day, string kind, string description, decimal? debit, decimal? credit, decimal balance, bool bold)
    {
        var row = table.AddRow();
        row.Format.Font.Bold = bold;
        row.Cells[0].AddParagraph(day);
        row.Cells[1].AddParagraph(kind);
        row.Cells[2].AddParagraph(description);
        Right(row.Cells[3].AddParagraph(debit is { } d ? Money(d) : string.Empty));
        Right(row.Cells[4].AddParagraph(credit is { } c ? Money(c) : string.Empty));
        Right(row.Cells[5].AddParagraph(Money(balance)));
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

using Backend.Veteriner.Application.Common.Time;
using ClosedXML.Excel;

namespace Backend.Veteriner.Application.Reports.Registers;

/// <summary>
/// Defter XLSX üretimi: gruplu sütunlarda iki katmanlı başlık (aynı gruptaki bitişik sütunlar birleştirilir),
/// biçimli tarih/sayı hücreleri, sabit başlık, filtre, sütun genişliği üst sınırı. Sütunlar yalnız
/// <see cref="RegisterColumn{TRow}"/> listesinden gelir.
/// </summary>
internal static class RegisterXlsxWriter
{
    private const double MaxColumnWidth = 55;

    public static byte[] WriteWorkbook<TRow>(string sheetName, IReadOnlyList<RegisterColumn<TRow>> columns, IEnumerable<TRow> rows)
    {
        using var wb = new XLWorkbook();
        AddSheet(wb, sheetName, columns, rows);
        return Save(wb);
    }

    /// <summary>
    /// Çalışma kitabına bir sayfa ekler (çok sayfalı dosya, ör. muhasebeci dökümü). <paramref name="preamble"/> tablonun üstündeki bilgi
    /// satırlarıdır (ilki kalın, ardından bir boş satır); sütun genişliğine katılmaz, sabit satırlar başlığa kadar uzar.
    /// </summary>
    public static void AddSheet<TRow>(
        XLWorkbook wb, string sheetName, IReadOnlyList<RegisterColumn<TRow>> columns, IEnumerable<TRow> rows, IReadOnlyList<string>? preamble = null)
    {
        var ws = wb.Worksheets.Add(sheetName);

        var headerRows = WriteHeader(ws, columns);

        var rowIdx = headerRows + 1;
        foreach (var row in rows)
        {
            for (var c = 0; c < columns.Count; c++)
                WriteCell(ws.Cell(rowIdx, c + 1), columns[c], row);
            rowIdx++;
        }

        var lastRow = Math.Max(rowIdx - 1, headerRows);
        if (rowIdx > headerRows + 1)
            ws.Range(headerRows, 1, lastRow, columns.Count).SetAutoFilter();

        for (var col = 1; col <= columns.Count; col++)
        {
            ws.Column(col).AdjustToContents(headerRows, lastRow);
            if (ws.Column(col).Width > MaxColumnWidth)
                ws.Column(col).Width = MaxColumnWidth;
        }

        var offset = 0;
        if (preamble is { Count: > 0 })
        {
            // Tablo (birleşik başlık ve filtre dahil) aşağı kayar.
            offset = preamble.Count + 1;
            ws.Row(1).InsertRowsAbove(offset);
            for (var i = 0; i < preamble.Count; i++)
                ws.Cell(i + 1, 1).Value = preamble[i];
            ws.Cell(1, 1).Style.Font.Bold = true;
        }

        ws.SheetView.FreezeRows(offset + headerRows);
    }

    public static byte[] Save(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Başlık satırı sayısını döner (1 veya gruplu ise 2).</summary>
    private static int WriteHeader<TRow>(IXLWorksheet ws, IReadOnlyList<RegisterColumn<TRow>> columns)
    {
        var grouped = columns.Any(c => c.Group is not null);
        var headerRows = grouped ? 2 : 1;

        for (var c = 0; c < columns.Count; c++)
        {
            var column = columns[c];
            var detail = ws.Cell(headerRows, c + 1);
            detail.Value = column.Header;
            detail.Style.Font.Bold = true;

            if (!grouped)
                continue;

            if (column.Group is null)
            {
                // Grupsuz sütun iki başlık satırını kaplar.
                ws.Range(1, c + 1, 2, c + 1).Merge();
                ws.Cell(1, c + 1).Value = column.Header;
                ws.Cell(1, c + 1).Style.Font.Bold = true;
            }
            else if (c == 0 || columns[c - 1].Group != column.Group)
            {
                var span = 1;
                while (c + span < columns.Count && columns[c + span].Group == column.Group)
                    span++;

                var top = ws.Range(1, c + 1, 1, c + span);
                top.Merge();
                top.Value = column.Group;
                top.Style.Font.Bold = true;
                top.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }
        }

        return headerRows;
    }

    private static void WriteCell<TRow>(IXLCell cell, RegisterColumn<TRow> column, TRow row)
    {
        switch (column.Value(row))
        {
            case null:
                break;
            case DateTime utc:
                // Excel hücresi: yerel duvar saati (timezone bilgisi hücrede yok)
                cell.Value = OperationDayBounds.ToLocalDate(utc).ToDateTime(TimeOnly.MinValue);
                cell.Style.DateFormat.Format = "dd.MM.yyyy";
                break;
            case DateOnly day:
                cell.Value = day.ToDateTime(TimeOnly.MinValue);
                cell.Style.DateFormat.Format = "dd.MM.yyyy";
                break;
            case LocalDateTime time:
                cell.Value = OperationDayBounds.ToLocal(time.Utc);
                cell.Style.DateFormat.Format = "dd.MM.yyyy HH:mm";
                break;
            case MoneyAmount money:
                cell.Value = money.Value;
                cell.Style.NumberFormat.Format = "#,##0.00";
                break;
            case decimal number:
                cell.Value = number;
                cell.Style.NumberFormat.Format = "#,##0.###";
                break;
            case var other:
                cell.Value = other.ToString();
                break;
        }
    }
}

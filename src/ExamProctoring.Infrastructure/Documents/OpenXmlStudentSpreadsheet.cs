using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ExamProctoring.Application.Accounts.Import;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Infrastructure.Documents;

// Reads the first worksheet of an .xlsx workbook for the student import, and writes the import template. Works on an
// in-memory copy; the package is opened read-only with a cap on the unpacked size of each part, so a small file cannot
// expand into a huge one. Rows are read with the streaming reader. Cell values are never logged.
public sealed class OpenXmlStudentSpreadsheet(ILogger<OpenXmlStudentSpreadsheet> logger) : IStudentSpreadsheet
{
    public const long MaxCharactersInPart = 20_000_000;
    private const int MaxColumns = 50;

    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    public SpreadsheetTable? Read(byte[] content, int maxRows)
    {
        if (content.Length < ZipSignature.Length || !content.AsSpan(0, ZipSignature.Length).SequenceEqual(ZipSignature))
            return null;

        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var document = SpreadsheetDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = MaxCharactersInPart });
            var workbook = document.WorkbookPart;
            var firstSheet = workbook?.Workbook?.Sheets?.Elements<Sheet>().FirstOrDefault();
            if (workbook is null || firstSheet?.Id?.Value is not { } relationshipId
                || workbook.GetPartById(relationshipId) is not WorksheetPart worksheet)
                return null;

            var shared = workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>().Select(i => i.InnerText).ToList() ?? [];

            List<string>? headers = null;
            var rows = new List<SpreadsheetRow>();
            using var reader = OpenXmlReader.Create(worksheet);
            while (reader.Read())
            {
                if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
                    continue;

                var row = (Row)reader.LoadCurrentElement()!;
                var rowNumber = (int)(row.RowIndex?.Value ?? (uint)((headers is null ? 0 : rows.Count + 1) + 1));
                var cells = ReadCells(row, shared);
                if (headers is null)
                {
                    if (cells.All(string.IsNullOrWhiteSpace))
                        continue;
                    headers = cells;
                    continue;
                }

                if (cells.All(string.IsNullOrWhiteSpace))
                    continue;
                if (rows.Count >= maxRows)
                    return new SpreadsheetTable(headers, rows, TooManyRows: true);
                rows.Add(new SpreadsheetRow(rowNumber, cells));
            }

            return new SpreadsheetTable(headers ?? [], rows, TooManyRows: false);
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or IOException or System.Xml.XmlException
            or InvalidOperationException or ArgumentException or FormatException)
        {
            logger.LogInformation("A student import file could not be read as a workbook ({Error}).", ex.GetType().Name);
            return null;
        }
    }

    // The per-course import template (Phase 11, TL-B): Student Name, Academic ID, National ID. The three columns use the
    // Text number format ("@"), so Excel keeps leading zeros and does not turn a 14-digit National ID into 2.98E+13.
    public byte[] Template()
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            AddTextStyle(workbook);
            var sheets = workbook.Workbook.AppendChild(new Sheets());

            AddSheet(workbook, sheets, 1, "Students", [["Student Name", "Academic ID", "National ID"]], textColumns: 3);
            AddSheet(workbook, sheets, 2, "Instructions",
            [
                ["Examora student import (one course per file)"],
                ["1. Fill one student per row on the Students sheet, starting at row 2. Keep the header row."],
                ["2. Student Name, Academic ID and National ID are required. Keep the columns as Text so leading zeros are not lost."],
                ["3. The university email is created from the Academic ID. A student who already has an account is enrolled, not created again."],
                ["4. Upload the file from the course page, check the preview, then confirm. Nothing is imported while any row has an error."],
                ["5. Rows that do not match an existing account safely (for example a different name) are held for review and change nothing."],
                ["6. New students receive an email that tells them how to sign in for the first time."],
                [$"7. At most {StudentImportRequest.MaxRows} students and {StudentImportRequest.MaxFileBytes / (1024 * 1024)} MB per file."],
            ]);
            workbook.Workbook.Save();
        }

        return stream.ToArray();
    }

    // Cell format 1 is the built-in Text format (number format 49, "@").
    private const uint TextStyleIndex = 1;

    private static void AddTextStyle(WorkbookPart workbook)
    {
        var styles = workbook.AddNewPart<WorkbookStylesPart>();
        styles.Stylesheet = new Stylesheet(
            new Fonts(new Font()) { Count = 1 },
            new Fills(new Fill(new PatternFill { PatternType = PatternValues.None }), new Fill(new PatternFill { PatternType = PatternValues.Gray125 })) { Count = 2 },
            new Borders(new Border()) { Count = 1 },
            new CellFormats(
                new CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0 },
                new CellFormat { NumberFormatId = 49, FontId = 0, FillId = 0, BorderId = 0, ApplyNumberFormat = true }) { Count = 2 });
        styles.Stylesheet.Save();
    }

    private static void AddSheet(WorkbookPart workbook, Sheets sheets, uint id, string name, string[][] rows, int textColumns = 0)
    {
        var part = workbook.AddNewPart<WorksheetPart>();
        var data = new SheetData();
        for (var r = 0; r < rows.Length; r++)
        {
            var row = new Row { RowIndex = (uint)(r + 1) };
            for (var c = 0; c < rows[r].Length; c++)
                row.Append(new Cell
                {
                    CellReference = $"{(char)('A' + c)}{r + 1}",
                    DataType = CellValues.InlineString,
                    InlineString = new InlineString(new Text(rows[r][c])),
                    StyleIndex = c < textColumns ? TextStyleIndex : null,
                });
            data.Append(row);
        }

        part.Worksheet = textColumns > 0
            ? new Worksheet(
                new Columns(new Column { Min = 1, Max = (uint)textColumns, Width = 24, CustomWidth = true, Style = TextStyleIndex }),
                data)
            : new Worksheet(data);
        sheets.Append(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = id, Name = name });
    }

    // The row's cells by column (A = 0), as text. Missing cells are empty strings.
    private static List<string> ReadCells(Row row, List<string> shared)
    {
        var cells = new List<string>();
        var next = 0;
        foreach (var cell in row.Elements<Cell>())
        {
            var column = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : next;
            if (column < 0 || column >= MaxColumns)
                continue;
            while (cells.Count < column)
                cells.Add(string.Empty);
            var value = CellText(cell, shared);
            if (cells.Count == column)
                cells.Add(value);
            else
                cells[column] = value;
            next = column + 1;
        }

        return cells;
    }

    private static string CellText(Cell cell, List<string> shared)
    {
        if (cell.DataType?.Value == CellValues.InlineString)
            return cell.InlineString?.InnerText ?? string.Empty;

        var raw = cell.CellValue?.Text ?? string.Empty;
        if (cell.DataType?.Value == CellValues.SharedString)
            return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < shared.Count
                ? shared[index]
                : string.Empty;
        if (cell.DataType?.Value == CellValues.Boolean)
            return raw == "1" ? "TRUE" : "FALSE";
        return raw;
    }

    // "A1" -> 0, "B7" -> 1, "AA3" -> 26.
    private static int ColumnIndex(string reference)
    {
        var index = 0;
        var letters = 0;
        foreach (var ch in reference)
        {
            if (ch is >= 'A' and <= 'Z')
                index = index * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z')
                index = index * 26 + (ch - 'a' + 1);
            else
                break;
            if (++letters > 3)
                return -1;
        }

        return letters == 0 ? -1 : index - 1;
    }
}

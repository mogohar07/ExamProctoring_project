namespace ExamProctoring.Application.Accounts.Import;

// Reads and writes the Excel (.xlsx) workbook used to import students. Implemented with DocumentFormat.OpenXml in
// Infrastructure. Nothing is stored and no cell content is logged.
public interface IStudentSpreadsheet
{
    // The first worksheet as text cells. Null when the file is not a readable .xlsx workbook.
    SpreadsheetTable? Read(byte[] content, int maxRows);

    // An empty template with the header row and a second sheet with instructions.
    byte[] Template();
}

// Header cells of row 1 and the data rows after it. Row numbers are the worksheet's own (row 2 is the first data row).
public sealed record SpreadsheetTable(IReadOnlyList<string> Headers, IReadOnlyList<SpreadsheetRow> Rows, bool TooManyRows);

public sealed record SpreadsheetRow(int RowNumber, IReadOnlyList<string> Cells)
{
    public string Cell(int index) => index >= 0 && index < Cells.Count ? Cells[index] : string.Empty;

    public bool IsBlank => Cells.All(string.IsNullOrWhiteSpace);
}

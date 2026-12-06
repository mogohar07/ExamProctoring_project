using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Builds small .xlsx workbooks for the student import tests. Odd rows use the shared string table and even rows inline
// strings, so both ways Excel stores text are read. A null cell is left out (a gap in the row).
public static class XlsxBuilder
{
    public static byte[] Build(params string?[][] rows)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var sharedPart = workbook.AddNewPart<SharedStringTablePart>();
            sharedPart.SharedStringTable = new SharedStringTable();
            var shared = new List<string>();

            var sheetPart = workbook.AddNewPart<WorksheetPart>();
            var data = new SheetData();
            for (var r = 0; r < rows.Length; r++)
            {
                var row = new Row { RowIndex = (uint)(r + 1) };
                for (var c = 0; c < rows[r].Length; c++)
                {
                    if (rows[r][c] is not { } text)
                        continue;
                    var reference = $"{(char)('A' + c)}{r + 1}";
                    if (r % 2 == 0)
                    {
                        shared.Add(text);
                        row.Append(new Cell { CellReference = reference, DataType = CellValues.SharedString, CellValue = new CellValue((shared.Count - 1).ToString()) });
                    }
                    else
                    {
                        row.Append(new Cell { CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new Text(text)) });
                    }
                }

                data.Append(row);
            }

            foreach (var text in shared)
                sharedPart.SharedStringTable.Append(new SharedStringItem(new Text(text)));
            sheetPart.Worksheet = new Worksheet(data);
            var sheets = workbook.Workbook.AppendChild(new Sheets());
            sheets.Append(new Sheet { Id = workbook.GetIdOfPart(sheetPart), SheetId = 1, Name = "Students" });
            workbook.Workbook.Save();
        }

        return stream.ToArray();
    }
}

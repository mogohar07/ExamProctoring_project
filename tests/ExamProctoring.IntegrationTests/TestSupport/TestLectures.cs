using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Lecture files built in memory for the practice tests (no binary fixtures in the repository).
internal static class TestLectures
{
    // About 1,000 characters of lecture text, with an optional marker for FakePracticeGenerator.
    public static string[] Lines(string topic, string marker = "") =>
    [
        $"{topic} {marker}".Trim(),
        "Normalization organises the columns and tables of a relational database to reduce redundancy.",
        "First normal form requires atomic values: each column holds a single value of one type.",
        "Second normal form removes partial dependencies on a composite primary key.",
        "Third normal form removes transitive dependencies between non-key attributes.",
        "Boyce-Codd normal form requires every determinant to be a candidate key.",
        "Denormalization trades some redundancy for faster reads in reporting databases.",
        "A functional dependency X -> Y means each value of X determines exactly one value of Y.",
        "Anomalies of insertion, update and deletion are the reason normalization exists.",
        "Lossless decomposition guarantees the original table can be rebuilt with joins.",
        "Dependency preservation means every dependency can be checked without a join.",
    ];

    public static byte[] Pdf(IEnumerable<string> lines, int pages = 1)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var all = lines.ToList();
        for (var p = 0; p < pages; p++)
        {
            var page = builder.AddPage(595, 842);
            var y = 800.0;
            foreach (var line in p == 0 ? all : [$"Page {p + 1}"])
            {
                page.AddText(line, 10, new PdfPoint(40, y), font);
                y -= 16;
            }
        }

        return builder.Build();
    }

    public static byte[] Docx(IEnumerable<string> lines) => new DocxBuilder().Paragraphs([.. lines]).Build();

    public static byte[] MacroDocx(IEnumerable<string> lines) =>
        new DocxBuilder().Paragraphs([.. lines]).Build(WordprocessingDocumentType.MacroEnabledDocument);
}

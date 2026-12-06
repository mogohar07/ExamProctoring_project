using System.Diagnostics;
using System.Text;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Exams.Import;
using ExamProctoring.Application.Practice;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace ExamProctoring.Infrastructure.Practice;

// Reads the text of a lecture file in memory: PDF with PdfPig (text layer only, no OCR), Word .docx with the same
// checked reader as the exam import (ZIP-bomb and macro checks). The type comes from the content. Reading stops at the
// page limit, at maxCharacters, or after ReadTimeout. Nothing is stored; only exception types are logged.
public sealed class LectureTextExtractor(IDocxTextExtractor docx, ILogger<LectureTextExtractor> logger) : ILectureTextExtractor
{
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    public LectureTextResult Extract(byte[] content, int maxPdfPages, int maxCharacters, CancellationToken ct)
    {
        if (IsPdf(content))
            return ReadPdf(content, maxPdfPages, maxCharacters, ct);
        if (content.AsSpan().StartsWith(ZipSignature))
            return ReadDocx(content, maxCharacters, ct);
        // Anything else, including an old .doc and a password-protected .docx (Office wraps both in its compound format).
        return LectureTextResult.Fail(LectureTextResult.Unsupported);
    }

    // The PDF header may follow a little junk (the specification allows it within the first 1024 bytes).
    private static bool IsPdf(byte[] content) =>
        content.AsSpan(0, Math.Min(content.Length, 1024)).IndexOf(PdfSignature) >= 0;

    private LectureTextResult ReadPdf(byte[] content, int maxPages, int maxCharacters, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            using var document = PdfDocument.Open(content, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            if (document.NumberOfPages > maxPages)
                return LectureTextResult.Fail(LectureTextResult.TooManyPages, LectureTextResult.Pdf);

            var text = new StringBuilder();
            var pagesRead = 0;
            while (pagesRead < document.NumberOfPages && text.Length < maxCharacters)
            {
                ct.ThrowIfCancellationRequested();
                if (clock.Elapsed > ReadTimeout)
                    return LectureTextResult.Fail(LectureTextResult.Unreadable, LectureTextResult.Pdf);
                var page = document.GetPage(++pagesRead);
                text.Append(ContentOrderTextExtractor.GetText(page)).Append("\n\n");
            }

            return new LectureTextResult(LectureTextResult.Pdf, text.ToString(), null, Incomplete: pagesRead < document.NumberOfPages);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Damaged, encrypted with a password, or using features PdfPig cannot read. The message is not logged: it
            // could quote file content.
            logger.LogInformation("A lecture PDF could not be read ({ExceptionType}).", exception.GetType().Name);
            return LectureTextResult.Fail(LectureTextResult.Unreadable, LectureTextResult.Pdf);
        }
    }

    private LectureTextResult ReadDocx(byte[] content, int maxCharacters, CancellationToken ct)
    {
        using var stream = new MemoryStream(content, writable: false);
        var result = docx.Read(stream, ct);
        if (result.Failure is { } failure)
        {
            logger.LogInformation("A lecture Word file could not be read ({Failure}).", failure);
            return LectureTextResult.Fail(failure == DocxReadFailure.Unsupported ? LectureTextResult.Unsupported : LectureTextResult.Unreadable);
        }

        // Paragraph lines in reading order; the text of tables is kept, images and equations are skipped.
        var text = new StringBuilder();
        var itemsRead = 0;
        foreach (var item in result.Items)
        {
            if (text.Length >= maxCharacters)
                break;
            itemsRead++;
            if (item.Text is { } line)
                text.Append(line).Append('\n');
            foreach (var cellText in item.UnsupportedText)
                text.Append(cellText).Append('\n');
        }

        return new LectureTextResult(LectureTextResult.Docx, text.ToString(), null, Incomplete: itemsRead < result.Items.Count);
    }
}

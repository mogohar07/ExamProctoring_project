using System.Globalization;
using System.Text;

namespace ExamProctoring.Application.Proctoring;

// Anti-collusion (FR-31, architecture §2.6): a server-side text-similarity check, not an external AI service. Each answer
// becomes a set of overlapping word sequences ("shingles"); two answers are compared with the Jaccard index of their sets
// (shared shingles / all distinct shingles). Arabic text is normalized first (diacritics, tatweel and letter variants),
// so the same words written slightly differently still match. Very short answers are skipped because short answers are
// often alike by chance (a documented limitation). The result is advisory: it never changes a grade.
public static class CollusionAnalyzer
{
    public sealed record Answer(Guid AttemptId, string Text);

    public sealed record SimilarPair(Guid AttemptAId, Guid AttemptBId, int SimilarityPercent);

    // The answer split into normalized words: lower case, Arabic diacritics and tatweel removed, alef/yeh/teh marbuta
    // variants unified, and anything that is not a letter or digit treated as a separator.
    public static IReadOnlyList<string> Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        var builder = new StringBuilder(text.Length);
        foreach (var raw in text.Normalize(NormalizationForm.FormC))
        {
            var c = char.ToLowerInvariant(raw);
            if (IsArabicMark(c))
                continue;
            c = c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                _ => c,
            };
            builder.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    // Jaccard similarity (0-1) of the two answers' word shingles. Answers shorter than the shingle size are compared
    // word by word.
    public static double Similarity(IReadOnlyList<string> a, IReadOnlyList<string> b, int shingleSize)
    {
        var size = Math.Max(1, Math.Min(shingleSize, Math.Min(a.Count, b.Count)));
        var left = Shingles(a, size);
        var right = Shingles(b, size);
        if (left.Count == 0 || right.Count == 0)
            return 0;

        var shared = left.Count(right.Contains);
        return (double)shared / (left.Count + right.Count - shared);
    }

    // Every pair of answers to one question whose similarity reaches the threshold, most similar first. Answers with
    // fewer than minWords words are left out. Each pair is reported once, in the order the answers were given.
    public static IReadOnlyList<SimilarPair> FindPairs(IReadOnlyList<Answer> answers, int thresholdPercent, int minWords, int shingleSize)
    {
        var prepared = answers
            .Select(a => (a.AttemptId, Words: Words(a.Text)))
            .Where(a => a.Words.Count >= minWords)
            .ToList();

        var pairs = new List<SimilarPair>();
        for (var i = 0; i < prepared.Count; i++)
        {
            for (var j = i + 1; j < prepared.Count; j++)
            {
                var percent = (int)Math.Floor(Similarity(prepared[i].Words, prepared[j].Words, shingleSize) * 100);
                if (percent >= thresholdPercent)
                    pairs.Add(new SimilarPair(prepared[i].AttemptId, prepared[j].AttemptId, percent));
            }
        }

        return pairs.OrderByDescending(p => p.SimilarityPercent).ToList();
    }

    // How many answers are long enough to be compared.
    public static int ComparableCount(IEnumerable<Answer> answers, int minWords) => answers.Count(a => Words(a.Text).Count >= minWords);

    private static HashSet<string> Shingles(IReadOnlyList<string> words, int size)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + size <= words.Count; i++)
            set.Add(string.Join(' ', words.Skip(i).Take(size)));
        return set;
    }

    // Harakat, tanween, shadda, sukun, superscript alef and the tatweel.
    private static bool IsArabicMark(char c) =>
        c is >= 'ً' and <= 'ٟ' || c == 'ٰ' || c == 'ـ'
        || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
}

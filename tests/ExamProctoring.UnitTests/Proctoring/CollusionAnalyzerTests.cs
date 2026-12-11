using ExamProctoring.Application.Proctoring;

namespace ExamProctoring.UnitTests.Proctoring;

public sealed class CollusionAnalyzerTests
{
    private const string Essay =
        "Normalization organizes the columns and tables of a relational database to reduce redundancy and improve data integrity across the whole schema";

    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    [Fact]
    public void Words_IgnoreCasePunctuationAndSpacing()
    {
        Assert.Equal(["select", "x", "from", "t"], CollusionAnalyzer.Words("  SELECT x,\n FROM   t; "));
        Assert.Empty(CollusionAnalyzer.Words("   "));
        Assert.Empty(CollusionAnalyzer.Words(null));
    }

    [Fact]
    public void Words_NormalizeArabicDiacriticsTatweelAndLetterVariants()
    {
        // "الإجابةُ الصحيحـــة" and "الاجابه الصحيحه" are the same words written differently.
        Assert.Equal(CollusionAnalyzer.Words("الاجابه الصحيحه"), CollusionAnalyzer.Words("الإجابةُ الصحيحـــة"));
        Assert.Equal(["علي", "مبني"], CollusionAnalyzer.Words("عَلى مَبنى"));
    }

    [Fact]
    public void IdenticalAnswers_Are100Percent_AndUnrelatedOnes0()
    {
        var words = CollusionAnalyzer.Words(Essay);
        Assert.Equal(1.0, CollusionAnalyzer.Similarity(words, words, 3));
        Assert.Equal(0.0, CollusionAnalyzer.Similarity(words, CollusionAnalyzer.Words("Indexes speed up reads at the cost of slower writes and extra storage space"), 3));
    }

    [Fact]
    public void ACopyWithASmallEdit_StaysVerySimilar()
    {
        var edited = Essay.Replace("improve", "increase", StringComparison.Ordinal);
        var similarity = CollusionAnalyzer.Similarity(CollusionAnalyzer.Words(Essay), CollusionAnalyzer.Words(edited), 3);
        Assert.InRange(similarity, 0.7, 0.99);
    }

    [Fact]
    public void FindPairs_ReportsOnlyPairsAtTheThreshold_MostSimilarFirst()
    {
        var answers = new[]
        {
            new CollusionAnalyzer.Answer(A, Essay),
            new CollusionAnalyzer.Answer(B, Essay.ToUpperInvariant() + "!"),
            new CollusionAnalyzer.Answer(C, "Indexes speed up reads at the cost of slower writes, extra storage space and more work for every insert"),
        };

        var pair = Assert.Single(CollusionAnalyzer.FindPairs(answers, thresholdPercent: 80, minWords: 5, shingleSize: 3));
        Assert.Equal((A, B, 100), (pair.AttemptAId, pair.AttemptBId, pair.SimilarityPercent));
    }

    [Fact]
    public void FindPairs_SkipsShortAndEmptyAnswers()
    {
        var answers = new[]
        {
            new CollusionAnalyzer.Answer(A, "Third normal form."),
            new CollusionAnalyzer.Answer(B, "Third normal form."),
            new CollusionAnalyzer.Answer(C, ""),
        };

        Assert.Empty(CollusionAnalyzer.FindPairs(answers, thresholdPercent: 80, minWords: 15, shingleSize: 3));
        Assert.Equal(0, CollusionAnalyzer.ComparableCount(answers, 15));
        Assert.Equal(2, CollusionAnalyzer.ComparableCount(answers, 1));
    }

    [Theory]
    [InlineData(80, 15, 3, true)]
    [InlineData(49, 15, 3, false)]
    [InlineData(101, 15, 3, false)]
    [InlineData(80, 0, 3, false)]
    [InlineData(80, 15, 11, false)]
    public void Options_AreValidatedWithinRange(int threshold, int minWords, int shingle, bool valid) =>
        Assert.Equal(valid, new CollusionOptions { ThresholdPercent = threshold, MinWords = minWords, ShingleSize = shingle }.IsValid());
}

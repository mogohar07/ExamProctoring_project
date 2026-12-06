using ExamProctoring.Application.Practice;

namespace ExamProctoring.UnitTests.Practice;

// The checks on generated practice questions (docs/AI_SERVICE_CONTRACT.md §5): an invalid question is dropped, never
// repaired or shown.
public sealed class PracticeQuestionRulesTests
{
    private static GeneratedQuestion Single(string text = "Which normal form removes partial dependencies?", params (string Text, bool? Correct)[] options) =>
        new("mcq_single", text, (options.Length == 0 ? [("1NF", false), ("2NF", true), ("3NF", false)] : options)
            .Select(o => new GeneratedOption(o.Text, o.Correct)).ToList(), "2NF needs full dependency on the key.", "easy");

    private static GeneratedQuestion Multi(params (string Text, bool? Correct)[] options) =>
        new("mcq_multi", "Which are normal forms?", options.Select(o => new GeneratedOption(o.Text, o.Correct)).ToList(), null, "medium");

    [Fact]
    public void AValidQuestion_IsKept_Trimmed_WithNewIds()
    {
        var question = PracticeQuestionRules.Check(Single("  Which normal form removes partial dependencies?  "), allowMultiple: false);
        Assert.NotNull(question);
        Assert.Equal("Which normal form removes partial dependencies?", question.Text);
        Assert.Equal(PracticeQuestionData.Single, question.Type);
        Assert.Equal([false, true, false], question.Options.Select(o => o.IsCorrect));
        Assert.Equal(3, question.Options.Select(o => o.Id).Distinct().Count());
        Assert.Equal("easy", question.Difficulty);
    }

    public static TheoryData<GeneratedQuestion> Invalid => new()
    {
        new GeneratedQuestion("essay", "Explain 2NF.", [new("a", true), new("b", false)], null, null),
        new GeneratedQuestion(null, "Q?", [new("a", true), new("b", false)], null, null),
        Single(""),
        Single(" "),
        Single(new string('q', 2001)),
        Single("Bad\u0001text?"),
        Single("Q?", ("only", true)),
        Single("Q?", ("a", true), ("b", false), ("c", false), ("d", false), ("e", false), ("f", false), ("g", false)),
        Single("Q?", ("a", true), ("b", true)),
        Single("Q?", ("a", false), ("b", false)),
        Single("Q?", ("a", true), ("A", false)),
        Single("Q?", ("a", true), ("", false)),
        Single("Q?", ("a", true), ("b", null)),
        Single("Q?", ("a", true), (new string('o', 501), false)),
        new GeneratedQuestion("mcq_single", "Q?", null, null, null),
        new GeneratedQuestion("mcq_single", "Q?", [new("a", true), new("b", false)], new string('e', 2001), null),
        Multi(("1NF", true), ("2NF", true)),
        Multi(("1NF", false), ("XYZ", false)),
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void InvalidQuestions_AreDropped(GeneratedQuestion question) =>
        Assert.Null(PracticeQuestionRules.Check(question, allowMultiple: true));

    [Fact]
    public void AMissingQuestion_IsDropped() => Assert.Null(PracticeQuestionRules.Check(null, allowMultiple: true));

    [Fact]
    public void MultipleAnswers_NeedAtLeastOneRightAndOneWrong_AndPermission()
    {
        var multi = Multi(("1NF", true), ("2NF", true), ("XYZ", false));
        Assert.NotNull(PracticeQuestionRules.Check(multi, allowMultiple: true));
        Assert.Null(PracticeQuestionRules.Check(multi, allowMultiple: false));
        Assert.NotNull(PracticeQuestionRules.Check(Multi(("1NF", true), ("XYZ", false)), allowMultiple: true));
    }

    [Fact]
    public void Accept_DropsInvalidAndRepeatedQuestions_NumbersTheRest_AndStopsAtTheLimit()
    {
        var questions = new[]
        {
            Single("First?"),
            Single("First?"),
            Single("Broken?", ("a", true), ("b", true)),
            Single("Second?"),
            Single("Third?"),
            Single("Fourth?"),
        };
        var accepted = PracticeQuestionRules.Accept(questions, allowMultiple: false, limit: 3);
        Assert.Equal(["First?", "Second?", "Third?"], accepted.Select(q => q.Text));
        Assert.Equal([1, 2, 3], accepted.Select(q => q.Position));
    }

    [Fact]
    public void AnUnknownDifficulty_IsDropped_NotTheQuestion()
    {
        var question = PracticeQuestionRules.Check(new GeneratedQuestion("mcq_single", "Q?", [new("a", true), new("b", false)], null, "impossible"), false);
        Assert.NotNull(question);
        Assert.Null(question.Difficulty);
        Assert.Null(question.Explanation);
    }
}

using ExamProctoring.Application.Grading;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;

namespace ExamProctoring.UnitTests.Grading;

public sealed class GradingRulesTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid C = Guid.NewGuid();

    private static Question Mcq => new() { Type = QuestionType.Mcq, Marks = 5 };

    [Theory]
    [InlineData(true, true, false, 5)]
    [InlineData(true, false, false, 0)]
    [InlineData(true, true, true, 0)]
    [InlineData(false, false, false, 0)]
    public void MultipleAnswerMcq_IsAllOrNothing(bool chooseA, bool chooseB, bool chooseC, decimal expected)
    {
        var chosen = new[] { (chooseA, A), (chooseB, B), (chooseC, C) }.Where(x => x.Item1).Select(x => x.Item2);
        var answer = new AttemptAnswer { SelectedOptionIds = string.Join(',', chosen) };

        Assert.Equal(expected, GradingService.Score(Mcq, answer, new HashSet<Guid> { A, B }));
    }

    [Fact]
    public void EmptyAnswers_ScoreZero_AndWrittenOnesWaitForAPersonOrTheRunner()
    {
        Assert.Equal(0, GradingService.Score(new Question { Type = QuestionType.Essay, Marks = 3 }, new AttemptAnswer { TextAnswer = "  " }, new HashSet<Guid>()));
        Assert.Null(GradingService.Score(new Question { Type = QuestionType.Essay, Marks = 3 }, new AttemptAnswer { TextAnswer = "text" }, new HashSet<Guid>()));
        Assert.Equal(0, GradingService.Score(new Question { Type = QuestionType.Code, Marks = 3 }, new AttemptAnswer(), new HashSet<Guid>()));
        Assert.Null(GradingService.Score(new Question { Type = QuestionType.Code, Marks = 3 }, new AttemptAnswer { Code = "print(1)" }, new HashSet<Guid>()));
    }

    [Fact]
    public void Total_IsSetOnlyWhenEveryAnswerHasAScore()
    {
        var attempt = new ExamAttempt();
        var now = DateTimeOffset.UtcNow;
        GradingService.UpdateTotal(attempt, [new AttemptAnswer { AwardedMarks = 2 }, new AttemptAnswer()], now);
        Assert.Equal(GradingStatus.Pending, attempt.GradingStatus);
        Assert.Null(attempt.TotalScore);

        GradingService.UpdateTotal(attempt, [new AttemptAnswer { AwardedMarks = 2 }, new AttemptAnswer { AwardedMarks = 1.5m }], now);
        Assert.Equal(GradingStatus.Graded, attempt.GradingStatus);
        Assert.Equal(3.5m, attempt.TotalScore);
    }
}

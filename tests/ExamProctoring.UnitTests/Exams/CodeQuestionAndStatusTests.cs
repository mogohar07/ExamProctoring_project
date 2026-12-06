using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Exams;

namespace ExamProctoring.UnitTests.Exams;

// Code questions (languages, default language, tests) and the computed Finished status.
public sealed class CodeQuestionAndStatusTests
{
    private readonly QuestionRequestValidator _validator = new(new Settings());

    [Fact]
    public void CodeQuestion_WithLanguagesAndTests_IsValid() =>
        Assert.True(_validator.Validate(Code()).IsValid, string.Join("; ", _validator.Validate(Code()).Errors.Select(e => e.ErrorMessage)));

    [Fact]
    public void CodeQuestion_WithOptions_IsRejected()
    {
        var errors = _validator.Validate(Code() with { Options = [new("A", true), new("B", false)] }).Errors;
        Assert.Contains(errors, e => e.ErrorMessage == "A Code question has no options.");
    }

    [Fact]
    public void CodeQuestion_WithoutLanguages_OrUnknownLanguage_IsRejected()
    {
        Assert.Contains(_validator.Validate(Code() with { Languages = [], DefaultLanguage = null }).Errors,
            e => e.ErrorMessage == "A Code question needs at least one language.");
        Assert.Contains(_validator.Validate(Code() with { Languages = ["python", "ruby"] }).Errors,
            e => e.ErrorMessage.StartsWith("Languages must be among"));
    }

    [Fact]
    public void CodeQuestion_DefaultLanguageOutsideTheList_IsRejected() =>
        Assert.False(_validator.Validate(Code() with { DefaultLanguage = "java" }).IsValid);

    [Fact]
    public void CodeQuestion_TimeLimit_IsBetween1And20Seconds()
    {
        Assert.False(_validator.Validate(Code() with { TimeLimitSeconds = 0 }).IsValid);
        Assert.False(_validator.Validate(Code() with { TimeLimitSeconds = 21 }).IsValid);
        Assert.True(_validator.Validate(Code() with { TimeLimitSeconds = 20 }).IsValid);
    }

    [Fact]
    public void CodeQuestion_MoreThan50Tests_IsRejected() =>
        Assert.False(_validator.Validate(Code() with
        {
            TestCases = [.. Enumerable.Range(0, 51).Select(i => new CodeTestCaseRequest($"{i}", $"{i}", false, 1))]
        }).IsValid);

    [Fact]
    public void Languages_AreTheFiveSupported() =>
        Assert.Equal(["c", "cpp", "java", "python", "javascript"], CodeLanguages.All);

    [Fact]
    public void DefaultCodeTimeLimit_Is5Seconds() => Assert.Equal(5, new ExamOptions().DefaultCodeTimeLimitSeconds);

    [Fact]
    public void DisplayStatus_PublishedAfterTheEnd_IsFinished()
    {
        var start = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var exam = new Exam { Status = ExamStatus.Published, StartsAt = start, DurationMinutes = 60 };

        Assert.Equal("Published", exam.DisplayStatusAt(start.AddMinutes(59)));
        Assert.Equal("Finished", exam.DisplayStatusAt(start.AddMinutes(60)));
        Assert.Equal("Draft", new Exam { Status = ExamStatus.Draft, StartsAt = start, DurationMinutes = 60 }.DisplayStatusAt(start.AddDays(1)));
        Assert.Equal("Cancelled", new Exam { Status = ExamStatus.Cancelled, StartsAt = start, DurationMinutes = 60 }.DisplayStatusAt(start.AddDays(1)));
    }

    [Fact]
    public void ListFilter_SeparatesPublishedFromFinished()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var running = new Exam { Status = ExamStatus.Published, StartsAt = now.AddMinutes(-30), DurationMinutes = 60 };
        var ended = new Exam { Status = ExamStatus.Published, StartsAt = now.AddHours(-3), DurationMinutes = 60 };
        var exams = new[] { running, ended }.AsQueryable();

        Assert.Same(running, Assert.Single(ExamService.FilterByDisplayStatus(exams, ExamDisplayStatus.Published, now)));
        Assert.Same(ended, Assert.Single(ExamService.FilterByDisplayStatus(exams, ExamDisplayStatus.Finished, now)));
    }

    private static QuestionRequest Code() => new("Code", "Print the sum of two numbers.", 5m, null, null)
    {
        Languages = ["python", "cpp"],
        DefaultLanguage = "python",
        AutoCompletionEnabled = false,
        StarterCode = "a, b = map(int, input().split())\n",
        TimeLimitSeconds = 2,
        TestCases = [new("1 2", "3", false, 1), new("10 20", "30", true, 2)],
    };

    private sealed class Settings : IExamSettings
    {
        public int WarningLimit => 20;

        public int MaxMcqOptions => 8;
    }
}

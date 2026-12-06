using ExamProctoring.Application.CodeExecution;
using ExamProctoring.Application.Proctoring;
using ExamProctoring.Domain.Proctoring;

namespace ExamProctoring.UnitTests.CodeExecution;

public sealed class CodeExecutionRulesTests
{
    [Theory]
    [InlineData("3\n", "3", true)]
    [InlineData("3   \r\n\r\n", "3", true)]
    [InlineData("1 2\n3\n", "1 2\n3", true)]
    [InlineData(" 3", "3", false)]
    [InlineData("4", "3", false)]
    [InlineData(null, "", true)]
    public void Outputs_MatchIgnoringTrailingWhitespaceOnly(string? actual, string expected, bool match) =>
        Assert.Equal(match, CodeEvaluator.OutputsMatch(actual, expected));

    [Fact]
    public void LongOutput_IsShortened() =>
        Assert.True(CodeEvaluator.Shorten(new string('x', 10000))!.Length < 4100);

    [Theory]
    [InlineData(0, "Low")]
    [InlineData(29, "Low")]
    [InlineData(30, "Medium")]
    [InlineData(60, "High")]
    public void RiskLevels_FollowTheThresholds(int score, string level) =>
        Assert.Equal(level, new ProctoringOptions().RiskLevel(score));

    [Fact]
    public void MissedHeartbeat_IsWeightedButNotAWarning()
    {
        var options = new ProctoringOptions();
        Assert.False(options.CountsAsWarning(ProctoringEventType.HeartbeatMissed));
        Assert.True(options.CountsAsWarning(ProctoringEventType.TabOrWindowSwitch));
        Assert.Equal(5, options.WeightOf(ProctoringEventType.MultipleFacesDetected));
    }
}

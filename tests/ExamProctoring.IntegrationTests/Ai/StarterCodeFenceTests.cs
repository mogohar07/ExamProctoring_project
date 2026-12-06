using ExamProctoring.Infrastructure.Ai;

namespace ExamProctoring.IntegrationTests.Ai;

// No provider call: only the clean-up of the provider's answer.
public sealed class StarterCodeFenceTests
{
    [Theory]
    [InlineData("```python\nprint(1)\n```", "print(1)")]
    [InlineData("def main():\n    pass", "def main():\n    pass")]
    public void StarterCode_FenceIsRemoved(string text, string expected) =>
        Assert.Equal(expected, AnthropicStarterCodeGenerator.StripFence(text));
}

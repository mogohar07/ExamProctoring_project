using ExamProctoring.Application.AiProctoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Ai;

// AiProctoring is checked when the API starts: outside Development every instance must be https:// and wss://.
public sealed class AiProctoringOptionsValidator(IHostEnvironment environment) : IValidateOptions<AiProctoringOptions>
{
    public ValidateOptionsResult Validate(string? name, AiProctoringOptions options)
    {
        var problems = options.Problems(environment.IsDevelopment()).ToList();
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}

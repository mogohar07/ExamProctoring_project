using ExamProctoring.Application.Identity;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Ai;

// FaceVerification:Provider = AiService needs the AiService address and key. Checked when the API starts.
public sealed class FaceVerificationProviderValidator(IOptions<AiServiceOptions> aiService) : IValidateOptions<FaceVerificationOptions>
{
    public ValidateOptionsResult Validate(string? name, FaceVerificationOptions options)
    {
        if (options.Provider != FaceVerificationProvider.AiService)
            return ValidateOptionsResult.Success;

        var ai = aiService.Value;
        var problems = new List<string>();
        if (!ai.HasValidBaseUrl())
            problems.Add("AiService:BaseUrl must be an absolute http(s) URL when FaceVerification:Provider is AiService.");
        if (string.IsNullOrWhiteSpace(ai.ApiKey))
            problems.Add("AiService:ApiKey is required when FaceVerification:Provider is AiService (user secrets or the AiService__ApiKey environment variable).");
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}

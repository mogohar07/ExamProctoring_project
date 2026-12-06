using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Ai;

// Writes starter code (a skeleton, never a solution) for a code question with an AI provider. Implemented in
// Infrastructure/Ai. When no provider is configured IsEnabled is false and the API says so (503 ai_not_configured):
// nothing is ever made up locally.
public interface IStarterCodeGenerator
{
    bool IsEnabled { get; }

    // "Disabled" or the provider name ("Anthropic").
    string Provider { get; }

    string? Model { get; }

    Task<string> GenerateAsync(string questionText, string language, CancellationToken ct);
}

// The provider could not produce starter code (unreachable, rate limited, refused, empty answer).
public sealed class AiProviderException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record GenerateStarterCodeRequest(string? Language);

public sealed record StarterCodeResponse(Guid QuestionId, string Language, string StarterCode, string Provider, string? Model, DateTimeOffset GeneratedAt);

public sealed record AiFeatureStatus(bool Enabled, string Provider, string? Model);

public sealed record AiStatusResponse(AiFeatureStatus StarterCode);

// POST /api/questions/{id}/starter-code: a suggestion for the instructor. Nothing is saved; the instructor reviews it
// and saves it with the question (PUT /api/questions/{id}, starterCode).
public sealed class StarterCodeService(IAppDbContext db, IStarterCodeGenerator generator, IClock clock, ICurrentUser currentUser, ILogger<StarterCodeService> logger)
{
    public AiStatusResponse Status() => new(new AiFeatureStatus(generator.IsEnabled, generator.Provider, generator.IsEnabled ? generator.Model : null));

    public async Task<Result<StarterCodeResponse>> GenerateAsync(string questionId, GenerateStarterCodeRequest request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(questionId, out var id)
            || await (from q in db.Questions.AsNoTracking()
                      join e in db.Exams.ManagedBy(db, me).AsNoTracking() on q.ExamId equals e.Id
                      where q.Id == id
                      select q).SingleOrDefaultAsync(ct) is not { } question)
            return Result<StarterCodeResponse>.Failure(new AppError(ErrorCodes.QuestionNotFound, "The question was not found."));
        if (question.Type != QuestionType.Code)
            return Result<StarterCodeResponse>.Failure(Field("questionId", "Starter code is only for code questions."));

        var languages = QuestionResponse.SplitLanguages(question.CodeLanguages);
        var language = request.Language ?? question.DefaultLanguage;
        if (language is null || !languages.Contains(language))
            return Result<StarterCodeResponse>.Failure(Field("language", $"Language must be one of: {string.Join(", ", languages)}."));

        if (!generator.IsEnabled)
            return Result<StarterCodeResponse>.Failure(new AppError(ErrorCodes.AiNotConfigured,
                "AI starter code is not configured on this server. Write the starter code yourself, or ask the administrator to configure an AI provider."));

        try
        {
            var code = await generator.GenerateAsync(question.Text, language, ct);
            return Result<StarterCodeResponse>.Success(new StarterCodeResponse(question.Id, language, code, generator.Provider, generator.Model, clock.UtcNow));
        }
        catch (AiProviderException exception)
        {
            logger.LogWarning(exception, "Starter code generation for question {QuestionId} failed.", question.Id);
            return Result<StarterCodeResponse>.Failure(new AppError(ErrorCodes.AiFailed, "The AI provider could not write starter code right now. Try again later."));
        }
    }

    private static AppError Field(string field, string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });
}

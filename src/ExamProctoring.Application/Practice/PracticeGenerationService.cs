using System.Text.Json;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Practice;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Practice;

// Writes the questions of queued practice exams (run by PracticeGenerationWorker, one exam at a time). Each exam is
// claimed (Pending -> Generating) with a conditional update, so two API processes never generate the same exam. The
// generator's questions are checked by PracticeQuestionRules; only valid ones are stored. Nothing of the lecture text or
// of the questions is logged.
public sealed class PracticeGenerationService(
    IAppDbContext db,
    IPracticeQuestionGenerator generator,
    IOptions<PracticeOptions> options,
    IClock clock,
    ILogger<PracticeGenerationService> logger)
{
    public const string NoValidQuestions = "no_valid_questions";
    public const string Interrupted = "interrupted";
    public const string SourceDeleted = "source_deleted";

    // Generates up to maxCount queued practice exams, oldest first, and returns how many were processed. Exams left in
    // Generating by a stopped API are failed first. With the generator disabled, queued exams are failed (they would
    // otherwise wait forever).
    public async Task<int> ProcessQueueAsync(int maxCount, CancellationToken ct)
    {
        await FailStaleAsync(ct);
        if (!generator.IsEnabled)
        {
            var now = clock.UtcNow;
            return await db.PracticeExams.Where(e => e.Status == PracticeExamStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Status, PracticeExamStatus.Failed)
                    .SetProperty(e => e.FailureCode, PracticeGenerationException.ProviderUnavailable)
                    .SetProperty(e => e.CompletedAt, now), ct);
        }

        var processed = 0;
        while (processed < maxCount)
        {
            var next = await db.PracticeExams.AsNoTracking()
                .Where(e => e.Status == PracticeExamStatus.Pending && e.DeletedAt == null)
                .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id)
                .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
            if (next is not { } id)
                break;

            var startedAt = clock.UtcNow;
            var claimed = await db.PracticeExams.Where(e => e.Id == id && e.Status == PracticeExamStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Status, PracticeExamStatus.Generating)
                    .SetProperty(e => e.GenerationStartedAt, startedAt), ct);
            if (claimed == 0)
                continue;

            await GenerateAsync(id, ct);
            processed++;
        }

        return processed;
    }

    private async Task GenerateAsync(Guid id, CancellationToken ct)
    {
        var exam = await db.PracticeExams.AsNoTracking().SingleAsync(e => e.Id == id, ct);
        var lecture = exam.LectureSourceId is { } lectureId
            ? await db.LectureSources.AsNoTracking().Where(l => l.Id == lectureId).Select(l => new { l.Title, l.Text }).SingleOrDefaultAsync(ct)
            : null;
        if (lecture is null)
        {
            await FailAsync(exam, SourceDeleted, ct);
            return;
        }

        GeneratedQuestionSet generated;
        try
        {
            generated = await generator.GenerateAsync(new PracticeGenerationRequest(
                lecture.Title, lecture.Text, exam.Language, exam.RequestedQuestionCount, exam.Difficulty, exam.OptionsPerQuestion,
                exam.AllowMultipleAnswers), ct);
        }
        catch (PracticeGenerationException exception)
        {
            await FailAsync(exam, exception.Code, ct);
            return;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The API is stopping: the exam stays Generating and is failed as interrupted later.
            throw;
        }
        catch (Exception exception)
        {
            // Only the type: a message could carry provider output.
            logger.LogError("Practice exam {PracticeExamId}: the generator failed unexpectedly ({ExceptionType}).", exam.Id, exception.GetType().FullName);
            await FailAsync(exam, PracticeGenerationException.ProviderUnavailable, ct);
            return;
        }

        var questions = PracticeQuestionRules.Accept(generated.Questions ?? [], exam.AllowMultipleAnswers, exam.RequestedQuestionCount);
        if (questions.Count == 0)
        {
            await FailAsync(exam, NoValidQuestions, ct);
            return;
        }

        var json = JsonSerializer.Serialize(questions, PracticeService.Json);
        var model = generated.Model is { Length: > PracticeExam.ModelMaxLength } longModel ? longModel[..PracticeExam.ModelMaxLength] : generated.Model;
        var completedAt = clock.UtcNow;
        // A conditional update: an exam deleted meanwhile stays deleted, without its questions.
        await db.PracticeExams.Where(e => e.Id == exam.Id && e.Status == PracticeExamStatus.Generating && e.DeletedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, PracticeExamStatus.Ready)
                .SetProperty(e => e.QuestionsJson, json)
                .SetProperty(e => e.QuestionCount, questions.Count)
                .SetProperty(e => e.Provider, generator.Provider)
                .SetProperty(e => e.Model, model)
                .SetProperty(e => e.CompletedAt, completedAt), ct);
        logger.LogInformation("Practice exam {PracticeExamId} is ready: {Valid} of {Returned} generated questions kept ({Requested} requested, provider {Provider}).",
            exam.Id, questions.Count, generated.Questions?.Count ?? 0, exam.RequestedQuestionCount, generator.Provider);
    }

    private async Task FailAsync(PracticeExam exam, string code, CancellationToken ct)
    {
        var now = clock.UtcNow;
        await db.PracticeExams.Where(e => e.Id == exam.Id && e.Status == PracticeExamStatus.Generating)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, PracticeExamStatus.Failed)
                .SetProperty(e => e.FailureCode, code)
                .SetProperty(e => e.Provider, generator.Provider)
                .SetProperty(e => e.CompletedAt, now), ct);
        logger.LogWarning("Practice exam {PracticeExamId} failed: {FailureCode} (provider {Provider}).", exam.Id, code, generator.Provider);
    }

    private async Task FailStaleAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var staleBefore = now.AddMinutes(-options.Value.StaleGenerationMinutes);
        var failed = await db.PracticeExams.Where(e => e.Status == PracticeExamStatus.Generating && e.GenerationStartedAt < staleBefore)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, PracticeExamStatus.Failed)
                .SetProperty(e => e.FailureCode, Interrupted)
                .SetProperty(e => e.CompletedAt, now), ct);
        if (failed > 0)
            logger.LogWarning("{Count} practice exam generation(s) were interrupted and marked failed.", failed);
    }
}

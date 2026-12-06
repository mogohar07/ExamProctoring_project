using ExamProctoring.Application.CodeExecution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.CodeExecution;

// Grades queued code answers in the background (the code runs in the code-execution service, not here).
public sealed class CodeGradingWorker(IServiceScopeFactory scopeFactory, IOptions<CodeExecutionOptions> options, ILogger<CodeGradingWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Provider == CodeExecutionProvider.Disabled)
            return;
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var grading = scope.ServiceProvider.GetRequiredService<CodeGradingService>();
                var count = await grading.GradeQueuedAsync(options.Value.GradingBatchSize, stoppingToken);
                if (count > 0)
                    logger.LogInformation("Graded {Count} code answer(s).", count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Code grading pass failed; retrying on the next tick.");
            }
        }
    }
}

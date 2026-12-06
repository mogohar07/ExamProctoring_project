using ExamProctoring.Application.Practice;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Practice;

// Writes queued practice exams in the background, one at a time (a call can take up to a few minutes). With the
// provider Disabled it runs one pass at start, which fails practice exams queued before the provider was switched off,
// then stops.
public sealed class PracticeGenerationWorker(IServiceScopeFactory scopeFactory, IOptions<PracticeOptions> options, ILogger<PracticeGenerationWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private const int BatchSize = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Provider == PracticeProvider.Disabled)
        {
            await PassAsync(stoppingToken);
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await PassAsync(stoppingToken);
    }

    private async Task PassAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var generation = scope.ServiceProvider.GetRequiredService<PracticeGenerationService>();
            var count = await generation.ProcessQueueAsync(BatchSize, stoppingToken);
            if (count > 0)
                logger.LogInformation("Processed {Count} practice exam generation(s).", count);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError("Practice generation pass failed ({ExceptionType}); retrying on the next tick.", exception.GetType().FullName);
        }
    }
}

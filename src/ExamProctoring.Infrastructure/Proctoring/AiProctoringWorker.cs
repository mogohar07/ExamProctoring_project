using ExamProctoring.Application.AiProctoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Proctoring;

// Runs AiProctoringJobs every AiProctoring:WorkerIntervalSeconds while AI proctoring is enabled: stops, evidence copies
// and the reconciliation of the active sessions.
public sealed class AiProctoringWorker(
    IServiceScopeFactory scopeFactory, IOptions<AiProctoringOptions> options, ILogger<AiProctoringWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.IsEnabled)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.WorkerIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<AiProctoringJobs>().RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The AI proctoring jobs failed; retrying on the next tick.");
            }
        }
    }
}

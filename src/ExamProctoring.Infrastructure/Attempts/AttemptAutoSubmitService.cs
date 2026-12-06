using ExamProctoring.Application.Attempts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Infrastructure.Attempts;

// Closes (AutoSubmitted) every attempt whose deadline plus grace has passed, so an attempt is graded even when the
// student closed the browser. Reading or saving an expired attempt closes it too; this job only covers the rest.
// It also records HeartbeatMissed for open attempts whose exam page stopped checking in.
public sealed class AttemptAutoSubmitService(IServiceScopeFactory scopeFactory, ILogger<AttemptAutoSubmitService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var attempts = scope.ServiceProvider.GetRequiredService<AttemptService>();
                var closed = await attempts.CloseExpiredAttemptsAsync(stoppingToken);
                if (closed > 0)
                    logger.LogInformation("Auto-submitted {Count} expired attempt(s).", closed);
                var silent = await scope.ServiceProvider.GetRequiredService<ExamProctoring.Application.Proctoring.ProctoringService>()
                    .FlagSilentAttemptsAsync(stoppingToken);
                if (silent > 0)
                    logger.LogInformation("Recorded missed heartbeats for {Count} attempt(s).", silent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Auto-submitting expired attempts failed; retrying on the next tick.");
            }
        }
    }
}

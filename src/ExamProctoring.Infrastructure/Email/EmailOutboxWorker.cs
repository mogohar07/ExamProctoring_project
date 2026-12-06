using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Infrastructure.Email;

// Delivers the email outbox in the background: one pass every Email:Outbox:PollSeconds. With Email:Mode Disabled the
// passes still run and mark queued emails Skipped, so they are not sent later by surprise when email is turned on.
public sealed class EmailOutboxWorker(IServiceScopeFactory scopeFactory, IOptions<EmailOptions> options, ILogger<EmailOutboxWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value.Outbox;
        await PassAsync(settings.BatchSize, stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.PollSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await PassAsync(settings.BatchSize, stoppingToken);
    }

    private async Task PassAsync(int batchSize, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().ProcessDueAsync(batchSize, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            // The exception type only: database and SMTP errors can echo addresses.
            logger.LogError("Email outbox pass failed ({ExceptionType}); retrying on the next tick.", exception.GetType().Name);
        }
    }
}

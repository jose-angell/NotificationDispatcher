using Microsoft.Extensions.Options;
using NotificationDispatcher.Options;

namespace NotificationDispatcher.Processing;

// Decide cuándo se ejecuta cada ciclo. Qué se procesa lo decide INotificationProcessor.
public class NotificationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationProcessingOptions> options,
    TimeProvider timeProvider,
    ILogger<NotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollingInterval = options.Value.PollingInterval;

        while (!stoppingToken.IsCancellationRequested)
        {
            var status = await RunCycleAsync(stoppingToken);

            // Con trabajo se repite de inmediato para vaciar la cola.
            if (status != ProcessingStatus.Completed)
                await Task.Delay(pollingInterval, timeProvider, stoppingToken);
        }
    }

    // El scope se libera al salir, antes de la espera.
    private async Task<ProcessingStatus> RunCycleAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<INotificationProcessor>();

            var result = await processor.ProcessPendingAsync(stoppingToken);
            return result.Status;
        }
        // Una excepción sin capturar detendría toda la API. Solo se deja pasar la cancelación por apagado.
        catch (Exception exception)
            when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogError(exception, "The notification processing cycle failed.");
            return ProcessingStatus.InfrastructureFailure;
        }
    }
}

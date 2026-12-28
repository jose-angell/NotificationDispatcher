using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Options;
using NotificationDispatcher.Persistence;

namespace NotificationDispatcher.Processing;

// Provisional: solo detecta las pendientes. El procesamiento real llega en la siguiente spec.
public class NotificationProcessor(
    AppDbContext dbContext,
    IOptions<NotificationProcessingOptions> options,
    TimeProvider timeProvider,
    ILogger<NotificationProcessor> logger) : INotificationProcessor
{
    public async Task<ProcessingResult> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var maxAttempts = options.Value.MaxAttempts;

        // No se filtra por Sender: se asigna justo antes de procesar.
        var hasPending = await dbContext.Notifications.AnyAsync(
            n => n.Status == NotificationStatus.Pending
                && n.AttemptCount < maxAttempts
                && (n.NextAttemptAt == null || n.NextAttemptAt <= utcNow),
            cancellationToken);

        if (hasPending)
            logger.LogInformation("There are pending notifications, but processing is not implemented yet.");

        // No procesa nada: devolver Completed haría que el worker repitiera sin pausa.
        return new ProcessingResult(0, 0, 0, 0, ProcessingStatus.NoWork);
    }
}

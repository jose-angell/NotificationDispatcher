namespace NotificationDispatcher.Processing;

public interface INotificationProcessor
{
    // Con Completed el worker repite de inmediato; con cualquier otro estado, espera.
    Task<ProcessingResult> ProcessPendingAsync(CancellationToken cancellationToken);
}

namespace NotificationDispatcher.Processing;

// ProcessedCount cuenta las notificaciones con resultado guardado:
// siempre es SentCount + FailedCount + RetryScheduledCount.
public record ProcessingResult(
    int ProcessedCount,
    int SentCount,
    int FailedCount,
    int RetryScheduledCount,
    ProcessingStatus Status);

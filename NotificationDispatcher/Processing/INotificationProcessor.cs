namespace NotificationDispatcher.Processing;

public interface INotificationProcessor
{
    // true: procesó al menos una notificación. false: no había trabajo.
    Task<bool> ProcessPendingAsync(CancellationToken cancellationToken);
}

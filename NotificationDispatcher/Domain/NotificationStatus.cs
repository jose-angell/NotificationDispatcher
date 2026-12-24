namespace NotificationDispatcher.Domain;

public enum NotificationStatus
{
    Pending,
    Processing,
    Sent,
    Failed,
    Cancelled
}

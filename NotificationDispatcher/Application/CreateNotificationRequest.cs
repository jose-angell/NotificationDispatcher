namespace NotificationDispatcher.Application;

public record CreateNotificationRequest(string Recipient, string Subject, string Message);

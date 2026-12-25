namespace NotificationDispatcher.Email;

public record EmailSendRequest(
    Guid NotificationId,
    string Sender,
    string Recipient,
    string Subject,
    string Message);

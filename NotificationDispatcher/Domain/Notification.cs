using System.Net.Mail;

namespace NotificationDispatcher.Domain;

public class Notification
{
    public Guid Id { get; private set; }
    public string Sender { get; private set; }
    public string Recipient { get; private set; }
    public string Subject { get; private set; }
    public string Message { get; private set; }
    public NotificationStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime? LastAttemptAt { get; private set; }
    public DateTime? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public DateTime? SentAt { get; private set; }

    public Notification(string sender, string recipient, string subject, string message, DateTime utcNow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sender);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        if (!IsValidEmail(sender))
            throw new ArgumentException("Sender is not a valid email address.", nameof(sender));
        if (!IsValidEmail(recipient))
            throw new ArgumentException("Recipient is not a valid email address.", nameof(recipient));

        Id = Guid.NewGuid();
        Sender = sender;
        Recipient = recipient;
        Subject = subject;
        Message = message;
        Status = NotificationStatus.Pending;
        AttemptCount = 0;
        CreatedAt = utcNow;
    }

    private static bool IsValidEmail(string value) =>
        MailAddress.TryCreate(value, out var address) && address.Address == value;
}

using System.Net.Mail;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Domain;

public class Notification
{
    public const string ProcessingTimeoutError =
        "Processing timeout: the result of the previous send is unknown.";
    public const int RecipientMaxLength = 320;
    public const int SubjectMaxLength = 200;
    public const int SenderMaxLength = 320;
    public const int LastErrorMaxLength = 2000;

    public Guid Id { get; private set; }
    public string? Sender { get; private set; }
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

    // Solo para EF Core: materializa la entidad y luego asigna las propiedades.
    private Notification()
    {
        Recipient = null!;
        Subject = null!;
        Message = null!;
    }

    public Notification(string? sender, string recipient, string subject, string message, DateTime utcNow)
    {
        ThrowIfMissing(recipient, "Recipient");
        ThrowIfMissing(subject, "Subject");
        ThrowIfMissing(message, "Message");

        if (sender is not null && !IsValidEmail(sender))
            throw new DomainException("Sender is not a valid email address.");
        if (!IsValidEmail(recipient))
            throw new DomainException("Recipient is not a valid email address.");
        if (recipient.Length > RecipientMaxLength)
            throw new DomainException($"Recipient cannot exceed {RecipientMaxLength} characters.");
        if (subject.Length > SubjectMaxLength)
            throw new DomainException($"Subject cannot exceed {SubjectMaxLength} characters.");

        Id = Guid.NewGuid();
        Sender = sender;
        Recipient = recipient;
        Subject = subject;
        Message = message;
        Status = NotificationStatus.Pending;
        AttemptCount = 0;
        CreatedAt = utcNow;
    }

    public void AssignSender(string sender, DateTime utcNow)
    {
        ThrowIfMissing(sender, "Sender");
        if (!IsValidEmail(sender))
            throw new DomainException("Sender is not a valid email address.");

        if (Status != NotificationStatus.Pending)
            throw new ConflictException(
                $"Notification {Id} cannot change its sender from status {Status}.");

        if (string.Equals(Sender, sender, StringComparison.Ordinal))
            return;

        Sender = sender;
        UpdatedAt = utcNow;
    }

    public void Cancel(DateTime utcNow)
    {
        if (Status != NotificationStatus.Pending)
            throw new ConflictException(
                $"Notification {Id} cannot be cancelled from status {Status}.");

        Status = NotificationStatus.Cancelled;
        NextAttemptAt = null;
        UpdatedAt = utcNow;
    }

    public bool CanProcess(DateTime utcNow, int maxAttempts) =>
        Status == NotificationStatus.Pending
        && HasValidSender
        && AttemptCount < maxAttempts
        && (NextAttemptAt is null || NextAttemptAt <= utcNow);

    public void StartProcessing(DateTime utcNow, int maxAttempts)
    {
        if (!CanProcess(utcNow, maxAttempts))
        {
            var reason = HasValidSender ? string.Empty : " It has no valid sender.";
            throw new ConflictException(
                $"Notification {Id} cannot be processed (status {Status}, attempts {AttemptCount}/{maxAttempts}, next attempt at {NextAttemptAt:O}).{reason}");
        }

        Status = NotificationStatus.Processing;
        AttemptCount++;
        LastAttemptAt = utcNow;
        NextAttemptAt = null;
        UpdatedAt = utcNow;
    }

    public void MarkAsSent(DateTime utcNow)
    {
        if (Status != NotificationStatus.Processing)
            throw new ConflictException(
                $"Notification {Id} cannot be marked as sent from status {Status}.");

        Status = NotificationStatus.Sent;
        SentAt = utcNow;
        LastError = null;
        UpdatedAt = utcNow;
    }

    public void MarkAsFailed(string error, DateTime utcNow)
    {
        ThrowIfMissing(error, "Error");

        if (Status != NotificationStatus.Processing)
            throw new ConflictException(
                $"Notification {Id} cannot be marked as failed from status {Status}.");

        Status = NotificationStatus.Failed;
        LastError = error;
        UpdatedAt = utcNow;
    }

    public void ScheduleRetry(string error, DateTime nextAttemptAt, DateTime utcNow, int maxAttempts)
    {
        ThrowIfMissing(error, "Error");
        if (nextAttemptAt < utcNow)
            throw new DomainException("Next attempt cannot be earlier than the current time.");

        if (Status != NotificationStatus.Processing)
            throw new ConflictException(
                $"Notification {Id} cannot schedule a retry from status {Status}.");
        if (AttemptCount >= maxAttempts)
            throw new ConflictException(
                $"Notification {Id} has no attempts left ({AttemptCount}/{maxAttempts}); use MarkAsFailed.");

        Status = NotificationStatus.Pending;
        LastError = error;
        NextAttemptAt = nextAttemptAt;
        UpdatedAt = utcNow;
    }

    public bool IsProcessingExpired(DateTime utcNow, TimeSpan timeout) =>
        Status == NotificationStatus.Processing
        && LastAttemptAt is not null
        && LastAttemptAt.Value + timeout <= utcNow;

    public void RecoverFromTimeout(DateTime utcNow, TimeSpan timeout, int maxAttempts)
    {
        if (!IsProcessingExpired(utcNow, timeout))
            throw new ConflictException(
                $"Notification {Id} has not exceeded the processing timeout (status {Status}, last attempt at {LastAttemptAt:O}).");

        LastError = ProcessingTimeoutError;
        if (AttemptCount < maxAttempts)
        {
            Status = NotificationStatus.Pending;
            NextAttemptAt = utcNow;
        }
        else
        {
            Status = NotificationStatus.Failed;
        }
        UpdatedAt = utcNow;
    }

    private static void ThrowIfMissing(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new DomainException($"{field} is required.");
    }

    private bool HasValidSender => Sender is not null && IsValidEmail(Sender);

    public static bool IsValidEmail(string value) =>
        MailAddress.TryCreate(value, out var address) && address.Address == value;
}

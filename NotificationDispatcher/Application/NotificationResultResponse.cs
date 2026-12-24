using NotificationDispatcher.Domain;

namespace NotificationDispatcher.Application;

public record NotificationResultResponse(
    Guid Id,
    NotificationStatus Status,
    int AttemptCount,
    DateTime? LastAttemptAt,
    DateTime? NextAttemptAt,
    string? LastError,
    DateTime? SentAt);

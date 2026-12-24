using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Tests.Domain;

public class NotificationProcessingTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
    private const int MaxAttempts = 2;

    private static Notification NewNotification() =>
        new("from@example.com", "to@example.com", "Hi", "Body", Now);

    private static Notification NewProcessing()
    {
        var n = NewNotification();
        n.StartProcessing(Now, MaxAttempts);
        return n;
    }

    // CanProcess

    [Fact]
    public void CanProcess_NewNotification_ReturnsTrue() =>
        Assert.True(NewNotification().CanProcess(Now, MaxAttempts));

    [Fact]
    public void CanProcess_DoesNotChangeState()
    {
        var n = NewNotification();

        n.CanProcess(Now, MaxAttempts);

        Assert.Equal(NotificationStatus.Pending, n.Status);
        Assert.Equal(0, n.AttemptCount);
        Assert.Null(n.UpdatedAt);
    }

    [Fact]
    public void CanProcess_WhenProcessing_ReturnsFalse() =>
        Assert.False(NewProcessing().CanProcess(Now, MaxAttempts));

    [Fact]
    public void CanProcess_WhenSent_ReturnsFalse()
    {
        var n = NewProcessing();
        n.MarkAsSent(Now);

        Assert.False(n.CanProcess(Now, MaxAttempts));
    }

    [Fact]
    public void CanProcess_WhenAttemptsExhausted_ReturnsFalse()
    {
        var n = NewNotification();

        Assert.False(n.CanProcess(Now, maxAttempts: 0));
    }

    // StartProcessing

    [Fact]
    public void StartProcessing_SetsProcessingState()
    {
        var later = Now.AddMinutes(1);
        var n = NewNotification();

        n.StartProcessing(later, MaxAttempts);

        Assert.Equal(NotificationStatus.Processing, n.Status);
        Assert.Equal(1, n.AttemptCount);
        Assert.Equal(later, n.LastAttemptAt);
        Assert.Null(n.NextAttemptAt);
        Assert.Equal(later, n.UpdatedAt);
    }

    [Fact]
    public void StartProcessing_WhenAlreadyProcessing_Throws() =>
        Assert.Throws<ConflictException>(() => NewProcessing().StartProcessing(Now, MaxAttempts));

    [Fact]
    public void StartProcessing_WhenAttemptsExhausted_Throws() =>
        Assert.Throws<ConflictException>(() => NewNotification().StartProcessing(Now, maxAttempts: 0));

    // Sender

    private static Notification NewWithoutSender() =>
        new(null, "to@example.com", "Hi", "Body", Now);

    [Fact]
    public void CanProcess_WithoutSender_ReturnsFalse() =>
        Assert.False(NewWithoutSender().CanProcess(Now, MaxAttempts));

    [Fact]
    public void StartProcessing_WithoutSender_ThrowsAndKeepsState()
    {
        var n = NewWithoutSender();

        var ex = Assert.Throws<ConflictException>(() => n.StartProcessing(Now, MaxAttempts));

        Assert.Contains("sender", ex.Message);
        Assert.Equal(NotificationStatus.Pending, n.Status);
        Assert.Equal(0, n.AttemptCount);
        Assert.Null(n.LastAttemptAt);
        Assert.Null(n.LastError);
        Assert.Null(n.UpdatedAt);
    }

    // MarkAsSent

    [Fact]
    public void MarkAsSent_SetsSentState()
    {
        var later = Now.AddMinutes(2);
        var n = NewProcessing();

        n.MarkAsSent(later);

        Assert.Equal(NotificationStatus.Sent, n.Status);
        Assert.Equal(later, n.SentAt);
        Assert.Null(n.LastError);
        Assert.Equal(later, n.UpdatedAt);
    }

    [Fact]
    public void MarkAsSent_WhenPending_Throws() =>
        Assert.Throws<ConflictException>(() => NewNotification().MarkAsSent(Now));

    [Fact]
    public void MarkAsSent_WhenAlreadySent_Throws()
    {
        var n = NewProcessing();
        n.MarkAsSent(Now);

        Assert.Throws<ConflictException>(() => n.MarkAsSent(Now));
    }
}

using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Tests.Domain;

public class NotificationTimeoutTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);
    private const int MaxAttempts = 2;

    private static Notification NewNotification() =>
        new("from@example.com", "to@example.com", "Hi", "Body", Now);

    private static Notification NewProcessing()
    {
        var n = NewNotification();
        n.StartProcessing(Now, MaxAttempts);
        return n;
    }

    // IsProcessingExpired

    [Fact]
    public void IsProcessingExpired_JustBeforeTimeout_ReturnsFalse() =>
        Assert.False(NewProcessing().IsProcessingExpired(Now.AddMinutes(9).AddSeconds(59), Timeout));

    [Fact]
    public void IsProcessingExpired_AtTimeout_ReturnsTrue() =>
        Assert.True(NewProcessing().IsProcessingExpired(Now.AddMinutes(10), Timeout));

    [Fact]
    public void IsProcessingExpired_AfterTimeout_ReturnsTrue() =>
        Assert.True(NewProcessing().IsProcessingExpired(Now.AddHours(1), Timeout));

    [Fact]
    public void IsProcessingExpired_WhenPending_ReturnsFalse() =>
        Assert.False(NewNotification().IsProcessingExpired(Now.AddHours(1), Timeout));

    [Fact]
    public void IsProcessingExpired_WhenSent_ReturnsFalse()
    {
        var n = NewProcessing();
        n.MarkAsSent(Now);

        Assert.False(n.IsProcessingExpired(Now.AddHours(1), Timeout));
    }

    [Fact]
    public void IsProcessingExpired_DoesNotChangeState()
    {
        var n = NewProcessing();

        n.IsProcessingExpired(Now.AddHours(1), Timeout);

        Assert.Equal(NotificationStatus.Processing, n.Status);
        Assert.Equal(Now, n.UpdatedAt);
    }

    [Fact]
    public void IsProcessingExpired_UsesLastAttemptAfterRetry()
    {
        var n = NewProcessing();
        n.ScheduleRetry("boom", Now, Now, MaxAttempts);
        var secondStart = Now.AddMinutes(20);
        n.StartProcessing(secondStart, MaxAttempts);

        Assert.False(n.IsProcessingExpired(secondStart.AddMinutes(9), Timeout));
        Assert.True(n.IsProcessingExpired(secondStart.AddMinutes(10), Timeout));
    }

    // RecoverFromTimeout

    [Fact]
    public void RecoverFromTimeout_WithAttemptsLeft_ReturnsToPendingAvailableNow()
    {
        var later = Now.AddMinutes(10);
        var n = NewProcessing();

        n.RecoverFromTimeout(later, Timeout, MaxAttempts);

        Assert.Equal(NotificationStatus.Pending, n.Status);
        Assert.Equal("Processing timeout: the result of the previous send is unknown.", n.LastError);
        Assert.Equal(later, n.NextAttemptAt);
        Assert.Equal(later, n.UpdatedAt);
        Assert.Equal(1, n.AttemptCount);
        Assert.True(n.CanProcess(later, MaxAttempts));
    }

    [Fact]
    public void RecoverFromTimeout_WithNoAttemptsLeft_Fails()
    {
        var n = NewProcessing();
        n.ScheduleRetry("boom", Now, Now, MaxAttempts);
        n.StartProcessing(Now, MaxAttempts);
        var later = Now.AddMinutes(10);

        n.RecoverFromTimeout(later, Timeout, MaxAttempts);

        Assert.Equal(NotificationStatus.Failed, n.Status);
        Assert.Equal("Processing timeout: the result of the previous send is unknown.", n.LastError);
        Assert.Equal(later, n.UpdatedAt);
        Assert.Equal(2, n.AttemptCount);
    }

    [Fact]
    public void RecoverFromTimeout_WhenNotExpired_Throws() =>
        Assert.Throws<ConflictException>(() =>
            NewProcessing().RecoverFromTimeout(Now.AddMinutes(9), Timeout, MaxAttempts));

    [Fact]
    public void RecoverFromTimeout_WhenPending_Throws() =>
        Assert.Throws<ConflictException>(() =>
            NewNotification().RecoverFromTimeout(Now.AddHours(1), Timeout, MaxAttempts));

    [Fact]
    public void RecoverFromTimeout_WhenSent_Throws()
    {
        var n = NewProcessing();
        n.MarkAsSent(Now);

        Assert.Throws<ConflictException>(() =>
            n.RecoverFromTimeout(Now.AddHours(1), Timeout, MaxAttempts));
    }
}

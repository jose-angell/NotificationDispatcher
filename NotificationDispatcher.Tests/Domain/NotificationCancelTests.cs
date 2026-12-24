using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Tests.Domain;

public class NotificationCancelTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
    private const int MaxAttempts = 2;

    private static Notification NewNotification() =>
        new("from@example.com", "to@example.com", "Hi", "Body", Now);

    [Fact]
    public void Cancel_WhenPending_SetsCancelled()
    {
        var later = Now.AddMinutes(1);
        var n = NewNotification();

        n.Cancel(later);

        Assert.Equal(NotificationStatus.Cancelled, n.Status);
        Assert.Null(n.NextAttemptAt);
        Assert.Equal(later, n.UpdatedAt);
        Assert.False(n.CanProcess(later, MaxAttempts));
    }

    [Fact]
    public void Cancel_AfterScheduledRetry_KeepsAttemptHistory()
    {
        var later = Now.AddMinutes(1);
        var n = NewNotification();
        n.StartProcessing(Now, MaxAttempts);
        n.ScheduleRetry("boom", Now.AddMinutes(5), Now, MaxAttempts);

        n.Cancel(later);

        Assert.Equal(NotificationStatus.Cancelled, n.Status);
        Assert.Null(n.NextAttemptAt);
        Assert.Equal(1, n.AttemptCount);
        Assert.Equal(Now, n.LastAttemptAt);
        Assert.Equal("boom", n.LastError);
        Assert.Equal(later, n.UpdatedAt);
    }

    [Theory]
    [InlineData(NotificationStatus.Processing)]
    [InlineData(NotificationStatus.Sent)]
    [InlineData(NotificationStatus.Failed)]
    [InlineData(NotificationStatus.Cancelled)]
    public void Cancel_WhenNotPending_Throws(NotificationStatus status)
    {
        var n = NewNotification();
        if (status == NotificationStatus.Cancelled)
            n.Cancel(Now);
        else
            n.StartProcessing(Now, MaxAttempts);
        if (status == NotificationStatus.Sent)
            n.MarkAsSent(Now);
        if (status == NotificationStatus.Failed)
            n.MarkAsFailed("boom", Now);
        var updatedAt = n.UpdatedAt;

        Assert.Equal(status, n.Status);
        Assert.Throws<ConflictException>(() => n.Cancel(Now.AddMinutes(1)));
        Assert.Equal(status, n.Status);
        Assert.Equal(updatedAt, n.UpdatedAt);
    }
}

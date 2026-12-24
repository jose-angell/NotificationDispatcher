using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Tests.Domain;

public class NotificationFailureTests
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

    // MarkAsFailed

    [Fact]
    public void MarkAsFailed_SetsFailedState()
    {
        var later = Now.AddMinutes(1);
        var n = NewProcessing();

        n.MarkAsFailed("SMTP down", later);

        Assert.Equal(NotificationStatus.Failed, n.Status);
        Assert.Equal("SMTP down", n.LastError);
        Assert.Equal(later, n.UpdatedAt);
    }

    [Fact]
    public void MarkAsFailed_WhenPending_Throws() =>
        Assert.Throws<InvalidOperationException>(() => NewNotification().MarkAsFailed("boom", Now));

    [Fact]
    public void MarkAsFailed_WhenAlreadyFailed_Throws()
    {
        var n = NewProcessing();
        n.MarkAsFailed("boom", Now);

        Assert.Throws<InvalidOperationException>(() => n.MarkAsFailed("boom", Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MarkAsFailed_RejectsEmptyError(string? error) =>
        Assert.Throws<DomainException>(() => NewProcessing().MarkAsFailed(error!, Now));

    // ScheduleRetry

    [Fact]
    public void ScheduleRetry_ReturnsToPendingAndSchedules()
    {
        var later = Now.AddMinutes(1);
        var next = Now.AddMinutes(5);
        var n = NewProcessing();

        n.ScheduleRetry("timeout", next, later, MaxAttempts);

        Assert.Equal(NotificationStatus.Pending, n.Status);
        Assert.Equal("timeout", n.LastError);
        Assert.Equal(next, n.NextAttemptAt);
        Assert.Equal(later, n.UpdatedAt);
        Assert.Equal(1, n.AttemptCount);
    }

    [Fact]
    public void ScheduleRetry_WhenPending_Throws() =>
        Assert.Throws<InvalidOperationException>(() =>
            NewNotification().ScheduleRetry("boom", Now.AddMinutes(1), Now, MaxAttempts));

    [Fact]
    public void ScheduleRetry_WhenNoAttemptsLeft_Throws()
    {
        var n = NewProcessing();
        n.ScheduleRetry("first", Now, Now, MaxAttempts);
        n.StartProcessing(Now, MaxAttempts);

        Assert.Equal(2, n.AttemptCount);
        Assert.Throws<InvalidOperationException>(() =>
            n.ScheduleRetry("second", Now.AddMinutes(1), Now, MaxAttempts));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ScheduleRetry_RejectsEmptyError(string? error) =>
        Assert.Throws<DomainException>(() =>
            NewProcessing().ScheduleRetry(error!, Now.AddMinutes(1), Now, MaxAttempts));

    [Fact]
    public void ScheduleRetry_RejectsNextAttemptInThePast() =>
        Assert.Throws<DomainException>(() =>
            NewProcessing().ScheduleRetry("boom", Now.AddSeconds(-1), Now, MaxAttempts));

    // CanProcess / StartProcessing with NextAttemptAt

    [Fact]
    public void CanProcess_BeforeNextAttemptAt_ReturnsFalse()
    {
        var next = Now.AddMinutes(5);
        var n = NewProcessing();
        n.ScheduleRetry("boom", next, Now, MaxAttempts);

        Assert.False(n.CanProcess(next.AddTicks(-1), MaxAttempts));
    }

    [Fact]
    public void CanProcess_AtNextAttemptAt_ReturnsTrue()
    {
        var next = Now.AddMinutes(5);
        var n = NewProcessing();
        n.ScheduleRetry("boom", next, Now, MaxAttempts);

        Assert.True(n.CanProcess(next, MaxAttempts));
    }

    [Fact]
    public void StartProcessing_BeforeNextAttemptAt_Throws()
    {
        var n = NewProcessing();
        n.ScheduleRetry("boom", Now.AddMinutes(5), Now, MaxAttempts);

        Assert.Throws<InvalidOperationException>(() => n.StartProcessing(Now.AddMinutes(1), MaxAttempts));
    }

    [Fact]
    public void StartProcessing_AfterRetry_IncrementsAttemptAndClearsNextAttemptAt()
    {
        var next = Now.AddMinutes(5);
        var n = NewProcessing();
        n.ScheduleRetry("boom", next, Now, MaxAttempts);

        n.StartProcessing(next, MaxAttempts);

        Assert.Equal(NotificationStatus.Processing, n.Status);
        Assert.Equal(2, n.AttemptCount);
        Assert.Equal(next, n.LastAttemptAt);
        Assert.Null(n.NextAttemptAt);
    }
}

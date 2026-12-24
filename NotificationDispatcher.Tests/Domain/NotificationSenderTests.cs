using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Tests.Domain;

public class NotificationSenderTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
    private const int MaxAttempts = 2;

    private static Notification NewNotification(string? sender = null) =>
        new(sender, "to@example.com", "Hi", "Body", Now);

    [Fact]
    public void AssignSender_WithoutSender_AssignsAndAllowsProcessing()
    {
        var later = Now.AddMinutes(1);
        var n = NewNotification();

        n.AssignSender("from@example.com", later);

        Assert.Equal("from@example.com", n.Sender);
        Assert.Equal(later, n.UpdatedAt);
        Assert.True(n.CanProcess(later, MaxAttempts));
    }

    [Fact]
    public void AssignSender_WithDifferentSender_Replaces()
    {
        var later = Now.AddMinutes(1);
        var n = NewNotification("old@example.com");

        n.AssignSender("new@example.com", later);

        Assert.Equal("new@example.com", n.Sender);
        Assert.Equal(later, n.UpdatedAt);
    }

    [Fact]
    public void AssignSender_WithSameSender_DoesNotChangeUpdatedAt()
    {
        var n = NewNotification("from@example.com");

        n.AssignSender("from@example.com", Now.AddMinutes(1));

        Assert.Equal("from@example.com", n.Sender);
        Assert.Null(n.UpdatedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    [InlineData("Name <from@example.com>")]
    public void AssignSender_RejectsInvalidSender(string? sender)
    {
        var n = NewNotification("old@example.com");

        Assert.Throws<DomainException>(() => n.AssignSender(sender!, Now.AddMinutes(1)));

        Assert.Equal("old@example.com", n.Sender);
        Assert.Null(n.UpdatedAt);
    }

    [Theory]
    [InlineData(NotificationStatus.Processing)]
    [InlineData(NotificationStatus.Sent)]
    [InlineData(NotificationStatus.Failed)]
    public void AssignSender_WhenNotPending_Throws(NotificationStatus status)
    {
        var n = NewNotification("old@example.com");
        n.StartProcessing(Now, MaxAttempts);
        if (status == NotificationStatus.Sent)
            n.MarkAsSent(Now);
        if (status == NotificationStatus.Failed)
            n.MarkAsFailed("boom", Now);

        Assert.Equal(status, n.Status);
        Assert.Throws<InvalidOperationException>(() => n.AssignSender("new@example.com", Now));
        Assert.Equal("old@example.com", n.Sender);
    }

    [Fact]
    public void AssignSender_BetweenRetries_ChangesSender()
    {
        var next = Now.AddMinutes(5);
        var n = NewNotification("old@example.com");
        n.StartProcessing(Now, MaxAttempts);
        n.ScheduleRetry("boom", next, Now, MaxAttempts);

        n.AssignSender("new@example.com", next);
        n.StartProcessing(next, MaxAttempts);

        Assert.Equal("new@example.com", n.Sender);
        Assert.Equal(2, n.AttemptCount);
    }
}

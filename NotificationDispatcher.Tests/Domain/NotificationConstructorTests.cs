using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;

namespace NotificationDispatcher.Tests.Domain;

public class NotificationConstructorTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Constructor_SetsInitialValues()
    {
        var n = new Notification("from@example.com", "to@example.com", "Hi", "Body", Now);

        Assert.NotEqual(Guid.Empty, n.Id);
        Assert.Equal("from@example.com", n.Sender);
        Assert.Equal("to@example.com", n.Recipient);
        Assert.Equal("Hi", n.Subject);
        Assert.Equal("Body", n.Message);
        Assert.Equal(NotificationStatus.Pending, n.Status);
        Assert.Equal(0, n.AttemptCount);
        Assert.Equal(Now, n.CreatedAt);
        Assert.Null(n.LastAttemptAt);
        Assert.Null(n.NextAttemptAt);
        Assert.Null(n.LastError);
        Assert.Null(n.UpdatedAt);
        Assert.Null(n.SentAt);
    }

    [Fact]
    public void Constructor_GeneratesDistinctIds()
    {
        var a = new Notification("from@example.com", "to@example.com", "Hi", "Body", Now);
        var b = new Notification("from@example.com", "to@example.com", "Hi", "Body", Now);

        Assert.NotEqual(a.Id, b.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RejectsEmptySender(string sender) =>
        Assert.Throws<DomainException>(() =>
            new Notification(sender, "to@example.com", "Hi", "Body", Now));

    [Fact]
    public void Constructor_AcceptsNullSender()
    {
        var n = new Notification(null, "to@example.com", "Hi", "Body", Now);

        Assert.Null(n.Sender);
        Assert.Equal(NotificationStatus.Pending, n.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RejectsEmptyRecipient(string? recipient) =>
        Assert.Throws<DomainException>(() =>
            new Notification("from@example.com", recipient!, "Hi", "Body", Now));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RejectsEmptySubject(string? subject) =>
        Assert.Throws<DomainException>(() =>
            new Notification("from@example.com", "to@example.com", subject!, "Body", Now));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RejectsEmptyMessage(string? message) =>
        Assert.Throws<DomainException>(() =>
            new Notification("from@example.com", "to@example.com", "Hi", message!, Now));

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("missing-at.example.com")]
    [InlineData("user@")]
    [InlineData("Name <from@example.com>")]
    public void Constructor_RejectsInvalidSender(string sender) =>
        Assert.Throws<DomainException>(() =>
            new Notification(sender, "to@example.com", "Hi", "Body", Now));

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("missing-at.example.com")]
    [InlineData("@example.com")]
    [InlineData("Name <to@example.com>")]
    public void Constructor_RejectsInvalidRecipient(string recipient) =>
        Assert.Throws<DomainException>(() =>
            new Notification("from@example.com", recipient, "Hi", "Body", Now));

    [Fact]
    public void Constructor_AcceptsSubjectAtMaxLength()
    {
        var subject = new string('a', Notification.SubjectMaxLength);

        var n = new Notification("from@example.com", "to@example.com", subject, "Body", Now);

        Assert.Equal(subject, n.Subject);
    }

    [Fact]
    public void Constructor_RejectsTooLongSubject()
    {
        var subject = new string('a', Notification.SubjectMaxLength + 1);

        var ex = Assert.Throws<DomainException>(() =>
            new Notification("from@example.com", "to@example.com", subject, "Body", Now));

        Assert.Equal($"Subject cannot exceed {Notification.SubjectMaxLength} characters.", ex.Message);
    }

    [Fact]
    public void Constructor_RejectsTooLongRecipient()
    {
        var recipient = new string('a', Notification.RecipientMaxLength) + "@example.com";

        var ex = Assert.Throws<DomainException>(() =>
            new Notification("from@example.com", recipient, "Hi", "Body", Now));

        Assert.Equal($"Recipient cannot exceed {Notification.RecipientMaxLength} characters.", ex.Message);
    }
}

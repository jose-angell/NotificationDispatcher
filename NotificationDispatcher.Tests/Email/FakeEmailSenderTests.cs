using NotificationDispatcher.Domain;
using NotificationDispatcher.Email;

namespace NotificationDispatcher.Tests.Email;

public class FakeEmailSenderTests
{
    private static EmailSendRequest RequestTo(string recipient) =>
        new(Guid.NewGuid(), "from@example.com", recipient, "Hi", "Body");

    [Fact]
    public async Task SendAsync_WithRegularRecipient_Succeeds()
    {
        var sender = new FakeEmailSender();

        var result = await sender.SendAsync(RequestTo("to@example.com"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.StartsWith("simulated-", result.ProviderMessageId);
        Assert.Null(result.ErrorType);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task SendAsync_EachSuccess_HasDifferentProviderMessageId()
    {
        var sender = new FakeEmailSender();
        var request = RequestTo("to@example.com");

        var first = await sender.SendAsync(request, CancellationToken.None);
        var second = await sender.SendAsync(request, CancellationToken.None);

        Assert.NotEqual(first.ProviderMessageId, second.ProviderMessageId);
    }

    [Fact]
    public async Task SendAsync_ToTemporaryErrorRecipient_AlwaysFails()
    {
        var sender = new FakeEmailSender();
        var request = RequestTo(FakeEmailSender.TemporaryErrorRecipient);

        var first = await sender.SendAsync(request, CancellationToken.None);
        var second = await sender.SendAsync(request, CancellationToken.None);

        AssertFailure(first, EmailErrorType.TemporaryFailure, "The email provider is temporarily unavailable.");
        AssertFailure(second, EmailErrorType.TemporaryFailure, "The email provider is temporarily unavailable.");
    }

    [Fact]
    public async Task SendAsync_ToInvalidRecipient_Fails()
    {
        var sender = new FakeEmailSender();

        var result = await sender.SendAsync(
            RequestTo(FakeEmailSender.InvalidRecipientRecipient), CancellationToken.None);

        AssertFailure(result, EmailErrorType.InvalidRecipient, "The email provider rejected the recipient.");
    }

    [Fact]
    public async Task SendAsync_ToFailThenSucceed_FailsOnlyTheFirstTime()
    {
        var sender = new FakeEmailSender();
        var request = RequestTo(FakeEmailSender.FailThenSucceedRecipient);

        var first = await sender.SendAsync(request, CancellationToken.None);
        var second = await sender.SendAsync(request, CancellationToken.None);
        var third = await sender.SendAsync(request, CancellationToken.None);

        AssertFailure(first, EmailErrorType.TemporaryFailure, "The email provider is temporarily unavailable.");
        Assert.True(second.IsSuccess);
        Assert.True(third.IsSuccess);
    }

    [Fact]
    public async Task SendAsync_ToFailThenSucceed_TracksEachNotification()
    {
        var sender = new FakeEmailSender();
        await sender.SendAsync(RequestTo(FakeEmailSender.FailThenSucceedRecipient), CancellationToken.None);

        var other = await sender.SendAsync(
            RequestTo(FakeEmailSender.FailThenSucceedRecipient), CancellationToken.None);

        Assert.False(other.IsSuccess);
    }

    [Fact]
    public async Task SendAsync_WithCancelledToken_DoesNotCountAsFirstAttempt()
    {
        var sender = new FakeEmailSender();
        var request = RequestTo(FakeEmailSender.FailThenSucceedRecipient);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sender.SendAsync(request, new CancellationToken(canceled: true)));

        var result = await sender.SendAsync(request, CancellationToken.None);

        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData(FakeEmailSender.TimeoutRecipient)]
    [InlineData("TIMEOUT@Simulated.Test")]
    public async Task SendAsync_ToTimeoutRecipient_RespondsOnlyWhenCancelled(string recipient)
    {
        var sender = new FakeEmailSender();
        using var cancellation = new CancellationTokenSource();

        var sending = sender.SendAsync(RequestTo(recipient), cancellation.Token);
        Assert.False(sending.IsCompleted);
        cancellation.Cancel();

        // WaitAsync evita que el test se quede colgado si el token se ignora.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sending.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SendAsync_ReservedRecipient_IgnoresCase()
    {
        var sender = new FakeEmailSender();

        var result = await sender.SendAsync(
            RequestTo("Invalid-Recipient@Simulated.Test"), CancellationToken.None);

        Assert.Equal(EmailErrorType.InvalidRecipient, result.ErrorType);
    }

    [Theory]
    [InlineData("temporary-error@example.com")]
    [InlineData("timeout@example.com")]
    [InlineData("other@simulated.test")]
    public async Task SendAsync_ToSimilarRecipient_Succeeds(string recipient)
    {
        var sender = new FakeEmailSender();

        var result = await sender.SendAsync(RequestTo(recipient), CancellationToken.None);

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(FakeEmailSender.TemporaryErrorRecipient)]
    [InlineData(FakeEmailSender.InvalidRecipientRecipient)]
    [InlineData(FakeEmailSender.FailThenSucceedRecipient)]
    [InlineData(FakeEmailSender.TimeoutRecipient)]
    public void ReservedRecipients_AreAcceptedByNotification(string recipient)
    {
        var notification = new Notification("from@example.com", recipient, "Hi", "Body", DateTime.UtcNow);

        Assert.Equal(recipient, notification.Recipient);
    }

    private static void AssertFailure(EmailSendResult result, EmailErrorType errorType, string message)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(errorType, result.ErrorType);
        Assert.Equal(message, result.ErrorMessage);
        Assert.Null(result.ProviderMessageId);
    }

    [Fact]
    public async Task SendAsync_WithCancelledToken_Throws()
    {
        var sender = new FakeEmailSender();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sender.SendAsync(RequestTo("to@example.com"), new CancellationToken(canceled: true)));
    }
}

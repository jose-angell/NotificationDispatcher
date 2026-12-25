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
    public async Task SendAsync_WithCancelledToken_Throws()
    {
        var sender = new FakeEmailSender();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sender.SendAsync(RequestTo("to@example.com"), new CancellationToken(canceled: true)));
    }
}

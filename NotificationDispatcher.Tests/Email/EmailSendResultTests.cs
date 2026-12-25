using NotificationDispatcher.Email;

namespace NotificationDispatcher.Tests.Email;

public class EmailSendResultTests
{
    [Fact]
    public void Success_HasOnlyProviderMessageId()
    {
        var result = EmailSendResult.Success("simulated-1");

        Assert.True(result.IsSuccess);
        Assert.Equal("simulated-1", result.ProviderMessageId);
        Assert.Null(result.ErrorType);
        Assert.Null(result.ErrorMessage);
    }

    [Theory]
    [InlineData(EmailErrorType.TemporaryFailure)]
    [InlineData(EmailErrorType.InvalidRecipient)]
    [InlineData(EmailErrorType.Timeout)]
    public void Failure_HasOnlyErrorData(EmailErrorType errorType)
    {
        var result = EmailSendResult.Failure(errorType, "boom");

        Assert.False(result.IsSuccess);
        Assert.Equal(errorType, result.ErrorType);
        Assert.Equal("boom", result.ErrorMessage);
        Assert.Null(result.ProviderMessageId);
    }
}

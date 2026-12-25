namespace NotificationDispatcher.Email;

public record EmailSendResult
{
    // Constructor privado: solo Success y Failure crean resultados, así no hay combinaciones incoherentes.
    private EmailSendResult(
        bool isSuccess, EmailErrorType? errorType, string? errorMessage, string? providerMessageId)
    {
        IsSuccess = isSuccess;
        ErrorType = errorType;
        ErrorMessage = errorMessage;
        ProviderMessageId = providerMessageId;
    }

    public bool IsSuccess { get; }
    public EmailErrorType? ErrorType { get; }
    public string? ErrorMessage { get; }
    public string? ProviderMessageId { get; }

    public static EmailSendResult Success(string providerMessageId) =>
        new(true, null, null, providerMessageId);

    public static EmailSendResult Failure(EmailErrorType errorType, string errorMessage) =>
        new(false, errorType, errorMessage, null);
}

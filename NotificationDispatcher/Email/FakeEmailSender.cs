using System.Collections.Concurrent;
using System.Diagnostics;

namespace NotificationDispatcher.Email;

// Simula un proveedor de correo externo. No accede a la red ni envía correos reales.
// El destinatario elige el escenario; cualquier otra dirección se envía con éxito.
public class FakeEmailSender : IEmailSender
{
    public const string TemporaryErrorRecipient = "temporary-error@simulated.test";
    public const string InvalidRecipientRecipient = "invalid-recipient@simulated.test";
    public const string FailThenSucceedRecipient = "fail-then-succeed@simulated.test";
    public const string TimeoutRecipient = "timeout@simulated.test";

    private const string TemporaryErrorMessage = "The email provider is temporarily unavailable.";
    private const string InvalidRecipientMessage = "The email provider rejected the recipient.";

    // Notificaciones que ya fallaron con FailThenSucceedRecipient. Se pierde al reiniciar.
    private readonly ConcurrentDictionary<Guid, bool> _failedOnce = new();

    public Task<EmailSendResult> SendAsync(EmailSendRequest request, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<EmailSendResult>(cancellationToken);

        if (IsRecipient(request, TimeoutRecipient))
            return NeverRespondAsync(cancellationToken);

        return Task.FromResult(Respond(request));
    }

    // Simula un servicio colgado: solo termina cuando quien llama cancela el token.
    private static async Task<EmailSendResult> NeverRespondAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new UnreachableException();
    }

    private EmailSendResult Respond(EmailSendRequest request)
    {
        if (IsRecipient(request, TemporaryErrorRecipient))
            return TemporaryFailure();

        if (IsRecipient(request, InvalidRecipientRecipient))
            return EmailSendResult.Failure(EmailErrorType.InvalidRecipient, InvalidRecipientMessage);

        if (IsRecipient(request, FailThenSucceedRecipient) && _failedOnce.TryAdd(request.NotificationId, true))
            return TemporaryFailure();

        return EmailSendResult.Success($"simulated-{Guid.NewGuid()}");
    }

    private static bool IsRecipient(EmailSendRequest request, string recipient) =>
        string.Equals(request.Recipient, recipient, StringComparison.OrdinalIgnoreCase);

    private static EmailSendResult TemporaryFailure() =>
        EmailSendResult.Failure(EmailErrorType.TemporaryFailure, TemporaryErrorMessage);
}

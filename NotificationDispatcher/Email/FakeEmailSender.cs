namespace NotificationDispatcher.Email;

// Simula un proveedor de correo externo. No accede a la red ni envía correos reales.
public class FakeEmailSender : IEmailSender
{
    public Task<EmailSendResult> SendAsync(EmailSendRequest request, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<EmailSendResult>(cancellationToken);

        return Task.FromResult(EmailSendResult.Success($"simulated-{Guid.NewGuid()}"));
    }
}

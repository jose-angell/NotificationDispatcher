using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Email;
using NotificationDispatcher.Options;
using NotificationDispatcher.Persistence;

namespace NotificationDispatcher.Processing;

// Envía un lote de notificaciones pendientes, una a una, guardando cada resultado antes de seguir.
public class NotificationProcessor(
    AppDbContext dbContext,
    IEmailSender emailSender,
    IOptions<NotificationProcessingOptions> options,
    TimeProvider timeProvider,
    ILogger<NotificationProcessor> logger) : INotificationProcessor
{
    // LastError se devuelve al consultar la notificación: nunca lleva el detalle de una excepción.
    private const string SendTimeoutError = "The email provider did not respond in time.";
    private const string UnexpectedSendError = "Unexpected email provider error.";

    private readonly NotificationProcessingOptions _options = options.Value;

    public async Task<ProcessingResult> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        List<Notification> batch;
        try
        {
            // Antes de elegir el lote: las que vuelven a Pending pueden entrar en este mismo ciclo.
            if (!await RecoverExpiredAsync(cancellationToken))
                return new ProcessingResult(0, 0, 0, 0, ProcessingStatus.InfrastructureFailure);
            batch = await GetBatchAsync(cancellationToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Could not read the notifications to process.");
            return new ProcessingResult(0, 0, 0, 0, ProcessingStatus.InfrastructureFailure);
        }

        if (batch.Count == 0)
        {
            logger.LogDebug("There are no notifications to process.");
            return new ProcessingResult(0, 0, 0, 0, ProcessingStatus.NoWork);
        }

        int sent = 0, failed = 0, retryScheduled = 0;

        ProcessingResult Result(ProcessingStatus status) =>
            new(sent + failed + retryScheduled, sent, failed, retryScheduled, status);

        foreach (var notification in batch)
        {
            // Con el apagado pedido no se empieza otra: las restantes siguen en Pending.
            // La que ya está en curso se termina y se guarda.
            if (cancellationToken.IsCancellationRequested)
                break;

            // El intento queda guardado antes de llamar al proveedor. Si no se puede,
            // no se envía y no hay nada que perder: no se reintenta.
            StartAttempt(notification);
            var saved = await SaveAsync(notification, maxRetries: 0);

            if (saved == SaveOutcome.Saved)
            {
                var sendResult = await SendAsync(notification);
                ApplyResult(notification, sendResult);
                // El correo ya salió: se insiste en guardar, sin repetir el envío.
                saved = await SaveAsync(notification, _options.PersistenceMaxRetries);
            }

            if (saved == SaveOutcome.Failed)
                return Result(ProcessingStatus.InfrastructureFailure);
            if (saved == SaveOutcome.Conflict)
                continue;

            switch (notification.Status)
            {
                case NotificationStatus.Sent:
                    sent++;
                    break;
                case NotificationStatus.Failed:
                    failed++;
                    break;
                case NotificationStatus.Pending:
                    retryScheduled++;
                    logger.LogWarning(
                        "Notification {NotificationId} will be retried after attempt {AttemptCount}, not before {NextAttemptAt}.",
                        notification.Id, notification.AttemptCount, notification.NextAttemptAt);
                    break;
            }
        }

        var result = Result(ProcessingStatus.Completed);

        logger.LogInformation(
            "Batch processed: {ProcessedCount} processed, {SentCount} sent, {FailedCount} failed, {RetryScheduledCount} scheduled for retry.",
            result.ProcessedCount, result.SentCount, result.FailedCount, result.RetryScheduledCount);

        return result;
    }

    // Recupera las que siguen en Processing desde hace demasiado. No llama al proveedor
    // ni cuenta en el resultado, que solo refleja envíos. Devuelve false si no se pudo guardar.
    private async Task<bool> RecoverExpiredAsync(CancellationToken cancellationToken)
    {
        foreach (var notification in await GetExpiredAsync(cancellationToken))
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            notification.RecoverFromTimeout(UtcNow(), _options.ProcessingTimeout, _options.MaxAttempts);

            // No hay ningún envío que proteger: si falla, se recuperará en otro ciclo.
            var saved = await SaveAsync(notification, maxRetries: 0);
            if (saved == SaveOutcome.Failed)
                return false;
            if (saved == SaveOutcome.Conflict)
                continue;

            logger.LogWarning(
                "Notification {NotificationId} exceeded the processing timeout after attempt {AttemptCount}; its status is now {Status}.",
                notification.Id, notification.AttemptCount, notification.Status);
        }

        return true;
    }

    // La misma condición que Notification.IsProcessingExpired, en una forma que SQL puede filtrar.
    private Task<List<Notification>> GetExpiredAsync(CancellationToken cancellationToken)
    {
        var startedBefore = UtcNow() - _options.ProcessingTimeout;

        return dbContext.Notifications
            .Where(n => n.Status == NotificationStatus.Processing && n.LastAttemptAt <= startedBefore)
            .OrderBy(n => n.LastAttemptAt)
            .ThenBy(n => n.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);
    }

    // No se filtra por Sender: se asigna justo antes de procesar.
    private Task<List<Notification>> GetBatchAsync(CancellationToken cancellationToken)
    {
        var utcNow = UtcNow();
        var maxAttempts = _options.MaxAttempts;

        return dbContext.Notifications
            .Where(n => n.Status == NotificationStatus.Pending
                && n.AttemptCount < maxAttempts
                && (n.NextAttemptAt == null || n.NextAttemptAt <= utcNow))
            .OrderBy(n => n.CreatedAt)
            .ThenBy(n => n.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);
    }

    private void StartAttempt(Notification notification)
    {
        var utcNow = UtcNow();

        // El arranque garantiza que hay un remitente válido configurado.
        notification.AssignSender(_options.Sender!, utcNow);
        notification.StartProcessing(utcNow, _options.MaxAttempts);
    }

    private async Task<SaveOutcome> SaveAsync(Notification notification, int maxRetries)
    {
        for (var retry = 0; ; retry++)
        {
            try
            {
                await dbContext.SaveChangesAsync(CancellationToken.None);
                return SaveOutcome.Saved;
            }
            // Otro proceso cambió la fila: no se sobrescribe.
            catch (DbUpdateConcurrencyException)
            {
                logger.LogWarning(
                    "Notification {NotificationId} was modified by another process and was not saved.",
                    notification.Id);
                // Si siguiera en el contexto, haría fallar los guardados siguientes.
                dbContext.Entry(notification).State = EntityState.Detached;
                return SaveOutcome.Conflict;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not save notification {NotificationId}.", notification.Id);
                if (retry >= maxRetries)
                    return SaveOutcome.Failed;
            }

            await Task.Delay(_options.PersistenceRetryDelay, timeProvider);
        }
    }

    private async Task<EmailSendResult> SendAsync(Notification notification)
    {
        var request = new EmailSendRequest(
            notification.Id,
            notification.Sender!,
            notification.Recipient,
            notification.Subject,
            notification.Message);

        // Solo el límite de tiempo corta un envío en curso.
        using var timeout = new CancellationTokenSource(_options.SendTimeout, timeProvider);

        try
        {
            return await emailSender.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return EmailSendResult.Failure(EmailErrorType.Timeout, SendTimeoutError);
        }
        // Un fallo inesperado del proveedor se trata como temporal y no detiene el lote.
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "The email provider failed unexpectedly for notification {NotificationId}.",
                notification.Id);
            return EmailSendResult.Failure(EmailErrorType.TemporaryFailure, UnexpectedSendError);
        }
    }

    private void ApplyResult(Notification notification, EmailSendResult result)
    {
        var utcNow = UtcNow();

        if (result.IsSuccess)
        {
            notification.MarkAsSent(utcNow);
            return;
        }

        var error = ToLastError(result.ErrorMessage);

        if (result.ErrorType != EmailErrorType.InvalidRecipient
            && notification.AttemptCount < _options.MaxAttempts)
        {
            notification.ScheduleRetry(error, utcNow + _options.RetryDelay, utcNow, _options.MaxAttempts);
        }
        else
        {
            notification.MarkAsFailed(error, utcNow);
        }
    }

    private static string ToLastError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return UnexpectedSendError;

        return message.Length <= Notification.LastErrorMaxLength
            ? message
            : message[..Notification.LastErrorMaxLength];
    }

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    private enum SaveOutcome { Saved, Conflict, Failed }
}

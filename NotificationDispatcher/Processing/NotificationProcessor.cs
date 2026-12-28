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
        var batch = await GetBatchAsync(cancellationToken);
        if (batch.Count == 0)
        {
            logger.LogDebug("There are no notifications to process.");
            return new ProcessingResult(0, 0, 0, 0, ProcessingStatus.NoWork);
        }

        int sent = 0, failed = 0, retryScheduled = 0;

        foreach (var notification in batch)
        {
            // El intento queda guardado antes de llamar al proveedor.
            await StartAttemptAsync(notification);

            var sendResult = await SendAsync(notification);
            ApplyResult(notification, sendResult);
            await dbContext.SaveChangesAsync(CancellationToken.None);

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

        var result = new ProcessingResult(
            sent + failed + retryScheduled, sent, failed, retryScheduled, ProcessingStatus.Completed);

        logger.LogInformation(
            "Batch processed: {ProcessedCount} processed, {SentCount} sent, {FailedCount} failed, {RetryScheduledCount} scheduled for retry.",
            result.ProcessedCount, result.SentCount, result.FailedCount, result.RetryScheduledCount);

        return result;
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

    private async Task StartAttemptAsync(Notification notification)
    {
        var utcNow = UtcNow();

        // El arranque garantiza que hay un remitente válido configurado.
        notification.AssignSender(_options.Sender!, utcNow);
        notification.StartProcessing(utcNow, _options.MaxAttempts);
        await dbContext.SaveChangesAsync(CancellationToken.None);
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
}

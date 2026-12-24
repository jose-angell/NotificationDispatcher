using Microsoft.EntityFrameworkCore;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;
using NotificationDispatcher.Persistence;

namespace NotificationDispatcher.Application;

public class NotificationService(AppDbContext dbContext)
{
    public async Task<Guid> CreateNotificationAsync(
        CreateNotificationRequest request, CancellationToken cancellationToken = default)
    {
        // El remitente sale de la configuración y se asigna al iniciar el envío.
        var notification = new Notification(
            sender: null, request.Recipient, request.Subject, request.Message, DateTime.UtcNow);

        dbContext.Notifications.Add(notification);
        await dbContext.SaveChangesAsync(cancellationToken);

        return notification.Id;
    }

    public async Task<NotificationResultResponse> GetNotificationByIdAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var response = await dbContext.Notifications
            .AsNoTracking()
            .Where(n => n.Id == id)
            .Select(n => new NotificationResultResponse(
                n.Id,
                n.Status,
                n.AttemptCount,
                n.LastAttemptAt,
                n.NextAttemptAt,
                n.LastError,
                n.SentAt))
            .SingleOrDefaultAsync(cancellationToken);

        return response ?? throw new NotFoundException($"Notification {id} was not found.");
    }

    public async Task CancelNotificationAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var notification = await dbContext.Notifications
            .SingleOrDefaultAsync(n => n.Id == id, cancellationToken)
            ?? throw new NotFoundException($"Notification {id} was not found.");

        notification.Cancel(DateTime.UtcNow);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

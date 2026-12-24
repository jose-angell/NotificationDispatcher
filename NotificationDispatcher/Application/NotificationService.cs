using NotificationDispatcher.Domain;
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
}

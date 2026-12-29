using Microsoft.EntityFrameworkCore;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;
using NotificationDispatcher.Persistence;

namespace NotificationDispatcher.Application;

public class NotificationService(AppDbContext dbContext)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxPage = 1_000_000;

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

    public async Task<NotificationListResponse> ListNotificationsAsync(
        NotificationStatus? status, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        if (page is < 1 or > MaxPage)
            throw new DomainException($"Page must be between 1 and {MaxPage}.");
        if (pageSize is < 1 or > MaxPageSize)
            throw new DomainException($"PageSize must be between 1 and {MaxPageSize}.");

        var query = dbContext.Notifications.AsNoTracking();
        if (status is not null)
            query = query.Where(n => n.Status == status);

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(n => new NotificationListItemResponse(
                n.Id,
                n.Status,
                n.AttemptCount,
                n.LastAttemptAt,
                n.NextAttemptAt,
                n.LastError,
                n.SentAt,
                n.CreatedAt))
            .ToListAsync(cancellationToken);

        return new NotificationListResponse(items, page, pageSize, totalCount);
    }

    public async Task CancelNotificationAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var notification = await dbContext.Notifications
            .SingleOrDefaultAsync(n => n.Id == id, cancellationToken)
            ?? throw new NotFoundException($"Notification {id} was not found.");

        notification.Cancel(DateTime.UtcNow);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        // Otro proceso la cambió desde que se leyó, por ejemplo al iniciar su envío.
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException(
                $"Notification {id} was modified by another process and was not cancelled.");
        }
    }
}

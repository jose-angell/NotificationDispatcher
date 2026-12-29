using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NotificationDispatcher.Application;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Domain.Exceptions;
using NotificationDispatcher.Persistence;

namespace NotificationDispatcher.Tests.Application;

public class NotificationServiceTests
{
    // xUnit crea una instancia por test, así que cada test tiene su propia base.
    private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;

    private AppDbContext NewContext() => new(_options);

    private sealed class ConcurrencyConflictInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            throw new DbUpdateConcurrencyException("The row was modified.");
    }

    [Fact]
    public async Task CreateNotificationAsync_SavesPendingNotification()
    {
        await using var writeContext = NewContext();
        var service = new NotificationService(writeContext);

        var id = await service.CreateNotificationAsync(
            new CreateNotificationRequest("to@example.com", "Hi", "Body"));

        await using var readContext = NewContext();
        var saved = await readContext.Notifications.SingleAsync();
        Assert.Equal(id, saved.Id);
        Assert.Equal("to@example.com", saved.Recipient);
        Assert.Equal("Hi", saved.Subject);
        Assert.Equal("Body", saved.Message);
        Assert.Equal(NotificationStatus.Pending, saved.Status);
        Assert.Null(saved.Sender);
        Assert.Equal(0, saved.AttemptCount);
    }

    [Theory]
    [InlineData("not-an-email", "Hi", "Body")]
    [InlineData("to@example.com", "", "Body")]
    [InlineData("to@example.com", "Hi", "")]
    public async Task CreateNotificationAsync_WithInvalidData_ThrowsAndSavesNothing(
        string recipient, string subject, string message)
    {
        await using var writeContext = NewContext();
        var service = new NotificationService(writeContext);

        await Assert.ThrowsAsync<DomainException>(() =>
            service.CreateNotificationAsync(new CreateNotificationRequest(recipient, subject, message)));

        await using var readContext = NewContext();
        Assert.Empty(await readContext.Notifications.ToListAsync());
    }

    // Un reintento programado y un envío correcto cubren entre los dos todos los campos con valor.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetNotificationByIdAsync_ReturnsSavedResult(bool sent)
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        var notification = new Notification("from@example.com", "to@example.com", "Hi", "Body", now);
        notification.StartProcessing(now, maxAttempts: 2);
        if (sent)
            notification.MarkAsSent(now.AddMinutes(1));
        else
            notification.ScheduleRetry("boom", now.AddMinutes(5), now, maxAttempts: 2);

        await using var writeContext = NewContext();
        writeContext.Notifications.Add(notification);
        await writeContext.SaveChangesAsync();

        await using var readContext = NewContext();
        var response = await new NotificationService(readContext).GetNotificationByIdAsync(notification.Id);

        var expected = new NotificationResultResponse(
            notification.Id,
            sent ? NotificationStatus.Sent : NotificationStatus.Pending,
            AttemptCount: 1,
            LastAttemptAt: now,
            NextAttemptAt: sent ? null : now.AddMinutes(5),
            LastError: sent ? null : "boom",
            SentAt: sent ? now.AddMinutes(1) : null);
        Assert.Equal(expected, response);
    }

    [Fact]
    public async Task GetNotificationByIdAsync_WithUnknownId_Throws()
    {
        await using var context = NewContext();
        var service = new NotificationService(context);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetNotificationByIdAsync(Guid.NewGuid()));
    }

    // Cada notificación se crea un minuto después de la anterior.
    private async Task<List<Notification>> SeedAsync(int count)
    {
        var start = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        var notifications = Enumerable.Range(0, count)
            .Select(i => new Notification(null, "to@example.com", "Hi", "Body", start.AddMinutes(i)))
            .ToList();

        await using var context = NewContext();
        context.Notifications.AddRange(notifications);
        await context.SaveChangesAsync();

        return notifications;
    }

    [Theory]
    [InlineData(1, 20)]
    [InlineData(2, 5)]
    [InlineData(3, 0)]
    public async Task ListNotificationsAsync_ReturnsRequestedPageNewestFirst(int page, int count)
    {
        var seeded = await SeedAsync(25);
        await using var context = NewContext();

        var response = await new NotificationService(context)
            .ListNotificationsAsync(status: null, page, pageSize: 20);

        var expected = seeded.OrderByDescending(n => n.CreatedAt)
            .Skip((page - 1) * 20).Take(20).Select(n => n.Id);
        Assert.Equal(expected, response.Items.Select(item => item.Id));
        Assert.Equal(count, response.Items.Count);
        Assert.Equal(page, response.Page);
        Assert.Equal(20, response.PageSize);
        Assert.Equal(25, response.TotalCount);
    }

    [Fact]
    public async Task ListNotificationsAsync_WithSameCreationDate_OrdersByIdDescending()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        var notifications = Enumerable.Range(0, 5)
            .Select(_ => new Notification(null, "to@example.com", "Hi", "Body", now))
            .ToList();
        await using var writeContext = NewContext();
        writeContext.Notifications.AddRange(notifications);
        await writeContext.SaveChangesAsync();

        await using var readContext = NewContext();
        var response = await new NotificationService(readContext)
            .ListNotificationsAsync(status: null, page: 1, pageSize: 20);

        Assert.Equal(
            notifications.Select(n => n.Id).OrderByDescending(id => id),
            response.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task ListNotificationsAsync_WithStatus_FiltersItemsAndTotal()
    {
        var seeded = await SeedAsync(3);
        await using var writeContext = NewContext();
        await new NotificationService(writeContext).CancelNotificationAsync(seeded[1].Id);

        await using var readContext = NewContext();
        var response = await new NotificationService(readContext)
            .ListNotificationsAsync(NotificationStatus.Cancelled, page: 1, pageSize: 20);

        Assert.Equal(seeded[1].Id, Assert.Single(response.Items).Id);
        Assert.Equal(1, response.TotalCount);
    }

    [Fact]
    public async Task ListNotificationsAsync_ReturnsSavedFields()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        var notification = new Notification("from@example.com", "to@example.com", "Hi", "Body", now);
        notification.StartProcessing(now, maxAttempts: 2);
        notification.ScheduleRetry("boom", now.AddMinutes(5), now, maxAttempts: 2);
        await using var writeContext = NewContext();
        writeContext.Notifications.Add(notification);
        await writeContext.SaveChangesAsync();

        await using var readContext = NewContext();
        var response = await new NotificationService(readContext)
            .ListNotificationsAsync(status: null, page: 1, pageSize: 20);

        var expected = new NotificationListItemResponse(
            notification.Id,
            NotificationStatus.Pending,
            AttemptCount: 1,
            LastAttemptAt: now,
            NextAttemptAt: now.AddMinutes(5),
            LastError: "boom",
            SentAt: null,
            CreatedAt: now);
        Assert.Equal(expected, Assert.Single(response.Items));
    }

    [Theory]
    [InlineData(0, 20, "Page must be between 1 and 1000000.")]
    [InlineData(1_000_001, 20, "Page must be between 1 and 1000000.")]
    [InlineData(1, 0, "PageSize must be between 1 and 100.")]
    [InlineData(1, 101, "PageSize must be between 1 and 100.")]
    public async Task ListNotificationsAsync_WithValuesOutOfRange_Throws(
        int page, int pageSize, string message)
    {
        await using var context = NewContext();
        var service = new NotificationService(context);

        var exception = await Assert.ThrowsAsync<DomainException>(() =>
            service.ListNotificationsAsync(status: null, page, pageSize));

        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public async Task CancelNotificationAsync_SavesCancelledStatus()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        var notification = new Notification("from@example.com", "to@example.com", "Hi", "Body", now);
        notification.StartProcessing(now, maxAttempts: 2);
        notification.ScheduleRetry("boom", now.AddMinutes(5), now, maxAttempts: 2);

        await using var seedContext = NewContext();
        seedContext.Notifications.Add(notification);
        await seedContext.SaveChangesAsync();

        await using var writeContext = NewContext();
        var before = DateTime.UtcNow;
        await new NotificationService(writeContext).CancelNotificationAsync(notification.Id);
        var after = DateTime.UtcNow;

        await using var readContext = NewContext();
        var saved = await readContext.Notifications.SingleAsync();
        Assert.Equal(NotificationStatus.Cancelled, saved.Status);
        Assert.Null(saved.NextAttemptAt);
        Assert.NotNull(saved.UpdatedAt);
        Assert.InRange(saved.UpdatedAt.Value, before, after);
    }

    [Fact]
    public async Task CancelNotificationAsync_WithConcurrentChange_ThrowsConflict()
    {
        await using var seedContext = NewContext();
        var id = await new NotificationService(seedContext).CreateNotificationAsync(
            new CreateNotificationRequest("to@example.com", "Hi", "Body"));

        // InMemory no reproduce xmin: el conflicto se provoca al guardar.
        var options = new DbContextOptionsBuilder<AppDbContext>(_options)
            .AddInterceptors(new ConcurrencyConflictInterceptor())
            .Options;
        await using var context = new AppDbContext(options);

        await Assert.ThrowsAsync<ConflictException>(() =>
            new NotificationService(context).CancelNotificationAsync(id));

        await using var readContext = NewContext();
        Assert.Equal(NotificationStatus.Pending, (await readContext.Notifications.SingleAsync()).Status);
    }

    [Fact]
    public async Task CancelNotificationAsync_WithUnknownId_Throws()
    {
        await using var context = NewContext();
        var service = new NotificationService(context);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.CancelNotificationAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task CancelNotificationAsync_WhenAlreadyCancelled_Throws()
    {
        await using var context = NewContext();
        var service = new NotificationService(context);
        var id = await service.CreateNotificationAsync(
            new CreateNotificationRequest("to@example.com", "Hi", "Body"));
        await service.CancelNotificationAsync(id);

        await Assert.ThrowsAsync<ConflictException>(() => service.CancelNotificationAsync(id));
    }
}

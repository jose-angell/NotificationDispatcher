using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Options;
using NotificationDispatcher.Persistence;
using NotificationDispatcher.Processing;

namespace NotificationDispatcher.Tests.Processing;

public class NotificationProcessorTests
{
    private const int MaxAttempts = 2;
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;

    private readonly CapturingLogger<NotificationProcessor> _logger = new();

    private AppDbContext NewContext() => new(_options);

    private static Notification NewNotification() =>
        new("from@example.com", "to@example.com", "Hi", "Body", Now.AddHours(-1));

    private async Task SaveAsync(Notification notification)
    {
        await using var context = NewContext();
        context.Notifications.Add(notification);
        await context.SaveChangesAsync();
    }

    private async Task<ProcessingResult> ProcessAsync()
    {
        await using var context = NewContext();
        var processor = new NotificationProcessor(
            context,
            Microsoft.Extensions.Options.Options.Create(
                new NotificationProcessingOptions { MaxAttempts = MaxAttempts }),
            new FakeTimeProvider(new DateTimeOffset(Now)),
            _logger);

        return await processor.ProcessPendingAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithPendingNotification_LogsAndDoesNotModifyIt()
    {
        // Sin remitente: también cuenta como pendiente.
        var notification = new Notification(null, "to@example.com", "Hi", "Body", Now.AddHours(-1));
        await SaveAsync(notification);

        var result = await ProcessAsync();

        Assert.Equal(ProcessingStatus.NoWork, result.Status);
        Assert.Equal(LogLevel.Information, Assert.Single(_logger.Entries).Level);
        await using var context = NewContext();
        var saved = await context.Notifications.SingleAsync();
        Assert.Equal(NotificationStatus.Pending, saved.Status);
        Assert.Equal(0, saved.AttemptCount);
        Assert.Null(saved.Sender);
        Assert.Null(saved.UpdatedAt);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithDueRetry_Logs()
    {
        var notification = NewNotification();
        notification.StartProcessing(Now.AddMinutes(-10), MaxAttempts);
        notification.ScheduleRetry("error", Now, Now.AddMinutes(-10), MaxAttempts);
        await SaveAsync(notification);

        await ProcessAsync();

        Assert.Single(_logger.Entries);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithoutNotifications_DoesNotLog()
    {
        Assert.Equal(ProcessingStatus.NoWork, (await ProcessAsync()).Status);

        Assert.Empty(_logger.Entries);
    }

    [Theory]
    [InlineData("future-retry")]
    [InlineData("no-attempts-left")]
    [InlineData("processing")]
    [InlineData("sent")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    public async Task ProcessPendingAsync_WithoutProcessableNotification_DoesNotLog(string scenario)
    {
        var notification = NewNotification();
        switch (scenario)
        {
            case "future-retry":
                notification.StartProcessing(Now, MaxAttempts);
                notification.ScheduleRetry("error", Now.AddSeconds(1), Now, MaxAttempts);
                break;
            case "no-attempts-left":
                // Pendiente con los intentos agotados: se consumieron con un máximo mayor.
                for (var i = 0; i < MaxAttempts; i++)
                {
                    notification.StartProcessing(Now, MaxAttempts + 1);
                    notification.ScheduleRetry("error", Now, Now, MaxAttempts + 1);
                }
                break;
            case "processing":
                notification.StartProcessing(Now, MaxAttempts);
                break;
            case "sent":
                notification.StartProcessing(Now, MaxAttempts);
                notification.MarkAsSent(Now);
                break;
            case "failed":
                notification.StartProcessing(Now, MaxAttempts);
                notification.MarkAsFailed("error", Now);
                break;
            case "cancelled":
                notification.Cancel(Now);
                break;
        }
        await SaveAsync(notification);

        Assert.Equal(ProcessingStatus.NoWork, (await ProcessAsync()).Status);

        Assert.Empty(_logger.Entries);
    }
}

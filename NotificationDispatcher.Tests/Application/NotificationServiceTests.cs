using Microsoft.EntityFrameworkCore;
using NotificationDispatcher.Application;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Persistence;

namespace NotificationDispatcher.Tests.Application;

public class NotificationServiceTests
{
    // xUnit crea una instancia por test, así que cada test tiene su propia base.
    private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;

    private AppDbContext NewContext() => new(_options);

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

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            service.CreateNotificationAsync(new CreateNotificationRequest(recipient, subject, message)));

        await using var readContext = NewContext();
        Assert.Empty(await readContext.Notifications.ToListAsync());
    }
}

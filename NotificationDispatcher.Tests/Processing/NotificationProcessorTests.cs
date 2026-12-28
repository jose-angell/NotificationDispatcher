using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Email;
using NotificationDispatcher.Options;
using NotificationDispatcher.Persistence;
using NotificationDispatcher.Processing;

namespace NotificationDispatcher.Tests.Processing;

public class NotificationProcessorTests
{
    private const int MaxAttempts = 2;
    private const string ConfiguredSender = "configured@example.com";
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(5);

    private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;

    private readonly CapturingLogger<NotificationProcessor> _logger = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(Now));
    // El mismo simulador durante todo el test: recuerda los fallos de fail-then-succeed.
    private readonly RecordingSender _sender = new();

    private AppDbContext NewContext() => new(_options);

    private static Notification NewNotification(
        string recipient = "to@example.com", DateTime? createdAt = null) =>
        new(null, recipient, "Secret subject", "Secret body", createdAt ?? Now.AddHours(-1));

    private async Task SaveAsync(params Notification[] notifications)
    {
        await using var context = NewContext();
        context.Notifications.AddRange(notifications);
        await context.SaveChangesAsync();
    }

    private async Task<Notification> LoadAsync(Notification notification)
    {
        await using var context = NewContext();
        return await context.Notifications.SingleAsync(n => n.Id == notification.Id);
    }

    private async Task<ProcessingResult> ProcessAsync(int batchSize = 50)
    {
        await using var context = NewContext();
        var processor = new NotificationProcessor(
            context,
            _sender,
            Microsoft.Extensions.Options.Options.Create(new NotificationProcessingOptions
            {
                BatchSize = batchSize,
                MaxAttempts = MaxAttempts,
                Sender = ConfiguredSender
            }),
            _time,
            _logger);

        return await processor.ProcessPendingAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ProcessPendingAsync_SendsTheOldestNotificationsUpToTheBatchSize()
    {
        var newest = NewNotification(createdAt: Now.AddMinutes(-1));
        var oldest = NewNotification(createdAt: Now.AddMinutes(-3));
        var middle = NewNotification(createdAt: Now.AddMinutes(-2));
        await SaveAsync(newest, oldest, middle);

        var result = await ProcessAsync(batchSize: 2);

        Assert.Equal(2, result.ProcessedCount);
        Assert.Equal([oldest.Id, middle.Id], _sender.Requests.Select(r => r.NotificationId));
        var untouched = await LoadAsync(newest);
        Assert.Equal(NotificationStatus.Pending, untouched.Status);
        Assert.Equal(0, untouched.AttemptCount);
        Assert.Null(untouched.Sender);
    }

    [Fact]
    public async Task ProcessPendingAsync_SavesEachStepBeforeGoingOn()
    {
        var first = NewNotification(createdAt: Now.AddMinutes(-2));
        var second = NewNotification(createdAt: Now.AddMinutes(-1));
        await SaveAsync(first, second);

        var calls = 0;
        _sender.Behavior = async (request, _) =>
        {
            var saved = await LoadAsync(request.NotificationId == first.Id ? first : second);
            Assert.Equal(NotificationStatus.Processing, saved.Status);
            Assert.Equal(1, saved.AttemptCount);
            Assert.Equal(Now, saved.LastAttemptAt);
            Assert.Equal(ConfiguredSender, saved.Sender);
            Assert.Equal(ConfiguredSender, request.Sender);

            if (request.NotificationId == second.Id)
                Assert.Equal(NotificationStatus.Sent, (await LoadAsync(first)).Status);

            calls++;
            return EmailSendResult.Success("id");
        };

        await ProcessAsync();

        Assert.Equal(2, calls);
        // Un Assert fallido dentro del proveedor acabaría como error inesperado.
        Assert.DoesNotContain(_logger.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithoutNotifications_ReturnsNoWork()
    {
        var result = await ProcessAsync();

        Assert.Equal(new ProcessingResult(0, 0, 0, 0, ProcessingStatus.NoWork), result);
        Assert.DoesNotContain(_logger.Entries, e => e.Level > LogLevel.Debug);
    }

    [Theory]
    [InlineData("future-retry")]
    [InlineData("no-attempts-left")]
    [InlineData("processing")]
    [InlineData("sent")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    public async Task ProcessPendingAsync_WithoutProcessableNotification_DoesNotSend(string scenario)
    {
        var notification = NewNotification();
        notification.AssignSender(ConfiguredSender, Now);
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

        var result = await ProcessAsync();

        Assert.Equal(ProcessingStatus.NoWork, result.Status);
        Assert.Empty(_sender.Requests);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithMixedResults_CountsAndLogsTheBatch()
    {
        await SaveAsync(
            NewNotification(),
            NewNotification(FakeEmailSender.TemporaryErrorRecipient),
            NewNotification(FakeEmailSender.InvalidRecipientRecipient));

        var result = await ProcessAsync();

        Assert.Equal(new ProcessingResult(3, 1, 1, 1, ProcessingStatus.Completed), result);
        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Information);
        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.DoesNotContain(_logger.Entries, e =>
            e.Message.Contains("@") || e.Message.Contains("Secret"));
    }

    [Fact]
    public async Task ProcessPendingAsync_WithSuccess_MarksAsSent()
    {
        var notification = NewNotification();
        notification.AssignSender(ConfiguredSender, Now);
        notification.StartProcessing(Now.AddMinutes(-10), MaxAttempts);
        notification.ScheduleRetry("previous error", Now, Now.AddMinutes(-10), MaxAttempts);
        await SaveAsync(notification);

        await ProcessAsync();

        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Sent, saved.Status);
        Assert.Equal(Now, saved.SentAt);
        Assert.Null(saved.LastError);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithTemporaryErrors_RetriesOnceAndThenFails()
    {
        var notification = NewNotification(FakeEmailSender.TemporaryErrorRecipient);
        await SaveAsync(notification);

        await ProcessAsync();

        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Pending, saved.Status);
        Assert.Equal("The email provider is temporarily unavailable.", saved.LastError);
        Assert.Equal(Now.AddMinutes(5), saved.NextAttemptAt);

        _time.Advance(TimeSpan.FromMinutes(5));
        var result = await ProcessAsync();

        Assert.Equal(1, result.FailedCount);
        saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Failed, saved.Status);
        Assert.Equal(2, saved.AttemptCount);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithInvalidRecipient_FailsAtTheFirstAttempt()
    {
        var notification = NewNotification(FakeEmailSender.InvalidRecipientRecipient);
        await SaveAsync(notification);

        await ProcessAsync();

        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Failed, saved.Status);
        Assert.Equal(1, saved.AttemptCount);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithFailThenSucceed_SendsOnTheRetry()
    {
        var notification = NewNotification(FakeEmailSender.FailThenSucceedRecipient);
        await SaveAsync(notification);

        await ProcessAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        await ProcessAsync();

        Assert.Equal(NotificationStatus.Sent, (await LoadAsync(notification)).Status);
    }

    [Fact]
    public async Task ProcessPendingAsync_WhenTheProviderHangs_CutsTheSendAndContinues()
    {
        var hanging = NewNotification(FakeEmailSender.TimeoutRecipient, Now.AddMinutes(-2));
        var next = NewNotification(createdAt: Now.AddMinutes(-1));
        await SaveAsync(hanging, next);

        var processing = ProcessAsync();
        await _sender.WaitForCallAsync();

        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(processing.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));
        var result = await processing.WaitAsync(SafetyTimeout);

        Assert.Equal(new ProcessingResult(2, 1, 0, 1, ProcessingStatus.Completed), result);
        var saved = await LoadAsync(hanging);
        Assert.Equal(NotificationStatus.Pending, saved.Status);
        Assert.Equal("The email provider did not respond in time.", saved.LastError);
        Assert.Equal(Now.AddSeconds(30).AddMinutes(5), saved.NextAttemptAt);
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    // Una cancelación que no viene del límite de tiempo es un error inesperado más.
    [InlineData(typeof(OperationCanceledException))]
    public async Task ProcessPendingAsync_WhenTheProviderThrows_LogsItAndSchedulesARetry(Type exceptionType)
    {
        var failure = (Exception)Activator.CreateInstance(exceptionType)!;
        _sender.Behavior = (_, _) => throw failure;
        var notification = NewNotification();
        await SaveAsync(notification);

        await ProcessAsync();

        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Pending, saved.Status);
        Assert.Equal("Unexpected email provider error.", saved.LastError);
        Assert.Same(failure, Assert.Single(_logger.Entries, e => e.Level == LogLevel.Error).Exception);
    }

    [Theory]
    [InlineData(3000, 2000)]
    [InlineData(2000, 2000)]
    public async Task ProcessPendingAsync_TrimsALongProviderMessage(int length, int expected)
    {
        _sender.Behavior = (_, _) => Task.FromResult(
            EmailSendResult.Failure(EmailErrorType.TemporaryFailure, new string('x', length)));
        var notification = NewNotification();
        await SaveAsync(notification);

        await ProcessAsync();

        Assert.Equal(expected, (await LoadAsync(notification)).LastError!.Length);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithAnEmptyProviderMessage_UsesAGenericOne()
    {
        _sender.Behavior = (_, _) => Task.FromResult(
            EmailSendResult.Failure(EmailErrorType.InvalidRecipient, " "));
        var notification = NewNotification();
        await SaveAsync(notification);

        await ProcessAsync();

        Assert.Equal("Unexpected email provider error.", (await LoadAsync(notification)).LastError);
    }

    // Anota cada petición y responde como el simulador, salvo que el test indique otra cosa.
    private sealed class RecordingSender : IEmailSender
    {
        private readonly FakeEmailSender _fake = new();
        private readonly SemaphoreSlim _calls = new(0);

        public List<EmailSendRequest> Requests { get; } = [];

        public Func<EmailSendRequest, CancellationToken, Task<EmailSendResult>>? Behavior { get; set; }

        public Task<EmailSendResult> SendAsync(EmailSendRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var response = Behavior?.Invoke(request, cancellationToken)
                ?? _fake.SendAsync(request, cancellationToken);
            _calls.Release();
            return response;
        }

        public async Task WaitForCallAsync() =>
            Assert.True(await _calls.WaitAsync(SafetyTimeout), "The provider was not called.");
    }
}

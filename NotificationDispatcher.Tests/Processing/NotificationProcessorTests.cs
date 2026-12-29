using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
    private readonly SignalingTimeProvider _time = new();
    private readonly FailingSaves _saves = new();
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

    // Solo los guardados del processor pasan por el interceptor que provoca fallos.
    private AppDbContext NewProcessorContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(_saves).Options);

    private async Task<ProcessingResult> ProcessAsync(
        int batchSize = 50, CancellationToken cancellationToken = default)
    {
        await using var context = NewProcessorContext();
        return await CreateProcessor(context, batchSize).ProcessPendingAsync(cancellationToken);
    }

    private NotificationProcessor CreateProcessor(AppDbContext context, int batchSize = 50) =>
        new(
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

    [Fact]
    public async Task ProcessPendingAsync_WhenTheBatchCannotBeRead_ReportsAnInfrastructureFailure()
    {
        var context = NewContext();
        var processor = CreateProcessor(context);
        await context.DisposeAsync();

        var result = await processor.ProcessPendingAsync(CancellationToken.None);

        Assert.Equal(new ProcessingResult(0, 0, 0, 0, ProcessingStatus.InfrastructureFailure), result);
        Assert.Empty(_sender.Requests);
        Assert.IsType<ObjectDisposedException>(Assert.Single(_logger.Entries).Exception);
    }

    [Fact]
    public async Task ProcessPendingAsync_WhenTheAttemptCannotBeSaved_DoesNotSend()
    {
        var first = NewNotification(createdAt: Now.AddMinutes(-2));
        var second = NewNotification(createdAt: Now.AddMinutes(-1));
        await SaveAsync(first, second);
        _saves.Failure = n => n.Id == second.Id ? new InvalidOperationException("db down") : null;

        var result = await ProcessAsync();

        Assert.Equal(new ProcessingResult(1, 1, 0, 0, ProcessingStatus.InfrastructureFailure), result);
        Assert.Equal(first.Id, Assert.Single(_sender.Requests).NotificationId);
        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Equal(NotificationStatus.Pending, (await LoadAsync(second)).Status);
    }

    [Fact]
    public async Task ProcessPendingAsync_WhenSavingTheResultRecovers_SendsOnce()
    {
        var notification = NewNotification();
        await SaveAsync(notification);
        var failures = 0;
        _saves.Failure = n => n.Status == NotificationStatus.Sent && failures++ < 3
            ? new InvalidOperationException("db down")
            : null;

        var processing = ProcessAsync();
        for (var retry = 1; retry <= 3; retry++)
        {
            await _time.WaitForRetryDelayAsync();
            _time.Advance(TimeSpan.FromSeconds(4));
            Assert.Equal(retry, failures);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        var result = await processing.WaitAsync(SafetyTimeout);

        Assert.Equal(new ProcessingResult(1, 1, 0, 0, ProcessingStatus.Completed), result);
        Assert.Single(_sender.Requests);
        Assert.Equal(3, _logger.Entries.Count(e => e.Level == LogLevel.Error));
        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Sent, saved.Status);
        Assert.Equal(1, saved.AttemptCount);
    }

    [Fact]
    public async Task ProcessPendingAsync_WhenTheResultCannotBeSaved_SuspendsTheBatch()
    {
        var first = NewNotification(createdAt: Now.AddMinutes(-2));
        var second = NewNotification(createdAt: Now.AddMinutes(-1));
        await SaveAsync(first, second);
        _saves.Failure = n => n.Status == NotificationStatus.Sent
            ? new InvalidOperationException("db down")
            : null;

        var processing = ProcessAsync();
        for (var retry = 1; retry <= 3; retry++)
        {
            await _time.WaitForRetryDelayAsync();
            _time.Advance(TimeSpan.FromSeconds(5));
        }
        var result = await processing.WaitAsync(SafetyTimeout);

        Assert.Equal(new ProcessingResult(0, 0, 0, 0, ProcessingStatus.InfrastructureFailure), result);
        Assert.Single(_sender.Requests);
        Assert.Equal(4, _logger.Entries.Count(e => e.Level == LogLevel.Error));
        Assert.Equal(NotificationStatus.Processing, (await LoadAsync(first)).Status);
        Assert.Equal(NotificationStatus.Pending, (await LoadAsync(second)).Status);
    }

    [Theory]
    // Conflicto al guardar el inicio: no se envía. Al guardar el resultado: ya se había enviado.
    [InlineData(NotificationStatus.Processing, 1)]
    [InlineData(NotificationStatus.Sent, 2)]
    public async Task ProcessPendingAsync_WithAConcurrencyConflict_ContinuesWithTheNext(
        NotificationStatus conflictingSave, int expectedSends)
    {
        var first = NewNotification(createdAt: Now.AddMinutes(-2));
        var second = NewNotification(createdAt: Now.AddMinutes(-1));
        await SaveAsync(first, second);
        var conflicts = 0;
        _saves.Failure = n =>
        {
            if (n.Id != first.Id || n.Status != conflictingSave)
                return null;
            conflicts++;
            return new DbUpdateConcurrencyException("The row was modified.");
        };

        var result = await ProcessAsync();

        Assert.Equal(new ProcessingResult(1, 1, 0, 0, ProcessingStatus.Completed), result);
        Assert.Equal(1, conflicts);
        Assert.Equal(expectedSends, _sender.Requests.Count);
        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.DoesNotContain(_logger.Entries, e => e.Level >= LogLevel.Error);
        Assert.Equal(NotificationStatus.Sent, (await LoadAsync(second)).Status);
    }

    // Recuperación de las atascadas en Processing

    // Una notificación cuyo último intento empezó hace `elapsed` y nunca guardó su resultado.
    private static Notification NewStuckNotification(
        TimeSpan elapsed, int attempts = 1, string recipient = "to@example.com")
    {
        var startedAt = Now - elapsed;
        var notification = NewNotification(recipient, startedAt.AddHours(-1));
        notification.AssignSender(ConfiguredSender, startedAt);
        for (var attempt = 1; attempt < attempts; attempt++)
        {
            notification.StartProcessing(startedAt, MaxAttempts);
            notification.ScheduleRetry("previous error", startedAt, startedAt, MaxAttempts);
        }
        notification.StartProcessing(startedAt, MaxAttempts);
        return notification;
    }

    [Fact]
    public async Task ProcessPendingAsync_BeforeTheProcessingTimeout_LeavesTheNotificationUntouched()
    {
        var notification = NewStuckNotification(new TimeSpan(0, 9, 59));
        await SaveAsync(notification);

        var result = await ProcessAsync();

        Assert.Equal(ProcessingStatus.NoWork, result.Status);
        Assert.Empty(_sender.Requests);
        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Processing, saved.Status);
        Assert.Null(saved.LastError);
        Assert.Equal(notification.UpdatedAt, saved.UpdatedAt);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithAnExpiredNotificationWithAttemptsLeft_SendsItInTheSameCycle()
    {
        var notification = NewStuckNotification(TimeSpan.FromMinutes(10));
        await SaveAsync(notification);

        var result = await ProcessAsync();

        Assert.Equal(new ProcessingResult(1, 1, 0, 0, ProcessingStatus.Completed), result);
        Assert.Single(_sender.Requests);
        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Sent, saved.Status);
        Assert.Equal(2, saved.AttemptCount);
        var warning = Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(notification.Id.ToString(), warning.Message);
        Assert.Contains(nameof(NotificationStatus.Pending), warning.Message);
    }

    [Fact]
    public async Task ProcessPendingAsync_WhenTheRetryAfterARecoveryFails_KeepsTheProviderMessage()
    {
        var notification = NewStuckNotification(
            TimeSpan.FromMinutes(10), recipient: FakeEmailSender.TemporaryErrorRecipient);
        await SaveAsync(notification);

        await ProcessAsync();

        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Failed, saved.Status);
        Assert.Equal("The email provider is temporarily unavailable.", saved.LastError);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithAnExpiredNotificationWithoutAttempts_FailsItWithoutSending()
    {
        var notification = NewStuckNotification(TimeSpan.FromMinutes(10), attempts: MaxAttempts);
        await SaveAsync(notification);

        var result = await ProcessAsync();

        Assert.Equal(new ProcessingResult(0, 0, 0, 0, ProcessingStatus.NoWork), result);
        Assert.Empty(_sender.Requests);
        var saved = await LoadAsync(notification);
        Assert.Equal(NotificationStatus.Failed, saved.Status);
        Assert.Equal(MaxAttempts, saved.AttemptCount);
        Assert.Equal("Processing timeout: the result of the previous send is unknown.", saved.LastError);
        var warning = Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(notification.Id.ToString(), warning.Message);
        Assert.Contains(nameof(NotificationStatus.Failed), warning.Message);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithMoreExpiredThanTheBatchSize_RecoversTheOldestOnes()
    {
        var newest = NewStuckNotification(TimeSpan.FromMinutes(11), attempts: MaxAttempts);
        var oldest = NewStuckNotification(TimeSpan.FromMinutes(13), attempts: MaxAttempts);
        var middle = NewStuckNotification(TimeSpan.FromMinutes(12), attempts: MaxAttempts);
        await SaveAsync(newest, oldest, middle);

        await ProcessAsync(batchSize: 2);

        Assert.Equal(NotificationStatus.Failed, (await LoadAsync(oldest)).Status);
        Assert.Equal(NotificationStatus.Failed, (await LoadAsync(middle)).Status);
        Assert.Equal(NotificationStatus.Processing, (await LoadAsync(newest)).Status);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithAConflictWhileRecovering_RecoversTheNextOne()
    {
        var first = NewStuckNotification(TimeSpan.FromMinutes(12), attempts: MaxAttempts);
        var second = NewStuckNotification(TimeSpan.FromMinutes(11), attempts: MaxAttempts);
        await SaveAsync(first, second);
        _saves.Failure = n => n.Id == first.Id
            ? new DbUpdateConcurrencyException("The row was modified.")
            : null;

        var result = await ProcessAsync();

        Assert.Equal(ProcessingStatus.NoWork, result.Status);
        Assert.Equal(NotificationStatus.Processing, (await LoadAsync(first)).Status);
        Assert.Equal(NotificationStatus.Failed, (await LoadAsync(second)).Status);
        // Uno por el conflicto y otro por la recuperada.
        Assert.Equal(2, _logger.Entries.Count(e => e.Level == LogLevel.Warning));
        Assert.DoesNotContain(_logger.Entries, e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task ProcessPendingAsync_WhenARecoveryCannotBeSaved_ReportsAnInfrastructureFailure()
    {
        var stuck = NewStuckNotification(TimeSpan.FromMinutes(10));
        var pending = NewNotification();
        await SaveAsync(stuck, pending);
        var saves = 0;
        _saves.Failure = _ =>
        {
            saves++;
            return new InvalidOperationException("db down");
        };

        var result = await ProcessAsync();

        Assert.Equal(new ProcessingResult(0, 0, 0, 0, ProcessingStatus.InfrastructureFailure), result);
        Assert.Equal(1, saves);
        Assert.Empty(_sender.Requests);
        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Error);
        Assert.DoesNotContain(_logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(NotificationStatus.Processing, (await LoadAsync(stuck)).Status);
        Assert.Equal(NotificationStatus.Pending, (await LoadAsync(pending)).Status);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithShutdownWhileRecovering_LeavesTheRestUntouched()
    {
        var first = NewStuckNotification(TimeSpan.FromMinutes(12));
        var second = NewStuckNotification(TimeSpan.FromMinutes(11));
        await SaveAsync(first, second);
        using var shutdown = new CancellationTokenSource();
        _saves.Failure = _ =>
        {
            shutdown.Cancel();
            return null;
        };

        // El worker trata esta cancelación como una salida normal por apagado.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ProcessAsync(cancellationToken: shutdown.Token));

        Assert.Empty(_sender.Requests);
        Assert.Equal(NotificationStatus.Pending, (await LoadAsync(first)).Status);
        var untouched = await LoadAsync(second);
        Assert.Equal(NotificationStatus.Processing, untouched.Status);
        Assert.Null(untouched.LastError);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithShutdownDuringASend_SavesItAndStartsNoMore()
    {
        var first = NewNotification(createdAt: Now.AddMinutes(-2));
        var second = NewNotification(createdAt: Now.AddMinutes(-1));
        await SaveAsync(first, second);
        using var shutdown = new CancellationTokenSource();
        _sender.Behavior = async (_, sendToken) =>
        {
            await shutdown.CancelAsync();
            // El apagado no cancela el envío en curso.
            Assert.False(sendToken.IsCancellationRequested);
            return EmailSendResult.Success("id");
        };

        var result = await ProcessAsync(cancellationToken: shutdown.Token);

        Assert.Equal(new ProcessingResult(1, 1, 0, 0, ProcessingStatus.Completed), result);
        Assert.Single(_sender.Requests);
        Assert.Equal(NotificationStatus.Sent, (await LoadAsync(first)).Status);
        var notStarted = await LoadAsync(second);
        Assert.Equal(NotificationStatus.Pending, notStarted.Status);
        Assert.Equal(0, notStarted.AttemptCount);
        Assert.Null(notStarted.Sender);
    }

    [Fact]
    public async Task ProcessPendingAsync_WithShutdownWhileRetryingASave_KeepsRetrying()
    {
        var notification = NewNotification();
        await SaveAsync(notification);
        var failures = 0;
        _saves.Failure = n => n.Status == NotificationStatus.Sent && failures++ < 1
            ? new InvalidOperationException("db down")
            : null;
        using var shutdown = new CancellationTokenSource();

        var processing = ProcessAsync(cancellationToken: shutdown.Token);
        await _time.WaitForRetryDelayAsync();
        await shutdown.CancelAsync();
        Assert.False(processing.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(5));
        await processing.WaitAsync(SafetyTimeout);

        Assert.Equal(NotificationStatus.Sent, (await LoadAsync(notification)).Status);
    }

    // Lanza la excepción que indique el test al guardar una notificación.
    private sealed class FailingSaves : SaveChangesInterceptor
    {
        public Func<Notification, Exception?>? Failure { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var notification = eventData.Context!.ChangeTracker.Entries<Notification>()
                .Single(e => e.State == EntityState.Modified)
                .Entity;

            return Failure?.Invoke(notification) is { } exception
                ? throw exception
                : ValueTask.FromResult(result);
        }
    }

    // Avisa cuando empieza la espera entre guardados: avanzar el reloj antes haría fallar el test.
    private sealed class SignalingTimeProvider() : FakeTimeProvider(new DateTimeOffset(Now))
    {
        private readonly SemaphoreSlim _retryDelays = new(0);

        public override ITimer CreateTimer(
            TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            // El límite de tiempo del envío también crea temporizadores, pero de 30 s.
            if (dueTime == TimeSpan.FromSeconds(5))
                _retryDelays.Release();
            return timer;
        }

        public async Task WaitForRetryDelayAsync() =>
            Assert.True(await _retryDelays.WaitAsync(SafetyTimeout), "The processor did not wait.");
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

using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NotificationDispatcher.Options;
using NotificationDispatcher.Processing;

namespace NotificationDispatcher.Tests.Processing;

public sealed class NotificationWorkerTests : IAsyncDisposable
{
    // Límite de seguridad para que un fallo no deje el test colgado.
    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(5);

    private readonly SignalingTimeProvider _time = new();
    private readonly ProcessorScript _script = new();
    private readonly CapturingLogger<NotificationWorker> _logger = new();

    private ServiceProvider? _services;
    private NotificationWorker? _worker;

    private async Task<NotificationWorker> StartWorkerAsync(int pollingIntervalSeconds = 30)
    {
        _services = new ServiceCollection()
            .AddSingleton(_script)
            .AddScoped<INotificationProcessor, StubProcessor>()
            .BuildServiceProvider();

        _worker = new NotificationWorker(
            _services.GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Options.Options.Create(
                new NotificationProcessingOptions { PollingIntervalSeconds = pollingIntervalSeconds }),
            _time,
            _logger);

        await _worker.StartAsync(CancellationToken.None);
        return _worker;
    }

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
        {
            await _worker.StopAsync(CancellationToken.None);
            _worker.Dispose();
        }

        if (_services is not null)
            await _services.DisposeAsync();
    }

    [Fact]
    public async Task Worker_CallsProcessorOnStart()
    {
        await StartWorkerAsync();

        await _script.WaitForCallAsync();
    }

    [Theory]
    [InlineData(30)]
    [InlineData(5)]
    public async Task Worker_WithoutWork_WaitsThePollingInterval(int seconds)
    {
        await StartWorkerAsync(seconds);
        await _script.WaitForCallAsync();
        await _time.WaitForTimerAsync();

        _time.Advance(TimeSpan.FromSeconds(seconds - 1));
        Assert.Single(_script.Processors);

        _time.Advance(TimeSpan.FromSeconds(1));
        await _script.WaitForCallAsync();
        Assert.Equal(2, _script.Processors.Count);
    }

    [Fact]
    public async Task Worker_WithCompletedBatch_RepeatsImmediately()
    {
        _script.Enqueue(_ => Task.FromResult(Result(ProcessingStatus.Completed)));

        await StartWorkerAsync();

        await _script.WaitForCallAsync();
        await _script.WaitForCallAsync();
    }

    [Theory]
    [InlineData(ProcessingStatus.NoWork)]
    [InlineData(ProcessingStatus.InfrastructureFailure)]
    public async Task Worker_WithoutACompletedBatch_WaitsWithoutLogging(ProcessingStatus status)
    {
        _script.Enqueue(_ => Task.FromResult(Result(status)));

        await StartWorkerAsync();
        await _script.WaitForCallAsync();
        await _time.WaitForTimerAsync();

        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.Single(_script.Processors);
        _time.Advance(TimeSpan.FromSeconds(1));
        await _script.WaitForCallAsync();

        Assert.Empty(_logger.Entries);
    }

    private static ProcessingResult Result(ProcessingStatus status) => new(0, 0, 0, 0, status);

    [Fact]
    public async Task Worker_UsesANewScopePerCycle_AndDisposesItBeforeWaiting()
    {
        await StartWorkerAsync();
        await _script.WaitForCallAsync();
        await _time.WaitForTimerAsync();
        Assert.True(Assert.Single(_script.Processors).IsDisposed);

        _time.Advance(TimeSpan.FromSeconds(30));
        await _script.WaitForCallAsync();

        Assert.Equal(2, _script.Processors.Distinct().Count());
    }

    [Fact]
    public async Task StopAsync_WhileWaiting_EndsWithoutErrors()
    {
        var worker = await StartWorkerAsync();
        await _time.WaitForTimerAsync();

        await worker.StopAsync(CancellationToken.None).WaitAsync(SafetyTimeout);

        Assert.True(worker.ExecuteTask!.IsCompleted);
        Assert.DoesNotContain(_logger.Entries, e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task StopAsync_DuringACycle_CancelsItWithoutErrors()
    {
        _script.Enqueue(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Result(ProcessingStatus.NoWork);
        });
        var worker = await StartWorkerAsync();
        await _script.WaitForCallAsync();

        await worker.StopAsync(CancellationToken.None).WaitAsync(SafetyTimeout);

        Assert.True(worker.ExecuteTask!.IsCompleted);
        Assert.DoesNotContain(_logger.Entries, e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task Worker_WhenProcessorThrows_LogsOneErrorAndRetriesAfterTheInterval()
    {
        var failure = new InvalidOperationException("boom");
        _script.Enqueue(_ => throw failure);

        await StartWorkerAsync();
        await _script.WaitForCallAsync();
        await _time.WaitForTimerAsync();

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(failure, entry.Exception);

        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.Single(_script.Processors);
        _time.Advance(TimeSpan.FromSeconds(1));
        await _script.WaitForCallAsync();
    }

    [Fact]
    public async Task Worker_AfterTwoFailures_RunsTheNextCycleNormally()
    {
        _script.Enqueue(_ => throw new InvalidOperationException("first"));
        _script.Enqueue(_ => Task.FromException<ProcessingResult>(new InvalidOperationException("second")));

        await StartWorkerAsync();
        for (var cycle = 0; cycle < 2; cycle++)
        {
            await _script.WaitForCallAsync();
            await _time.WaitForTimerAsync();
            _time.Advance(TimeSpan.FromSeconds(30));
        }

        await _script.WaitForCallAsync();
        await _time.WaitForTimerAsync();
        Assert.Equal(2, _logger.Entries.Count);
    }

    [Fact]
    public async Task Worker_WithCancellationNotCausedByShutdown_LogsItAndRetries()
    {
        _script.Enqueue(_ => throw new OperationCanceledException());

        await StartWorkerAsync();
        await _script.WaitForCallAsync();
        await _time.WaitForTimerAsync();

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<OperationCanceledException>(entry.Exception);

        _time.Advance(TimeSpan.FromSeconds(30));
        await _script.WaitForCallAsync();
    }

    // Avisa cuando el worker empieza a esperar: avanzar el reloj antes haría fallar el test.
    private sealed class SignalingTimeProvider : FakeTimeProvider
    {
        private readonly SemaphoreSlim _timers = new(0);

        public override ITimer CreateTimer(
            TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _timers.Release();
            return timer;
        }

        public async Task WaitForTimerAsync() =>
            Assert.True(await _timers.WaitAsync(SafetyTimeout), "The worker did not start waiting.");
    }

    // Comportamiento de cada llamada; sin nada en cola responde que no hay trabajo.
    private sealed class ProcessorScript
    {
        private readonly ConcurrentQueue<Func<CancellationToken, Task<ProcessingResult>>> _behaviors = new();
        private readonly SemaphoreSlim _calls = new(0);

        public ConcurrentQueue<StubProcessor> Processors { get; } = new();

        public void Enqueue(Func<CancellationToken, Task<ProcessingResult>> behavior) => _behaviors.Enqueue(behavior);

        public Task<ProcessingResult> RunAsync(StubProcessor processor, CancellationToken cancellationToken)
        {
            Processors.Enqueue(processor);
            _calls.Release();

            return _behaviors.TryDequeue(out var behavior)
                ? behavior(cancellationToken)
                : Task.FromResult(Result(ProcessingStatus.NoWork));
        }

        public async Task WaitForCallAsync() =>
            Assert.True(await _calls.WaitAsync(SafetyTimeout), "The processor was not called.");
    }

    private sealed class StubProcessor(ProcessorScript script) : INotificationProcessor, IDisposable
    {
        public bool IsDisposed { get; private set; }

        public Task<ProcessingResult> ProcessPendingAsync(CancellationToken cancellationToken) =>
            script.RunAsync(this, cancellationToken);

        public void Dispose() => IsDisposed = true;
    }
}

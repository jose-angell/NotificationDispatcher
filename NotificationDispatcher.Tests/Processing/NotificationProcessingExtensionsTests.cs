using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NotificationDispatcher.Email;
using NotificationDispatcher.Persistence;
using NotificationDispatcher.Processing;

namespace NotificationDispatcher.Tests.Processing;

public class NotificationProcessingExtensionsTests
{
    // Parte de una configuración válida: el resto de opciones toma su valor por defecto.
    private static IHost BuildHost(params (string Key, string? Value)[] settings)
    {
        var values = new Dictionary<string, string?>
        {
            ["NotificationProcessing:Sender"] = "from@example.com"
        };
        foreach (var (key, value) in settings)
            values[$"NotificationProcessing:{key}"] = value;

        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddLogging();
        var databaseName = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.AddSingleton<IEmailSender, FakeEmailSender>();
        builder.Services.AddNotificationProcessing(builder.Configuration);

        return builder.Build();
    }

    private static async Task AssertStartsAsync(IHost host)
    {
        await host.StartAsync();

        Assert.Contains(host.Services.GetServices<IHostedService>(), s => s is NotificationWorker);
        await host.StopAsync();
    }

    private static async Task<OptionsValidationException> AssertStartFailsAsync(IHost host) =>
        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

    [Theory]
    [InlineData("BatchSize", 0, 1, 500)]
    [InlineData("BatchSize", 501, 1, 500)]
    [InlineData("MaxAttempts", 0, 1, 10)]
    [InlineData("MaxAttempts", 11, 1, 10)]
    [InlineData("RetryDelayMinutes", 0, 1, 1440)]
    [InlineData("RetryDelayMinutes", 1441, 1, 1440)]
    [InlineData("ProcessingTimeoutMinutes", 0, 1, 1440)]
    [InlineData("ProcessingTimeoutMinutes", 1441, 1, 1440)]
    [InlineData("SendTimeoutSeconds", 0, 1, 300)]
    [InlineData("SendTimeoutSeconds", 301, 1, 300)]
    [InlineData("PersistenceMaxRetries", -1, 0, 10)]
    [InlineData("PersistenceMaxRetries", 11, 0, 10)]
    [InlineData("PersistenceRetryDelaySeconds", 0, 1, 60)]
    [InlineData("PersistenceRetryDelaySeconds", 61, 1, 60)]
    [InlineData("ShutdownTimeoutSeconds", 0, 1, 600)]
    [InlineData("ShutdownTimeoutSeconds", 601, 1, 600)]
    [InlineData("PollingIntervalSeconds", 0, 1, 3600)]
    [InlineData("PollingIntervalSeconds", -1, 1, 3600)]
    [InlineData("PollingIntervalSeconds", 3601, 1, 3600)]
    public async Task StartAsync_WithOptionOutOfRange_Fails(string key, int value, int min, int max)
    {
        using var host = BuildHost((key, value.ToString()));

        var exception = await AssertStartFailsAsync(host);

        Assert.Contains($"NotificationProcessing:{key} must be between {min} and {max}.", exception.Failures);
    }

    [Theory]
    [InlineData("PollingIntervalSeconds", "1")]
    [InlineData("PollingIntervalSeconds", "3600")]
    [InlineData("BatchSize", "1")]
    [InlineData("BatchSize", "500")]
    [InlineData("PersistenceMaxRetries", "0")]
    public async Task StartAsync_WithOptionAtTheLimit_Starts(string key, string value)
    {
        using var host = BuildHost((key, value));

        await AssertStartsAsync(host);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-email")]
    public async Task StartAsync_WithInvalidSender_Fails(string? sender)
    {
        using var host = BuildHost(("Sender", sender));

        await AssertStartFailsAsync(host);
    }

    [Fact]
    public async Task StartAsync_WithTooLongSender_Fails()
    {
        using var host = BuildHost(("Sender", $"a@{new string('b', 320)}.com"));

        await AssertStartFailsAsync(host);
    }

    // Con los valores por defecto un envío puede durar 30 + 3 * 5 = 45 s.
    [Fact]
    public async Task StartAsync_WithShutdownTimeoutEqualToTheSendBudget_Fails()
    {
        using var host = BuildHost(("ShutdownTimeoutSeconds", "45"));

        await AssertStartFailsAsync(host);
    }

    [Fact]
    public async Task StartAsync_WithShutdownTimeoutAboveTheSendBudget_Starts()
    {
        using var host = BuildHost(("ShutdownTimeoutSeconds", "46"));

        await AssertStartsAsync(host);
    }

    [Fact]
    public async Task StartAsync_WithProcessingTimeoutEqualToTheSendBudget_Fails()
    {
        // Presupuesto de 60 s, igual que el timeout de Processing.
        using var host = BuildHost(
            ("ProcessingTimeoutMinutes", "1"), ("SendTimeoutSeconds", "45"), ("ShutdownTimeoutSeconds", "100"));

        await AssertStartFailsAsync(host);
    }

    [Fact]
    public async Task StartAsync_WithProcessingTimeoutAboveTheSendBudget_Starts()
    {
        using var host = BuildHost(
            ("ProcessingTimeoutMinutes", "1"), ("SendTimeoutSeconds", "44"), ("ShutdownTimeoutSeconds", "100"));

        await AssertStartsAsync(host);
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData("90", 90)]
    public void Build_SetsTheHostShutdownTimeout(string? configured, int expectedSeconds)
    {
        using var host = configured is null
            ? BuildHost()
            : BuildHost(("ShutdownTimeoutSeconds", configured));

        var hostOptions = host.Services.GetRequiredService<IOptions<HostOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), hostOptions.ShutdownTimeout);
    }
}

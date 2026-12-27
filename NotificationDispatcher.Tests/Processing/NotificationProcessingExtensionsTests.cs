using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NotificationDispatcher.Persistence;
using NotificationDispatcher.Processing;

namespace NotificationDispatcher.Tests.Processing;

public class NotificationProcessingExtensionsTests
{
    private static IHost BuildHost(int pollingIntervalSeconds)
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["NotificationProcessing:PollingIntervalSeconds"] = pollingIntervalSeconds.ToString()
        });
        builder.Services.AddLogging();
        var databaseName = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.AddNotificationProcessing(builder.Configuration);

        return builder.Build();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3601)]
    public async Task StartAsync_WithInvalidPollingInterval_Fails(int seconds)
    {
        using var host = BuildHost(seconds);

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3600)]
    public async Task StartAsync_WithValidPollingInterval_Starts(int seconds)
    {
        using var host = BuildHost(seconds);

        await host.StartAsync();

        Assert.Contains(host.Services.GetServices<IHostedService>(), s => s is NotificationWorker);
        await host.StopAsync();
    }
}

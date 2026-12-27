using Microsoft.Extensions.DependencyInjection.Extensions;
using NotificationDispatcher.Options;

namespace NotificationDispatcher.Processing;

public static class NotificationProcessingExtensions
{
    public static IServiceCollection AddNotificationProcessing(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Un intervalo de 0 dejaría al worker en un bucle sin pausa.
        services.AddOptions<NotificationProcessingOptions>()
            .Bind(configuration.GetSection(NotificationProcessingOptions.SectionName))
            .Validate(
                options => options.PollingIntervalSeconds is >= 1 and <= 3600,
                "NotificationProcessing:PollingIntervalSeconds must be between 1 and 3600.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<INotificationProcessor, NotificationProcessor>();
        services.AddHostedService<NotificationWorker>();

        return services;
    }
}

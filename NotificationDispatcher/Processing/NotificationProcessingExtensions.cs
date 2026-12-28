using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NotificationDispatcher.Domain;
using NotificationDispatcher.Options;

namespace NotificationDispatcher.Processing;

public static class NotificationProcessingExtensions
{
    public static IServiceCollection AddNotificationProcessing(
        this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(NotificationProcessingOptions.SectionName);
        var options = services.AddOptions<NotificationProcessingOptions>().Bind(section);

        ValidateRange(options, nameof(NotificationProcessingOptions.BatchSize), o => o.BatchSize, 1, 500);
        ValidateRange(options, nameof(NotificationProcessingOptions.MaxAttempts), o => o.MaxAttempts, 1, 10);
        ValidateRange(options, nameof(NotificationProcessingOptions.RetryDelayMinutes), o => o.RetryDelayMinutes, 1, 1440);
        ValidateRange(options, nameof(NotificationProcessingOptions.ProcessingTimeoutMinutes), o => o.ProcessingTimeoutMinutes, 1, 1440);
        ValidateRange(options, nameof(NotificationProcessingOptions.SendTimeoutSeconds), o => o.SendTimeoutSeconds, 1, 300);
        ValidateRange(options, nameof(NotificationProcessingOptions.PersistenceMaxRetries), o => o.PersistenceMaxRetries, 0, 10);
        ValidateRange(options, nameof(NotificationProcessingOptions.PersistenceRetryDelaySeconds), o => o.PersistenceRetryDelaySeconds, 1, 60);
        ValidateRange(options, nameof(NotificationProcessingOptions.ShutdownTimeoutSeconds), o => o.ShutdownTimeoutSeconds, 1, 600);
        // Un intervalo de 0 dejaría al worker en un bucle sin pausa.
        ValidateRange(options, nameof(NotificationProcessingOptions.PollingIntervalSeconds), o => o.PollingIntervalSeconds, 1, 3600);

        options
            .Validate(
                o => o.Sender is not null
                    && o.Sender.Length <= Notification.SenderMaxLength
                    && Notification.IsValidEmail(o.Sender),
                $"NotificationProcessing:Sender must be a valid email address of at most {Notification.SenderMaxLength} characters.")
            // Si el apagado fuera más corto que un envío, se cortaría antes de guardar su resultado.
            .Validate(
                o => o.ShutdownTimeoutSeconds > SendBudgetSeconds(o),
                "NotificationProcessing:ShutdownTimeoutSeconds must be greater than SendTimeoutSeconds + PersistenceMaxRetries * PersistenceRetryDelaySeconds.")
            // Si no, un envío todavía en curso podría darse por atascado.
            .Validate(
                o => o.ProcessingTimeout.TotalSeconds > SendBudgetSeconds(o),
                "NotificationProcessing:ProcessingTimeoutMinutes must be greater than SendTimeoutSeconds + PersistenceMaxRetries * PersistenceRetryDelaySeconds.")
            .ValidateOnStart();

        // Se lee de IConfiguration: usar las opciones aquí las validaría antes de StartAsync.
        services.Configure<HostOptions>(host => host.ShutdownTimeout =
            (section.Get<NotificationProcessingOptions>() ?? new NotificationProcessingOptions()).ShutdownTimeout);

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<INotificationProcessor, NotificationProcessor>();
        services.AddHostedService<NotificationWorker>();

        return services;
    }

    private static void ValidateRange(
        OptionsBuilder<NotificationProcessingOptions> builder,
        string name,
        Func<NotificationProcessingOptions, int> value,
        int min,
        int max) =>
        builder.Validate(
            options => value(options) >= min && value(options) <= max,
            $"{NotificationProcessingOptions.SectionName}:{name} must be between {min} and {max}.");

    // Lo que puede tardar un envío: la llamada al proveedor más las esperas para guardar su resultado.
    private static int SendBudgetSeconds(NotificationProcessingOptions options) =>
        options.SendTimeoutSeconds + options.PersistenceMaxRetries * options.PersistenceRetryDelaySeconds;
}

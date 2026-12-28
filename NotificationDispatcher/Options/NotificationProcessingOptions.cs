namespace NotificationDispatcher.Options;

public class NotificationProcessingOptions
{
    public const string SectionName = "NotificationProcessing";

    public int BatchSize { get; set; } = 50;
    public int MaxAttempts { get; set; } = 2;
    public int RetryDelayMinutes { get; set; } = 5;
    public int ProcessingTimeoutMinutes { get; set; } = 10;
    public int SendTimeoutSeconds { get; set; } = 30;
    public int PersistenceMaxRetries { get; set; } = 3;
    public int PersistenceRetryDelaySeconds { get; set; } = 5;
    public int ShutdownTimeoutSeconds { get; set; } = 60;
    public string? Sender { get; set; }
    public int PollingIntervalSeconds { get; set; } = 30;

    public TimeSpan RetryDelay => TimeSpan.FromMinutes(RetryDelayMinutes);
    public TimeSpan ProcessingTimeout => TimeSpan.FromMinutes(ProcessingTimeoutMinutes);
    public TimeSpan SendTimeout => TimeSpan.FromSeconds(SendTimeoutSeconds);
    public TimeSpan PersistenceRetryDelay => TimeSpan.FromSeconds(PersistenceRetryDelaySeconds);
    public TimeSpan ShutdownTimeout => TimeSpan.FromSeconds(ShutdownTimeoutSeconds);
    public TimeSpan PollingInterval => TimeSpan.FromSeconds(PollingIntervalSeconds);
}

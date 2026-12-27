namespace NotificationDispatcher.Options;

public class NotificationProcessingOptions
{
    public const string SectionName = "NotificationProcessing";

    public int ProcessingTimeoutMinutes { get; set; } = 10;
    public int MaxAttempts { get; set; } = 2;
    public string? Sender { get; set; }
    public int PollingIntervalSeconds { get; set; } = 30;

    public TimeSpan ProcessingTimeout => TimeSpan.FromMinutes(ProcessingTimeoutMinutes);
    public TimeSpan PollingInterval => TimeSpan.FromSeconds(PollingIntervalSeconds);
}

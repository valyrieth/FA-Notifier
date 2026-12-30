namespace FaNotify.Configuration;

internal sealed record AppSettings(
    string? DiscordWebhookUrl,
    int PollIntervalMinutes = 30,
    int FailureAlertThreshold = 3,
    string[]? NotifyOn = null,
    string? NotificationPrefix = null,
    string? UserAgent = null,
    bool? UseFlareSolverr = null,
    string? FlareSolverrUrl = null,
    string? LogLevel = "Information",
    int MaxLogFileSizeMiB = AppSettings.DefaultMaxLogFileSizeMiB,
    bool TelemetryEnabled = true)
{
    public const int DefaultMaxLogFileSizeMiB = 20;
    public const long BytesPerMiB = 1024L * 1024;
}

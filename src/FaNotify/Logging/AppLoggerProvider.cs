using FaNotify.Configuration;
using Microsoft.Extensions.Logging;

namespace FaNotify.Logging;

internal sealed class AppLoggerProvider : ILoggerProvider
{
    private readonly Lock gate = new();
    private readonly RollingLogFile file;

    public AppLoggerProvider(string path)
    {
        file = new RollingLogFile(path);
    }

    public long MaxFileSizeBytes { private get; set; } = AppSettings.DefaultMaxLogFileSizeMiB * AppSettings.BytesPerMiB;

    public ILogger CreateLogger(string categoryName) => new AppLogger(this);

    public void Dispose()
    {
        lock (gate)
        {
            file.Dispose();
        }
    }

    private void Write(LogLevel level, string message)
    {
        var entry = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} [{level}] {message}";
        var console = level >= LogLevel.Warning ? Console.Error : Console.Out;
        lock (gate)
        {
            console.WriteLine(entry);
            file.Write(entry, MaxFileSizeBytes);
        }
    }

    private sealed class AppLogger(AppLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            if (exception is not null)
            {
                message = $"{message}{Environment.NewLine}{exception}";
            }

            provider.Write(logLevel, message);
        }
    }
}

using System.Text;
using FaNotify.Configuration;
using Microsoft.Extensions.Logging;

namespace FaNotify.Logging;

internal sealed class AppLoggerProvider : ILoggerProvider
{
    private readonly Lock gate = new();
    private static readonly byte[] NewLine = Encoding.UTF8.GetBytes(Environment.NewLine);
    private readonly string path;
    private FileStream file;
    private int part = 1;
    private string nextPath;
    private byte[] continuation;

    public AppLoggerProvider(string path)
    {
        this.path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
        file = OpenFile(this.path);
        (nextPath, continuation) = NextPart();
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

    private static FileStream OpenFile(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);

    private (string Path, byte[] Notice) NextPart()
    {
        var extension = Path.GetExtension(path);
        var next = $"{path[..^extension.Length]}.part-{part + 1:D4}{extension}";
        return (next, Encoding.UTF8.GetBytes($"Log continues in {Path.GetFileName(next)}.{Environment.NewLine}"));
    }

    private long AvailableBytes => MaxFileSizeBytes - file.Position - continuation.Length - NewLine.Length;

    private void Rotate()
    {
        var nextFile = OpenFile(nextPath);
        try
        {
            file.Write(continuation);
            file.Dispose();
        }
        catch
        {
            nextFile.Dispose();
            throw;
        }

        file = nextFile;
        part++;
        (nextPath, continuation) = NextPart();
    }

    private void WriteToFile(ReadOnlySpan<byte> entry)
    {
        if (entry.Length > AvailableBytes && file.Position > 0)
        {
            Rotate();
        }

        while (entry.Length > AvailableBytes)
        {
            var split = (int)AvailableBytes;
            // Back up to a UTF-8 character boundary before splitting an oversized entry.
            while ((entry[split] & 0xC0) == 0x80)
            {
                split--;
            }

            file.Write(entry[..split]);
            file.Write(NewLine);
            entry = entry[split..];
            Rotate();
        }

        file.Write(entry);
        file.Write(NewLine);
        file.Flush();
    }

    private void Write(LogLevel level, string message)
    {
        var entry = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} [{level}] {message}";
        var console = level >= LogLevel.Warning ? Console.Error : Console.Out;
        lock (gate)
        {
            console.WriteLine(entry);
            WriteToFile(Encoding.UTF8.GetBytes(entry));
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

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FaNotify.Http;
using FaNotify.Logging;
using FaNotify.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FaNotify.Telemetry;

internal sealed record Heartbeat(Guid InstallationId, string Version);
internal sealed record CrashReport(Guid InstallationId, string Version, DateTimeOffset OccurredAtUtc, string[] StackTrace);

internal sealed class TelemetryWorker(
    string dataDirectory,
    IHttpClientFactory clients,
    ILogger<TelemetryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);
    private static readonly Assembly Assembly = typeof(TelemetryWorker).Assembly;
    private static readonly string Version = Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+', 2)[0] ?? "unknown";

    private readonly string idFile = Path.Combine(dataDirectory, "telemetry-id");
    private readonly string crashFile = Path.Combine(dataDirectory, "telemetry-crash.json");
    private readonly object fileLock = new();
    private Guid? installationId;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var client = clients.CreateClient(HttpClientNames.Telemetry);
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                await SendReportsAsync(client, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    internal async Task SendReportsAsync(HttpClient client, CancellationToken cancellationToken)
    {
        try
        {
            var heartbeat = new Heartbeat(GetInstallationId(), Version);
            if (!await PostAsync(client, "heartbeat", heartbeat, AppJsonContext.Default.Heartbeat, cancellationToken))
            {
                return;
            }

            var pending = ReadCrash();
            if (pending is null)
            {
                return;
            }

            var crash = JsonSerializer.Deserialize(pending, AppJsonContext.Default.CrashReport)
                ?? throw new InvalidDataException("A crash report is missing.");
            if (await PostAsync(client, "crash", crash, AppJsonContext.Default.CrashReport, cancellationToken))
            {
                lock (fileLock)
                {
                    if (ReadCrash() == pending)
                    {
                        File.Delete(crashFile);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            logger.TelemetryStorageFailed("read or clear", exception.GetType().Name);
        }
    }

    public void RecordCrash(Exception exception)
    {
        try
        {
            var frames = new StackTrace(exception, fNeedFileInfo: false).GetFrames()
                .Select(frame => frame.GetMethod())
                .Where(method => method?.DeclaringType is { Assembly: var assembly, Namespace: { } ns }
                    && assembly == Assembly && ns.StartsWith("FaNotify.", StringComparison.Ordinal))
                .Select(method => $"{method!.DeclaringType!.FullName}.{method.Name}")
                .Where(frame => frame.Length <= 160)
                .Take(8)
                .ToArray();
            var crash = new CrashReport(GetInstallationId(), Version, DateTimeOffset.UtcNow, frames);
            lock (fileLock)
            {
                WriteAtomically(crashFile, JsonSerializer.Serialize(crash, AppJsonContext.Default.CrashReport));
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logger.TelemetryStorageFailed("save crash", failure.GetType().Name);
        }
    }

    private async Task<bool> PostAsync<T>(
        HttpClient client, string path, T report, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), report, typeInfo, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            logger.TelemetryRequestFailed($"HTTP {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}");
        }
        catch (HttpRequestException exception)
        {
            logger.TelemetryRequestFailed(exception.HttpRequestError.ToString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.TelemetryRequestFailed("request timed out");
        }

        return false;
    }

    private Guid GetInstallationId()
    {
        lock (fileLock)
        {
            if (installationId is { } cached)
            {
                return cached;
            }

            Guid id;
            try
            {
                if (!Guid.TryParseExact(File.ReadAllText(idFile), "D", out id))
                {
                    throw new InvalidDataException("The telemetry installation ID is invalid.");
                }
            }
            catch (FileNotFoundException)
            {
                id = Guid.NewGuid();
                WriteAtomically(idFile, id.ToString("D"));
            }

            installationId = id;
            return id;
        }
    }

    private string? ReadCrash()
    {
        try
        {
            return File.ReadAllText(crashFile);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static void WriteAtomically(string path, string data)
    {
        var temporaryPath = $"{path}.tmp";
        File.WriteAllText(temporaryPath, data);
        File.Move(temporaryPath, path, overwrite: true);
    }
}

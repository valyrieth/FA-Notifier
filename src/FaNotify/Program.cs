using System.Net;
using FaNotify.Configuration;
using FaNotify.FurAffinity;
using FaNotify.Hosting;
using FaNotify.Http;
using FaNotify.Logging;
using FaNotify.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var logPath = Path.Combine("/logs", $"fa-notify-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
using var loggerProvider = new AppLoggerProvider(logPath);
var startupLogger = loggerProvider.CreateLogger("Startup");
startupLogger.WritingLogFile(logPath);

AppConfig config;
CookieSession cookies;
try
{
    config = AppConfig.Load();
    loggerProvider.MaxFileSizeBytes = config.MaxLogFileSizeBytes;
    cookies = CookieFile.Load(config.CookieFile, config.RefreshedCookieFile);
}
catch (Exception exception)
{
    startupLogger.StartupFailed(exception.Message);
    return 1;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddProvider(loggerProvider);
builder.Logging.SetMinimumLevel(config.LogLevel);
builder.Services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);
builder.Services.AddSingleton(config);
builder.Services.AddSingleton(cookies);

// The default HTTP logging handlers would log full request URLs, including the Discord webhook token.
builder.Services.AddHttpClient(HttpClientNames.Fa, client =>
    {
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        CookieContainer = cookies.Container,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
    .RemoveAllLoggers();

builder.Services.AddHttpClient(HttpClientNames.Discord, client =>
    {
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
    .RemoveAllLoggers();

builder.Services.AddHttpClient(HttpClientNames.Solver, client =>
    {
        client.BaseAddress = config.FlareSolverrUrl;
        client.Timeout = TimeSpan.FromSeconds(90);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
    .RemoveAllLoggers();

if (config.TelemetryEnabled)
{
    builder.Services.AddHttpClient(HttpClientNames.Telemetry, client =>
        {
            client.BaseAddress = new Uri("https://fa-notify-telemetry.valyrieth.workers.dev/");
            client.Timeout = TimeSpan.FromSeconds(5);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
        .RemoveAllLoggers();
    builder.Services.AddSingleton(services => new TelemetryWorker(
        Path.GetDirectoryName(config.StateFile) ?? throw new InvalidOperationException("The state directory is required."),
        services.GetRequiredService<IHttpClientFactory>(),
        services.GetRequiredService<ILogger<TelemetryWorker>>()));
    builder.Services.AddHostedService(services => services.GetRequiredService<TelemetryWorker>());
}

builder.Services.AddHostedService<NotifierWorker>();

var host = builder.Build();
if (host.Services.GetService<TelemetryWorker>() is { } telemetry)
{
    AppDomain.CurrentDomain.UnhandledException += (_, args) =>
    {
        if (args.IsTerminating && args.ExceptionObject is Exception exception)
        {
            telemetry.RecordCrash(exception);
        }
    };
}

await host.RunAsync();
return 0;

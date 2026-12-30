using System.Net;
using System.Text;
using System.Text.Json;
using FaNotify.Configuration;
using FaNotify.Discord;
using FaNotify.FurAffinity;
using FaNotify.Logging;
using FaNotify.Notifications;
using FaNotify.Serialization;
using FaNotify.State;
using FaNotify.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FaNotify.Tests;

[TestClass]
public sealed class NotifierRegressionTests(TestContext context)
{
    private const string Dashboard = """
        <p>17,500 registered</p>
        <a class="notification-container inline" href="/msg/submissions/">1</a>
        """;
    private const string Submissions = """
        <section id="messagecenter-submissions">
          <figure id="sid-42"><a href="/view/42/">Test submission</a></figure>
        </section>
        """;

    [TestMethod]
    public async Task FetchAsync_RecognizedDashboard_ParsesCountAndStableId()
    {
        var snapshot = await FetchAsync(Dashboard);

        Assert.AreEqual(17500, snapshot.RegisteredUsers);
        Assert.AreEqual("submissions:42", Assert.ContainsSingle(snapshot.Items).Id);
        Assert.IsEmpty(snapshot.CountFallbacks);
    }

    [TestMethod]
    public async Task FetchAsync_LoginPage_ReportsExpiredSession()
    {
        await Assert.ThrowsExactlyAsync<SessionExpiredException>(() => FetchAsync("<form><input type='password'></form>"));
    }

    [TestMethod]
    public async Task FetchAsync_MissingUserCount_StillParsesRecognizedNotifications()
    {
        var snapshot = await FetchAsync("""<a class="notification-container inline" href="/msg/submissions/">1</a>""");

        Assert.IsNull(snapshot.RegisteredUsers);
        Assert.AreEqual("submissions:42", Assert.ContainsSingle(snapshot.Items).Id);
    }

    [TestMethod]
    public async Task FetchAsync_UnrecognizedPage_DoesNotReportAnEmptyDashboard()
    {
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => FetchAsync("<p>Temporarily unavailable</p>"));
    }

    [TestMethod]
    public void CollectNewItems_FiltersDeliveredAndDisabledItems_AndKeepsNewCountFallback()
    {
        var fallbackUrl = new Uri("https://www.furaffinity.net/msg/others/");
        var snapshot = new NotificationSnapshot(20000, new() { ["comments"] = 2, ["watches"] = 1 },
            new() { ["comments"] = fallbackUrl },
            [new("submissions:42", "submissions", "Seen", "", "https://example.invalid", null, null, null),
             new("notes:1", "notes", "Disabled", "", "https://example.invalid", null, null, null)],
            ["comments", "watches"]);
        var enabled = new HashSet<string> { "submissions", "comments" };
        var seen = new Dictionary<string, DateTimeOffset> { ["submissions:42"] = DateTimeOffset.UnixEpoch };

        var result = NotificationSelection.CollectNewItems(snapshot, enabled, seen, NullLogger.Instance);

        var fallback = Assert.ContainsSingle(result);
        Assert.AreEqual("count:comments:2", fallback.Id);
        Assert.AreEqual(fallbackUrl.ToString(), fallback.Url);
    }

    [TestMethod]
    public async Task SendAsync_LaterBatchRejected_ReportsOnlyAcceptedBatch()
    {
        var requests = 0;
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(
            ++requests == 1 ? HttpStatusCode.NoContent : HttpStatusCode.BadRequest)));
        var items = Enumerable.Range(1, 11)
            .Select(i => new NotificationItem($"submission:{i}", "submissions", "Title", "Description",
                "https://example.invalid", null, null, null))
            .ToArray();
        var accepted = new List<NotificationItem>();

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => DiscordWebhook.SendAsync(
            client, NullLogger.Instance, "https://example.invalid", "", items, accepted.AddRange, context.CancellationToken));

        CollectionAssert.AreEqual(items[..10], accepted);
    }

    [TestMethod]
    public void Save_ReplacesPreviousStateAndReloadsDeliveryIds()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "state.json");
        var state = new NotificationState();
        StateFile.Save(path, state);
        var timestamp = DateTimeOffset.UnixEpoch;
        state.SeenItems.Add("submissions:42", timestamp);
        StateFile.Save(path, state);

        Assert.AreEqual(timestamp, StateFile.Load(path).SeenItems["submissions:42"]);
        Assert.IsFalse(File.Exists(path + ".tmp"));
    }

    [TestMethod]
    public async Task SendAsync_SaveFails_RetriesPersistenceWithoutResendingAcceptedItems()
    {
        using var temp = new TemporaryDirectory();
        var parent = Path.Combine(temp.Path, "data");
        File.WriteAllText(parent, "blocks directory creation");
        var path = Path.Combine(parent, "state.json");
        var requests = 0;
        using var client = new HttpClient(new StubHandler(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }));
        var state = new NotificationState();
        var delivery = new NotificationDelivery(path, state, NullLogger.Instance);
        var item = new NotificationItem("submissions:42", "submissions", "Title", "Description",
            "https://example.invalid", null, null, null);

        var failure = await Assert.ThrowsExactlyAsync<NotificationDeliveryException>(() =>
            delivery.SendAsync(client, "https://example.invalid", "", [item], context.CancellationToken));
        Assert.Contains("saving delivery history failed", failure.Message);
        Assert.IsTrue(state.SeenItems.ContainsKey(item.Id));

        File.Delete(parent);
        await delivery.SendAsync(client, "https://example.invalid", "", [], context.CancellationToken);

        Assert.AreEqual(1, requests);
        Assert.IsTrue(StateFile.Load(path).SeenItems.ContainsKey(item.Id));
    }

    [TestMethod]
    public void Logging_OversizedUtf8Entry_RotatesAndNamesTheNextFile()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "test.log");
        const int limit = 1024;
        const string message = "\u00e9";
        using (var provider = new AppLoggerProvider(path) { MaxFileSizeBytes = limit })
        {
            var logger = provider.CreateLogger(nameof(NotifierRegressionTests));
            var text = string.Concat(Enumerable.Repeat(message, 600));
            logger.Log(LogLevel.Information, 0, text, null, (value, _) => value);
        }

        var next = Path.Combine(temp.Path, "test.part-0002.log");
        var utf8 = new UTF8Encoding(false, true);
        var firstPart = File.ReadAllText(path, utf8);
        var lastPart = File.ReadAllText(next, utf8);
        Assert.IsLessThanOrEqualTo(limit, new FileInfo(path).Length);
        Assert.IsLessThanOrEqualTo(limit, new FileInfo(next).Length);
        Assert.EndsWith($"Log continues in test.part-0002.log.{Environment.NewLine}", firstPart);
        Assert.AreEqual(600, (firstPart + lastPart).Count(c => c == message[0]));
    }

    [TestMethod]
    [DoNotParallelize]
    public void Logging_DefaultLimit_RotatesWithoutExceedingTwentyMiB()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "test.log");
        const int halfLimit = 10 * 1024 * 1024;
        var entry = new string('x', 11 * 1024 * 1024);
        var originalOutput = Console.Out;
        try
        {
            Console.SetOut(TextWriter.Null);
            using var provider = new AppLoggerProvider(path);
            var logger = provider.CreateLogger(nameof(NotifierRegressionTests));
            logger.Log(LogLevel.Information, 0, entry, null, (value, _) => value);
            logger.Log(LogLevel.Information, 0, entry, null, (value, _) => value);
        }
        finally
        {
            Console.SetOut(originalOutput);
        }

        var logs = Directory.GetFiles(temp.Path, "*.log");
        Assert.HasCount(2, logs);
        foreach (var log in logs)
        {
            Assert.IsGreaterThan(halfLimit, new FileInfo(log).Length);
            Assert.IsLessThanOrEqualTo(2 * halfLimit, new FileInfo(log).Length);
        }

        Assert.AreEqual("Log continues in test.part-0002.log.", File.ReadLines(path).Last());
    }

    [TestMethod]
    public void Logging_NextFileAlreadyExists_LeavesBothFilesUnchanged()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "test.log");
        var next = Path.Combine(temp.Path, "test.part-0002.log");
        using var provider = new AppLoggerProvider(path) { MaxFileSizeBytes = 256 };
        var logger = provider.CreateLogger(nameof(NotifierRegressionTests));
        logger.LogInformation("First entry");
        var initial = File.ReadAllText(path);
        File.WriteAllText(next, "Existing log");

        var oversized = new string('x', 256);
        Assert.ThrowsExactly<IOException>(() => logger.Log(LogLevel.Information, 0, oversized, null, (value, _) => value));

        Assert.AreEqual(initial, File.ReadAllText(path));
        Assert.AreEqual("Existing log", File.ReadAllText(next));
    }

    [TestMethod]
    [DataRow("{}", true)]
    [DataRow("""{"telemetryEnabled":false}""", false)]
    public void TelemetrySettings_WhenOmittedOrDisabled_UsesExpectedSetting(string json, bool enabled)
    {
        var settings = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);

        Assert.IsNotNull(settings);
        Assert.AreEqual(enabled, settings.TelemetryEnabled);
    }

    [TestMethod]
    public async Task TelemetryHeartbeat_AfterRestart_SendsOnlyStableIdAndVersion()
    {
        using var temp = new TemporaryDirectory();
        using var handler = new TelemetryHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") };
        using var firstRun = new TelemetryWorker(temp.Path, new SingleClientFactory(client), NullLogger<TelemetryWorker>.Instance);
        await firstRun.SendReportsAsync(client, context.CancellationToken);
        using var secondRun = new TelemetryWorker(temp.Path, new SingleClientFactory(client), NullLogger<TelemetryWorker>.Instance);
        await secondRun.SendReportsAsync(client, context.CancellationToken);

        CollectionAssert.AreEqual(new[] { "/heartbeat", "/heartbeat" }, handler.Requests.Select(request => request.Path).ToArray());
        using var first = JsonDocument.Parse(handler.Requests[0].Body);
        using var second = JsonDocument.Parse(handler.Requests[1].Body);
        var heartbeat = first.RootElement;
        CollectionAssert.AreEquivalent(new[] { "installationId", "version" }, heartbeat.EnumerateObject().Select(property => property.Name).ToArray());
        var id = heartbeat.GetProperty("installationId").GetGuid();
        Assert.AreNotEqual(Guid.Empty, id);
        Assert.AreEqual(id, second.RootElement.GetProperty("installationId").GetGuid());
        Assert.IsFalse(string.IsNullOrWhiteSpace(heartbeat.GetProperty("version").GetString()));
    }

    [TestMethod]
    public async Task TelemetryCrash_WhenRejected_RetriesAfterRestartWithoutSendingExceptionDetails()
    {
        using var temp = new TemporaryDirectory();
        using var handler = new TelemetryHandler { CrashStatus = HttpStatusCode.ServiceUnavailable };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") };
        using var firstRun = new TelemetryWorker(temp.Path, new SingleClientFactory(client), NullLogger<TelemetryWorker>.Instance);
        var brokenState = Path.Combine(temp.Path, "private-source-path.json");
        File.WriteAllText(brokenState, "null");
        var error = Assert.ThrowsExactly<InvalidDataException>(() => StateFile.Load(brokenState));
        firstRun.RecordCrash(error);
        Assert.IsEmpty(handler.Requests);
        await firstRun.SendReportsAsync(client, context.CancellationToken);

        handler.CrashStatus = HttpStatusCode.NoContent;
        using var secondRun = new TelemetryWorker(temp.Path, new SingleClientFactory(client), NullLogger<TelemetryWorker>.Instance);
        await secondRun.SendReportsAsync(client, context.CancellationToken);
        await secondRun.SendReportsAsync(client, context.CancellationToken);

        var reports = handler.Requests.Where(request => request.Path == "/crash").ToArray();
        Assert.HasCount(2, reports);
        Assert.AreEqual(reports[0].Body, reports[1].Body);
        using var envelope = JsonDocument.Parse(reports[1].Body);
        var crash = envelope.RootElement;
        CollectionAssert.AreEquivalent(new[] { "installationId", "version", "occurredAtUtc", "stackTrace" },
            crash.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.AreEqual(TimeSpan.Zero, crash.GetProperty("occurredAtUtc").GetDateTimeOffset().Offset);
        CollectionAssert.AreEqual(new[] { "FaNotify.State.StateFile.Load" },
            crash.GetProperty("stackTrace").EnumerateArray().Select(frame => frame.GetString()).ToArray());
    }

    private async Task<NotificationSnapshot> FetchAsync(string homepage)
    {
        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath == "/" ? homepage : Submissions)
        }));
        return await FaNotifications.FetchAsync(client, client, new CookieSession(new CookieContainer(), "", ""),
            false, NullLogger.Instance, context.CancellationToken);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private sealed class TelemetryHandler : HttpMessageHandler
    {
        public readonly List<(string Path, string Body)> Requests = [];
        public HttpStatusCode CrashStatus { get; set; } = HttpStatusCode.NoContent;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add((path, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(path == "/crash" ? CrashStatus : HttpStatusCode.NoContent);
        }
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("fa-notify-test-");

        public string Path => directory.FullName;

        public void Dispose() => directory.Delete(recursive: true);
    }
}

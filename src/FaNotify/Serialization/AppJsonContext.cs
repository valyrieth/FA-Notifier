using System.Text.Json;
using System.Text.Json.Serialization;
using FaNotify.Configuration;
using FaNotify.Discord;
using FaNotify.Solver;
using FaNotify.State;
using FaNotify.Telemetry;

namespace FaNotify.Serialization;

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(NotificationState))]
[JsonSerializable(typeof(DiscordPayload))]
[JsonSerializable(typeof(SolverRequest))]
[JsonSerializable(typeof(Heartbeat))]
[JsonSerializable(typeof(CrashReport))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}

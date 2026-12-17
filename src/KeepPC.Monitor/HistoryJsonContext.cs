using System.Text.Json.Serialization;

namespace KeepPC.Monitor;

[JsonSerializable(typeof(HistoryReport))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

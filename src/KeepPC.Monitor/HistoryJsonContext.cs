using System.Text.Json.Serialization;

namespace KeepPC.Monitor;

[JsonSerializable(typeof(HistoryReport))]
[JsonSerializable(typeof(ProcessReport))]
[JsonSerializable(typeof(IEnumerable<HistoryReport>), TypeInfoPropertyName = "HistoryBatches")]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

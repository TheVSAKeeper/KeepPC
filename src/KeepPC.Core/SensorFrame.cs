namespace KeepPC.Core;

public sealed record SensorFrame(DateTimeOffset CapturedAtUtc, SensorDevice[] Devices, bool IncludesSlow, bool Partial);

public sealed record SensorDevice(string Id, string Name, bool Slow, SensorValue[] Values);

public readonly record struct SensorValue(string Id, string Name, string Unit, double? Value, double? Limit = null)
{
    public string Format(double? value) => value is double number && double.IsFinite(number)
        ? number.ToString(Unit is "В" ? "0.000" : Unit is "об/мин" or "МГц" ? "0" : "0.#")
        : "–";
}

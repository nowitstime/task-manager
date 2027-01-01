#nullable enable
using System.Text.Json.Serialization;

namespace TaskManager.Core;

/// <summary>What the optional helper sends every two seconds. Amounts only: never what was sent, or which files were opened.</summary>
/// <param name="Measured">False when the drive and network amounts couldn't be read.</param>
public sealed record HelperReading(double? CpuTemperature, bool Measured, List<ProcessActivity> Processes);

/// <summary>Bytes a second over the network, and on each physical disk by number.</summary>
public sealed record ProcessActivity(int Pid, double Down, double Up, Dictionary<int, double>? Disks);

[JsonSerializable(typeof(HelperReading))]
public sealed partial class HelperJson : JsonSerializerContext;

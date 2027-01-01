using System.Text.Json;
using System.Text.Json.Serialization;
using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>What the person has marked as normal, so the list of the last 24 hours leaves it out. Warnings are not affected.</summary>
internal sealed class NormalList
{
    private static readonly string File = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterTaskManager", "normal.json");

    public readonly List<SpikeKey> Keys = [];

    public NormalList()
    {
        // An example reading in a picture has nothing to do with this PC.
        if (Picture.Asked?.Reading != null) return;
        try { Keys = JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), NormalJson.Default.ListSpikeKey) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public void Set(SpikeKey key, bool normal)
    {
        Keys.Remove(key);
        if (normal) Keys.Add(key);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(Keys, NormalJson.Default.ListSpikeKey));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(List<SpikeKey>))]
internal sealed partial class NormalJson : JsonSerializerContext;

using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskManager.Window;

internal enum Shade { SameAsWindows, Light, Dark, Black }
internal enum Style { Calmer, Original }

/// <summary>The theme and style the person picked, remembered between openings.</summary>
internal sealed record LookChoice(Shade Theme, Style Style)
{
    private static readonly string File = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterTaskManager", "look.json");

    /// <summary>For checking looks without changing the saved one: --theme light|dark|black --style calmer|original.</summary>
    public static LookChoice Load(string[] args)
    {
        var saved = new LookChoice(Shade.SameAsWindows, Style.Calmer);
        try { saved = JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), LookJson.Default.LookChoice) ?? saved; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new LookChoice(Argument("--theme", saved.Theme), Argument("--style", saved.Style));

        T Argument<T>(string name, T otherwise) where T : struct, Enum
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length && Enum.TryParse(args[i + 1], true, out T value) ? value : otherwise;
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, LookJson.Default.LookChoice));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(LookChoice))]
internal sealed partial class LookJson : JsonSerializerContext;

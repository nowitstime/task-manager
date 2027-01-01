using System.Text.Json;
using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>
/// For checking how the window looks: "--picture file.png [--size 1180x720] [--reading file.json] [--search text] [--page 2] [--hover "app name"] [--open "app name"] [--expand "app name"]" saves a
/// picture of the window without showing one. With --reading it shows that reading instead of the PC's.
/// With --expand that app's row is open. With --open the picture is of the panel that the app's line in the last 24 hours opens.
/// </summary>
internal sealed record Picture(string File, int Width, int Height, Snapshot? Reading, string Search, int Page, string? Hover, string? Open, string? Expand)
{
    public static readonly Picture? Asked = Parse(Environment.GetCommandLineArgs());

    private static Picture? Parse(string[] args)
    {
        string? Argument(string name) => Array.IndexOf(args, name) is >= 0 and int i && i + 1 < args.Length ? args[i + 1] : null;
        if (Argument("--picture") is not { } file) return null;
        var size = (Argument("--size") ?? "1180x720").Split('x');
        var reading = Argument("--reading") is { } json
            ? JsonSerializer.Deserialize(System.IO.File.ReadAllText(json), SnapshotJson.Default.Snapshot) : null;
        return new Picture(Path.GetFullPath(file), int.Parse(size[0]), int.Parse(size[1]), reading, Argument("--search") ?? "", Argument("--page") == "2" ? 1 : 0, Argument("--hover"), Argument("--open"), Argument("--expand"));
    }
}

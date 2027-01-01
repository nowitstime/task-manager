#nullable enable
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace TaskManager.Core;

/// <summary>Puts into words what a program is, who made it and what started it.</summary>
public static class AboutApp
{
    // Only used when the maker is verified, because any file can be called chrome.exe.
    private static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome.exe"] = "Web browser", ["msedge.exe"] = "Web browser", ["firefox.exe"] = "Web browser", ["brave.exe"] = "Web browser",
        ["discord.exe"] = "Chat and voice app", ["steam.exe"] = "Game store and launcher", ["code.exe"] = "Code editor", ["claude.exe"] = "AI assistant",
        ["spotify.exe"] = "Music player", ["onedrive.exe"] = "File syncing", ["googledrivefs.exe"] = "File syncing"
    };

    private static readonly Regex CompanyEnding = new(@"(,|\s)+(LLC|Inc|Ltd|Corp|Corporation|PBC|GmbH|Limited)\.?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Describe(string app, string? path, string description, string company, string? maker)
    {
        string? windows = app switch
        {
            Grouping.Services => "Parts of Windows that work in the background, such as updates, sound and printing.",
            Grouping.Desktop => "The desktop, taskbar, Start menu and windows.",
            Grouping.Core => "The core of Windows, with its drivers.",
            "Memory compression" => "Windows squeezes memory that apps aren't using right now, to make room.",
            _ => null
        };
        if (windows != null) return windows;
        bool says = description != "" && !description.Equals(app, StringComparison.OrdinalIgnoreCase);
        if (maker != null)
        {
            string from = CompanyEnding.Replace(maker, "");
            return Kinds.TryGetValue(AppParts.FileName(path), out var kind) ? $"{kind} from {from}." : says ? $"{description}, from {from}." : $"Made by {from}.";
        }
        string what = says ? description + ". " : "";
        // Windows checks these as a whole when they are installed, so the files inside often carry no signature.
        if (path?.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) == true)
            return what + (company == "" ? "Installed as an app package." : $"From {CompanyEnding.Replace(company, "")}, installed as an app package.");
        if (description == "" && company == "") return "The program has no description or verified maker.";
        return what + (company == "" ? "It has no verified maker." : $"It says it is from {CompanyEnding.Replace(company, "")}, but that isn't verified.");
    }

    /// <summary>What started an app and when. Empty when it was started in the usual way, from the desktop.</summary>
    /// <param name="by">The app that started it, or null if that has closed since.</param>
    /// <param name="mystery">The program can't say what it is, so even a closed starter is worth a mention.</param>
    public static string Started(string app, string? by, bool mystery, DateTime at, DateTime now)
    {
        if (by == app || by == Grouping.Desktop || by == null && !mystery) return "";
        string when = at.Date == now.Date ? $"at {at:h:mm tt}" : $"on {at:MMM d} at {at:h:mm tt}";
        return by == null ? $"Started {when} by a program that has since closed." : $"Started by {by} {when}.";
    }

    public static (string Description, string Company) Read(string path)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            return ((v.FileDescription ?? "").Trim(), (v.CompanyName ?? "").Trim());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ("", ""); }
    }

    /// <summary>A web search for the file name and its verified maker. Never the folder, which can hold a person's name.</summary>
    public static string SearchAddress(string path, string? maker) =>
        "https://www.google.com/search?q=" + Uri.EscapeDataString((AppParts.FileName(path) + " " + maker).Trim());
}

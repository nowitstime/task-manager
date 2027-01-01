using System.Diagnostics;
using TaskManager.Core;

namespace TaskManager.Window;

/// <summary>What can be done with a program's file, from the buttons in an opened row and from the right-click menu.</summary>
internal static class AppMenu
{
    /// <summary>Opens the menu on right-click, and with the Menu key or Shift+F10 when the element has the focus.</summary>
    /// <param name="ask">Asked each time, because what is under the pointer can change: the file, and how to end it.</param>
    public static void Attach(Element on, IPageHost host, Func<(string? Path, string? End, Action? EndIt)> ask) => on.ContextRequested += point =>
    {
        var (path, end, endIt) = ask();
        var items = new List<Popup.Item>();
        void Add(string text, Action act) => items.Add(new(text, act));
        if (path != null)
        {
            Add("Open folder", () => OpenFolder(path, host));
            Add("Look it up online", () => LookUp(path, host));
            Add("Copy where it runs from", () => Copy(path, host));
        }
        if (end != null && endIt != null) Add(end, endIt);
        if (items.Count == 0 || on.Host is not { } window) return;
        host.MenuOpen = true;
        var place = point ?? new Point(on.Bounds.X + 24, on.Bounds.Bottom);
        Popup.ShowMenu(window, host.Look, items, place, above: false, keyboard: point == null, () => host.MenuOpen = false);
    };

    public static void OpenFolder(string path, IPageHost host)
    {
        if (File.Exists(path)) Start("explorer.exe", $"/select,\"{path}\"", host);
        else if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder)) Start("explorer.exe", $"\"{folder}\"", host);
        else host.Say("That folder isn't there anymore.");
    }

    public static async void LookUp(string path, IPageHost host)
    {
        string? maker = await Task.Run(() => Signature.Maker(path));
        Start(AboutApp.SearchAddress(path, maker), "", host);
    }

    private static void Copy(string path, IPageHost host)
    {
        try { System.Windows.Forms.Clipboard.SetText(path); host.Say("Copied."); }
        catch (System.Runtime.InteropServices.ExternalException) { host.Say("Another program is using the clipboard. Try again."); }
    }

    private static void Start(string what, string arguments, IPageHost host)
    {
        try { using var p = Process.Start(new ProcessStartInfo(what, arguments) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception e) { host.Say("Windows couldn't open it: " + e.Message); }
    }
}

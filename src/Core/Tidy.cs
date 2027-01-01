#nullable enable
namespace TaskManager.Core;

/// <summary>
/// Clears used-up memory after every few megabytes. Left alone, .NET waits until as much has piled up as the processor's
/// cache holds, which is 32 MB on some, so a program that needs 10 MB looks like it needs 40.
/// </summary>
public static class Tidy
{
    private const long Every = 4 << 20;
    private static long _last;
    private static int _times;

    /// <summary>Called once for each reading, when nothing else is going on.</summary>
    public static void Up()
    {
        long made = GC.GetTotalAllocatedBytes();
        if (made - _last < Every) return;
        _last = made;
        // Mostly just what is new, which takes about a millisecond. Now and then everything.
        GC.Collect(++_times % 30 == 1 ? 2 : 1, GCCollectionMode.Forced, blocking: true);
    }
}

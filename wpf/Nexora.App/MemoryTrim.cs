using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Nexora.App;

/// Returns cached memory to the OS after heavy UI (e.g. the Dashboard with image thumbnails) closes.
/// .NET keeps freed heap committed for reuse; aggressive GC + working-set trim lowers the reported
/// footprint when the app returns to the light pill-only state. No user data is touched.
public static class MemoryTrim
{
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr h, int min, int max);

    /// Cheap: ask the OS to trim the resident working set (no GC). Safe to call often (e.g. on idle).
    public static void TrimWorkingSet()
    {
        try { SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1); } catch { }
    }

    public static void Run()
    {
        try
        {
            ScreenToolsService.ClearThumbCache();
            GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        }
        catch { /* best-effort */ }
    }
}

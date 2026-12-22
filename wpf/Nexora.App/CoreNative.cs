using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Nexora.App;

/// Thin P/Invoke wrapper over the Rust core (nexora_core.dll). All calls are `cdecl` C ABI.
public static class CoreNative
{
    private const string Dll = "nexora_core.dll";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint nexora_abi_version();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr nexora_version();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern ulong nexora_now_unix_ms();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern float nexora_cpu_percent();

    [StructLayout(LayoutKind.Sequential)]
    public struct NexoraMetrics
    {
        public float Cpu;
        public ulong MemTotal;
        public ulong MemUsed;
        public byte HasBattery;
        public byte BatteryPercent;
        public byte Charging;
        public ulong UptimeSecs;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint nexora_get_metrics(out NexoraMetrics outMetrics);

    public static bool TryGetMetrics(out NexoraMetrics m) => nexora_get_metrics(out m) == 1;

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint nexora_init(IntPtr path);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr nexora_call(IntPtr op, IntPtr argJson);

    [DllImport(Dll, EntryPoint = "nexora_free_string", CallingConvention = CallingConvention.Cdecl)]
    private static extern void FreeString(IntPtr ptr);

    private static IntPtr Utf8(string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s + "\0");
        IntPtr p = Marshal.AllocHGlobal(b.Length);
        Marshal.Copy(b, 0, p, b.Length);
        return p;
    }

    /// Open + migrate the SQLite DB. Returns true on success.
    public static bool Init(string dbPath)
    {
        IntPtr p = Utf8(dbPath);
        uint ok = nexora_init(p);
        Marshal.FreeHGlobal(p);
        return ok == 1;
    }

    /// JSON RPC into the Rust core. `argJson` may be null. Returns the raw JSON string.
    public static string Call(string op, string? argJson = null)
    {
        IntPtr o = Utf8(op);
        IntPtr a = argJson is null ? IntPtr.Zero : Utf8(argJson);
        IntPtr r = nexora_call(o, a);
        string s = r == IntPtr.Zero ? "{\"error\":\"null\"}" : (Marshal.PtrToStringUTF8(r) ?? "");
        if (r != IntPtr.Zero) FreeString(r);
        Marshal.FreeHGlobal(o);
        if (a != IntPtr.Zero) Marshal.FreeHGlobal(a);
        return s;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe char* nexora_echo(byte* input);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe void nexora_free_string(char* ptr);

    public static uint AbiVersion() => nexora_abi_version();

    public static string Version()
    {
        IntPtr p = nexora_version();
        return p == IntPtr.Zero ? "?" : Marshal.PtrToStringAnsi(p) ?? "?";
    }

    public static long NowUnixMs() => (long)nexora_now_unix_ms();

    public static float CpuPercent() => nexora_cpu_percent();

    public static unsafe string Echo(string s)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(s + "\0");
        fixed (byte* b = bytes)
        {
            char* outp = nexora_echo((byte*)b);
            if (outp == null) return "";
            string result = Marshal.PtrToStringAnsi((IntPtr)outp) ?? "";
            nexora_free_string(outp);
            return result;
        }
    }
}

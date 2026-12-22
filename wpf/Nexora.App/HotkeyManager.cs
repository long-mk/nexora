using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Nexora.App;

/// Registers system-wide hotkeys on a window's HWND and dispatches WM_HOTKEY to callbacks.
public sealed class HotkeyManager : IDisposable
{
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8;
    private const int WM_HOTKEY = 0x0312;

    private readonly HwndSource _src;
    private readonly Dictionary<int, Action> _actions = new();
    private int _next = 1;

    /// Must be created once the window handle exists (OnSourceInitialized).
    public HotkeyManager(Window w)
    {
        _src = HwndSource.FromHwnd(new WindowInteropHelper(w).Handle);
        _src.AddHook(WndProc);
    }

    public bool Register(uint mods, uint vk, Action action)
    {
        int id = _next++;
        if (RegisterHotKey(_src.Handle, id, mods, vk))
        {
            _actions[id] = action;
            return true;
        }
        return false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var a))
        {
            a();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_src.Handle, id);
        _actions.Clear();
    }

    public void Dispose()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_src.Handle, id);
        _src.RemoveHook(WndProc);
    }
}

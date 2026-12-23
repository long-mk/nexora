using System;
using Windows.Media;

namespace Nexora.App;

/// Publishes NEXORA playback to the Windows System Media Transport Controls (the OS media session),
/// so hardware media keys / lock-screen / volume-flyout transport buttons drive MusicPlayer.
/// Uses SystemMediaTransportControlsInterop for a Win32 window handle (no MediaPlayer needed,
/// which can't open our http stream anyway).
public static class MediaSession
{
    private static SystemMediaTransportControls? _smtc;
    private static bool _ready;

    public static void Init(IntPtr hwnd)
    {
        if (_ready || hwnd == IntPtr.Zero) return;
        try
        {
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.ButtonPressed += OnButton;
            MusicPlayer.Changed += Update;
            _ready = true;
            Update();
        }
        catch { /* older Windows / no SMTC: ignore */ }
    }

    private static void OnButton(object? sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        void Act()
        {
            switch (e.Button)
            {
                case SystemMediaTransportControlsButton.Play: if (!MusicPlayer.IsPlaying) MusicPlayer.Toggle(); break;
                case SystemMediaTransportControlsButton.Pause: if (MusicPlayer.IsPlaying) MusicPlayer.Pause(); break;
                case SystemMediaTransportControlsButton.Next: MusicPlayer.Next(); break;
                case SystemMediaTransportControlsButton.Previous: MusicPlayer.Prev(); break;
            }
        }
        if (d is null || d.CheckAccess()) Act(); else d.Invoke(Act);
    }

    public static void Update()
    {
        if (!_ready || _smtc is null) return;
        try
        {
            bool has = !string.IsNullOrEmpty(MusicPlayer.Title) && MusicPlayer.Title != "Không phát gì";
            if (has)
            {
                var d = _smtc.DisplayUpdater;
                d.Type = MediaPlaybackType.Music;
                d.MusicProperties.Title = MusicPlayer.Title;
                d.MusicProperties.Artist = string.IsNullOrEmpty(MusicPlayer.Artist) ? "NEXORA" : MusicPlayer.Artist;
                if (!string.IsNullOrEmpty(MusicPlayer.Album)) d.MusicProperties.AlbumTitle = MusicPlayer.Album;
                d.Update();
                _smtc.PlaybackStatus = MusicPlayer.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            }
            else
            {
                _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            }
        }
        catch { }
    }
}

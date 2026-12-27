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

    private static string _lastTitle = "", _lastArtist = "", _lastAlbum = "";
    private static bool _lastHas, _lastPlaying;

    public static void Update()
    {
        if (!_ready || _smtc is null) return;
        try
        {
            string title = MusicPlayer.Title ?? "";
            string artist = string.IsNullOrEmpty(MusicPlayer.Artist) ? "NEXORA" : MusicPlayer.Artist;
            string album = MusicPlayer.Album ?? "";
            bool has = !string.IsNullOrEmpty(title) && title != "Không phát gì";
            bool playing = MusicPlayer.IsPlaying;
            if (has == _lastHas && playing == _lastPlaying && title == _lastTitle && artist == _lastArtist && album == _lastAlbum)
                return; // skip redundant WinRT IPC on every 500ms timer tick
            _lastHas = has; _lastPlaying = playing; _lastTitle = title; _lastArtist = artist; _lastAlbum = album;
            if (has)
            {
                var d = _smtc.DisplayUpdater;
                d.Type = MediaPlaybackType.Music;
                d.MusicProperties.Title = title;
                d.MusicProperties.Artist = artist;
                if (!string.IsNullOrEmpty(album)) d.MusicProperties.AlbumTitle = album;
                d.Update();
                _smtc.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            }
            else
            {
                _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            }
        }
        catch { }
    }
}

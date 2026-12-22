using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Control;

namespace Nexora.App;

public sealed record NowPlaying(string Title, string Artist, string Album, string Status, string Source);

/// Polls the Windows System Media Transport Controls (SMTC) for the currently playing media
/// (Spotify, browsers, players, …). Read-only; never sends media keys.
public static class MusicMonitor
{
    public static NowPlaying? Current { get; private set; }
    private static DispatcherTimer? _timer;

    public static void Start()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
    }

    /// Stop SMTC polling and release the timer (music module disabled).
    public static void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer = null;
        Current = null;
    }

    private static async Task PollAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var s = mgr.GetCurrentSession();
            if (s is null)
            {
                Current = null;
                return;
            }
            var props = await s.TryGetMediaPropertiesAsync();
            var status = s.GetPlaybackInfo().PlaybackStatus;
            Current = new NowPlaying(
                props.Title ?? "", props.Artist ?? "", props.AlbumTitle ?? "",
                StatusText(status), s.SourceAppUserModelId ?? "");
        }
        catch
        {
            Current = null;
        }
    }

    private static string StatusText(GlobalSystemMediaTransportControlsSessionPlaybackStatus st) => st switch
    {
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "Đang phát",
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "Tạm dừng",
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => "Đã dừng",
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => "Đang chuyển",
        _ => st.ToString(),
    };
}

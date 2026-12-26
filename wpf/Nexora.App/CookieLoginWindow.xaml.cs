using System;
using System.Windows;

namespace Nexora.App;

// Manual cookie sign-in fallback (matches Aeri's Settings → "Paste cookies"), opened from the Music-tab
// avatar menu. Kept out of the Google login window itself. Uses YtmClient's shared cookie parser.
public partial class CookieLoginWindow : Window
{
    public CookieLoginWindow()
    {
        InitializeComponent();
    }

    private void OpenMusic_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://music.youtube.com/") { UseShellExecute = true }); }
        catch { }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var sess = YtmClient.SessionFromCookieHeader(CookieBox.Text ?? "");
        if (sess is null) { Msg.Text = "Cookie thiếu SAPISID — hãy đăng nhập music.youtube.com trên trình duyệt trước."; return; }
        Msg.Text = "Đang kiểm tra…";
        try { var (nm, av) = await YtmClient.GetAccountAsync(sess); if (!string.IsNullOrEmpty(av)) sess.Avatar = av; if (!string.IsNullOrEmpty(nm)) sess.Name = nm; } catch { }
        YtmClient.Session = sess; // raises SessionChanged → pill + dashboard + home refresh
        sess.Save();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
}

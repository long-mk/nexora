using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Nexora.App;

public partial class ShotViewerWindow : Window
{
    private readonly List<string> _paths;
    private int _index;
    private readonly Action? _onDeleted;
    private double _zoom = 1.0;
    private bool _panning;
    private Point _panStart;
    private double _offX, _offY;

    public ShotViewerWindow(List<string> paths, int index, Action? onDeleted = null)
    {
        InitializeComponent();
        _paths = paths;
        _index = Math.Max(0, Math.Min(index, paths.Count - 1));
        _onDeleted = onDeleted;
        KeyDown += OnKeyDown;
        Loaded += (_, _) => LoadCurrent(fit: true);
    }

    private void LoadCurrent(bool fit)
    {
        if (_paths.Count == 0) { Close(); return; }
        _index = (_index + _paths.Count) % _paths.Count;
        var path = _paths[_index];
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            Img.Source = bi;
            FileName.Text = $"{System.IO.Path.GetFileName(path)}   ({bi.PixelWidth}×{bi.PixelHeight}  ·  {_index + 1}/{_paths.Count})";
            if (fit) Fit(); else ApplyZoom();
        }
        catch
        {
            FileName.Text = "Không mở được ảnh";
        }
    }

    private void Fit()
    {
        if (Img.Source is not BitmapSource bs || bs.PixelWidth == 0) return;
        double vw = Scroller.ViewportWidth, vh = Scroller.ViewportHeight;
        if (vw <= 0 || vh <= 0) { vw = ActualWidth; vh = ActualHeight - 48; }
        _zoom = Math.Min(Math.Min(vw / bs.PixelWidth, vh / bs.PixelHeight), 1.0);
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        _zoom = Math.Max(0.05, Math.Min(_zoom, 12.0));
        ZoomT.ScaleX = ZoomT.ScaleY = _zoom;
        ZoomLabel.Text = $"{_zoom * 100:F0}%";
    }

    private void ZoomIn(object s, RoutedEventArgs e) { _zoom *= 1.25; ApplyZoom(); }
    private void ZoomOut(object s, RoutedEventArgs e) { _zoom /= 1.25; ApplyZoom(); }
    private void Zoom100(object s, RoutedEventArgs e) { _zoom = 1.0; ApplyZoom(); }
    private void ZoomFit(object s, RoutedEventArgs e) => Fit();

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        _zoom *= e.Delta > 0 ? 1.15 : 1 / 1.15;
        ApplyZoom();
        e.Handled = true;
    }

    private void OnPanStart(object sender, MouseButtonEventArgs e)
    {
        _panning = true;
        _panStart = e.GetPosition(Scroller);
        _offX = Scroller.HorizontalOffset;
        _offY = Scroller.VerticalOffset;
        Scroller.CaptureMouse();
    }

    private void OnPanMove(object sender, MouseEventArgs e)
    {
        if (!_panning) return;
        var p = e.GetPosition(Scroller);
        Scroller.ScrollToHorizontalOffset(_offX - (p.X - _panStart.X));
        Scroller.ScrollToVerticalOffset(_offY - (p.Y - _panStart.Y));
    }

    private void OnPanEnd(object sender, MouseButtonEventArgs e) { _panning = false; Scroller.ReleaseMouseCapture(); }

    private void Prev(object s, RoutedEventArgs e) { _index--; LoadCurrent(fit: true); }
    private void Next(object s, RoutedEventArgs e) { _index++; LoadCurrent(fit: true); }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Left: _index--; LoadCurrent(fit: true); break;
            case Key.Right: _index++; LoadCurrent(fit: true); break;
            case Key.OemPlus or Key.Add: _zoom *= 1.25; ApplyZoom(); break;
            case Key.OemMinus or Key.Subtract: _zoom /= 1.25; ApplyZoom(); break;
            case Key.D0: _zoom = 1.0; ApplyZoom(); break;
            case Key.Delete: DoDelete(); break;
        }
    }

    private void DeleteShot(object sender, RoutedEventArgs e) => DoDelete();

    private void DoDelete()
    {
        if (_index >= _paths.Count) return;
        string path = _paths[_index];
        if (!ScreenToolsService.Recycle(path)) return;
        _paths.RemoveAt(_index);
        _onDeleted?.Invoke();
        if (_paths.Count == 0) { Close(); return; }
        if (_index >= _paths.Count) _index = 0;
        LoadCurrent(fit: true);
    }

    private void CloseWin(object sender, RoutedEventArgs e) => Close();
}

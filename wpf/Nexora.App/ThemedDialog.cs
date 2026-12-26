using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Nexora.App;

/// A small theme-aware confirmation dialog that replaces the stock Windows MessageBox
/// (which is a plain light Win32 box and clashes with the app's dark/rounded Fluent look).
/// Brushes are resolved via SetResourceReference so it follows the live light/dark + accent theme.
public static class ThemedDialog
{
    public static bool Confirm(Window owner, string title, string message,
                               string yesText = "Có", string noText = "Không")
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(24),
            MinWidth = 380,
            MaxWidth = 460,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 0, Opacity = 0.45, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var sp = new StackPanel();
        var titleEl = new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        };
        titleEl.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        var msgEl = new TextBlock
        {
            Text = message,
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        };
        msgEl.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 24, 0, 0),
        };

        bool result = false;

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Content = card,
        };

        var noBtn = new Button { Content = noText, MinWidth = 92, Height = 34 };
        noBtn.Style = (Style)Application.Current.Resources["GhostBtn"];
        noBtn.IsCancel = true;
        noBtn.Click += (_, _) => { result = false; win.Close(); };

        var yesBtn = new Button { Content = yesText, MinWidth = 92, Height = 34, Margin = new Thickness(10, 0, 0, 0) };
        yesBtn.Style = (Style)Application.Current.Resources["PrimaryBtn"];
        yesBtn.IsDefault = true;
        yesBtn.Click += (_, _) => { result = true; win.Close(); };

        btns.Children.Add(noBtn);
        btns.Children.Add(yesBtn);

        sp.Children.Add(titleEl);
        sp.Children.Add(msgEl);
        sp.Children.Add(btns);
        card.Child = sp;

        win.ShowDialog();
        return result;
    }

    /// A themed single-line text prompt. Returns the entered text (trimmed) on OK, or null on cancel.
    public static string? Prompt(Window owner, string title, string message, string defaultValue = "",
                                 string okText = "OK", string cancelText = "Huỷ")
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(24),
            MinWidth = 400,
            MaxWidth = 480,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 0, Opacity = 0.45, Color = Colors.Black },
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var sp = new StackPanel();
        var titleEl = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI") };
        titleEl.SetResourceReference(TextBlock.ForegroundProperty, "FgBrush");
        var msgEl = new TextBlock { Text = message, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI") };
        msgEl.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

        var input = new TextBox
        {
            Text = defaultValue,
            FontSize = 14,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 14, 0, 0),
        };
        input.SetResourceReference(TextBox.ForegroundProperty, "FgBrush");
        input.SetResourceReference(TextBox.BackgroundProperty, "FieldBrush");
        input.SetResourceReference(TextBox.BorderBrushProperty, "BorderBrush");
        input.CaretBrush = (Brush)Application.Current.Resources["FgBrush"];

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        string? result = null;

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Content = card,
        };

        var cancelBtn = new Button { Content = cancelText, MinWidth = 92, Height = 34 };
        cancelBtn.Style = (Style)Application.Current.Resources["GhostBtn"];
        cancelBtn.IsCancel = true;
        cancelBtn.Click += (_, _) => { result = null; win.Close(); };

        var okBtn = new Button { Content = okText, MinWidth = 92, Height = 34, Margin = new Thickness(10, 0, 0, 0) };
        okBtn.Style = (Style)Application.Current.Resources["PrimaryBtn"];
        okBtn.IsDefault = true;
        okBtn.Click += (_, _) => { result = input.Text.Trim(); win.Close(); };

        btns.Children.Add(cancelBtn);
        btns.Children.Add(okBtn);

        sp.Children.Add(titleEl);
        sp.Children.Add(msgEl);
        sp.Children.Add(input);
        sp.Children.Add(btns);
        card.Child = sp;

        input.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        win.ShowDialog();
        return result;
    }
}

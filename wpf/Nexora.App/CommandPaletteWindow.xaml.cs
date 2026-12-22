using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Nexora.App;

public sealed record CommandItem(string Name, string Hint, Action Run);

public partial class CommandPaletteWindow : Window
{
    private readonly List<CommandItem> _all;

    public CommandPaletteWindow(IEnumerable<CommandItem> commands)
    {
        InitializeComponent();
        _all = commands.ToList();
        Deactivated += (_, _) => Close();
        Loaded += (_, _) => { Position(); Refresh(""); Input.Focus(); };
    }

    private void Position()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.X + (wa.Width - Width) / 2;
        Top = wa.Y + wa.Height * 0.18;
    }

    private void Input_Changed(object sender, TextChangedEventArgs e) => Refresh(Input.Text);

    private void Refresh(string q)
    {
        q = q.Trim();
        var hits = string.IsNullOrEmpty(q)
            ? _all
            : _all.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.Hint.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        Results.ItemsSource = hits;
        Results.SelectedIndex = hits.Count > 0 ? 0 : -1;
    }

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Enter:
                RunSelected();
                break;
            case Key.Down:
                Results.Focus();
                Move(1);
                break;
            case Key.Up:
                Results.Focus();
                Move(-1);
                break;
        }
    }

    private void Move(int d)
    {
        int n = Results.Items.Count;
        if (n == 0) return;
        Results.SelectedIndex = (Results.SelectedIndex + d + n) % n;
    }

    private void RunSelected(object sender, MouseButtonEventArgs e) => RunSelected();

    private void RunSelected()
    {
        if (Results.SelectedItem is CommandItem c)
        {
            Close();
            c.Run();
        }
    }
}

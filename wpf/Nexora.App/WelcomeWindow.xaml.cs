using System.Windows;

namespace Nexora.App;

public partial class WelcomeWindow : Window
{
    public WelcomeWindow() => InitializeComponent();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

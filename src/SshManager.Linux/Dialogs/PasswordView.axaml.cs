using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SshManager.App.Dialogs;

public partial class PasswordView : UserControl
{
    // Avalonia's runtime XAML loader needs a parameterless constructor.
    public PasswordView()
    {
        InitializeComponent();
        Loaded += (_, _) => Box.Focus();
    }

    public PasswordView(string alias, string? user, string? host, bool replacing) : this()
    {
        var who = string.IsNullOrEmpty(user) ? host ?? alias : $"{user}@{host ?? alias}";
        Intro.Text = (replacing ? "Enter the new password" : "Enter the password") + $" for {who} (host {alias}). " +
                     "SSH Manager will use it for Test, Connect, the checks on every tab, the Dashboard and tunnels.";
    }

    public string Password => Box.Text ?? "";

    private void Show_Changed(object? sender, RoutedEventArgs e) => Box.RevealPassword = Show.IsChecked == true;

    public void Clear()
    {
        Box.Clear();
        Show.IsChecked = false;
        Box.RevealPassword = false;
    }
}

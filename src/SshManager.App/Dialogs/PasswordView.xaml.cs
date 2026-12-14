using System.Windows;
using System.Windows.Controls;

namespace SshManager.App.Dialogs;

/// <summary>Password entry for Save password. The value is read once from the PasswordBox and handed to Credential Manager.</summary>
public partial class PasswordView : UserControl
{
    public PasswordView(string alias, string? user, string? host, bool replacing)
    {
        InitializeComponent();
        var who = string.IsNullOrEmpty(user) ? host ?? alias : $"{user}@{host ?? alias}";
        Intro.Text = (replacing ? "Enter the new password" : "Enter the password") + $" for {who} (host {alias}). " +
                     "SSH Manager will use it for Test, Connect, the checks on every tab, the Dashboard and tunnels.";
        Loaded += (_, _) => Box.Focus();
    }

    public string Password => Box.Password;

    private void Show_Changed(object sender, RoutedEventArgs e)
    {
        // Shown only while ticked; cleared again when unticked.
        Plain.Text = Show.IsChecked == true ? Box.Password : "";
        Plain.Visibility = Show.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Clear()
    {
        Box.Clear();
        Plain.Text = "";
    }
}

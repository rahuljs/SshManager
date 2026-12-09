using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace SshManager.App.Dialogs;

public enum DialogChoice { Primary, Secondary, Close }

/// <summary>Fluent-styled modal dialog: a title, any content, and up to three buttons.</summary>
public partial class DialogWindow : FluentWindow
{
    private Func<string?>? _validate;

    public DialogChoice Choice { get; private set; } = DialogChoice.Close;

    private DialogWindow()
    {
        InitializeComponent();
        // WPF mis-measures SizeToContent with a custom window chrome (leaves an unpainted strip at
        // the right/bottom); re-applying it after the first render gives the exact size.
        ContentRendered += (_, _) =>
        {
            SizeToContent = SizeToContent.Manual;
            SizeToContent = SizeToContent.WidthAndHeight;
        };
    }

    public static DialogChoice Show(Window? owner, string title, object content, string primary,
        string? secondary = null, string close = "Cancel", bool danger = false, Func<string?>? validate = null)
    {
        var dialog = new DialogWindow
        {
            Title = title,
            Owner = owner is { IsVisible: true } ? owner : null,
            _validate = validate,
        };
        if (dialog.Owner is null) dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        dialog.TitleBar.Title = title;
        dialog.Body.Content = content is string text
            ? new System.Windows.Controls.TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 }
            : content;
        dialog.PrimaryButton.Content = primary;
        if (danger) dialog.PrimaryButton.Appearance = ControlAppearance.Danger;
        if (secondary is not null)
        {
            dialog.SecondaryButton.Content = secondary;
            dialog.SecondaryButton.Visibility = Visibility.Visible;
        }
        dialog.CloseButton.Content = close;

        dialog.ShowDialog();
        return dialog.Choice;
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        // Commit a text box that still has focus before validating.
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox tb)
            tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();

        var error = _validate?.Invoke();
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Choice = DialogChoice.Primary;
        Close();
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        Choice = DialogChoice.Secondary;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Choice = DialogChoice.Close;
        Close();
    }
}

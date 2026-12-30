using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using SshManager.App.Controls;

namespace SshManager.App.Dialogs;

public enum DialogChoice { Primary, Secondary, Close }

/// <summary>Modal dialog: a title, any content, and up to three buttons. <see cref="Show(Window?, string, object, string, string?, string, bool, Func{string?}?)"/> returns when it is closed.</summary>
public partial class DialogWindow : Window
{
    private Func<string?>? _validate;
    public DialogChoice Choice { get; private set; } = DialogChoice.Close;

    public DialogWindow()
    {
        InitializeComponent();
        // Without a focused control here, Enter and Escape would still go to the window behind.
        // For something risky the safe answer has the focus.
        Opened += (_, _) => Dispatcher.UIThread.Post(() => { if (!IsKeyboardFocusWithin) (PrimaryButton.Appearance == Appearance.Danger ? CloseButton : PrimaryButton).Focus(); }, DispatcherPriority.Input);
    }

    public static DialogChoice Show(Window? owner, string title, object content, string primary,
        string? secondary = null, string close = "Cancel", bool danger = false, Func<string?>? validate = null)
    {
        // A dialog opened from a dialog belongs to the one on top.
        while (owner?.OwnedWindows.LastOrDefault(w => w.IsVisible) is { } top) owner = top;
        var dialog = new DialogWindow { Title = title, _validate = validate };
        dialog.Heading.Text = title;
        dialog.Body.Content = content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 } : content;
        dialog.PrimaryButton.Content = primary;
        if (danger) dialog.PrimaryButton.Appearance = Appearance.Danger;
        if (secondary is not null) { dialog.SecondaryButton.Content = secondary; dialog.SecondaryButton.IsVisible = true; }
        dialog.CloseButton.Content = close;

        var frame = new DispatcherFrame();
        dialog.Closed += (_, _) => frame.Continue = false;
        if (owner is { IsVisible: true }) _ = dialog.ShowDialog(owner);
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowInTaskbar = true;
            dialog.Show();
        }
        Dispatcher.UIThread.PushFrame(frame);
        dialog.Body.Content = null;
        return dialog.Choice;
    }

    private void Primary_Click(object? sender, RoutedEventArgs e)
    {
        MainWindow.CommitFocusedEdit(this);
        if (_validate?.Invoke() is { } error)
        {
            ErrorText.Text = error;
            ErrorText.IsVisible = true;
            return;
        }
        Choice = DialogChoice.Primary;
        Close();
    }

    private void Secondary_Click(object? sender, RoutedEventArgs e) { Choice = DialogChoice.Secondary; Close(); }
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}

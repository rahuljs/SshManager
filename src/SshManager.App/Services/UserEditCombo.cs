using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SshManager.App.Services;

/// <summary>
/// For editable ComboBoxes whose Text is bound with UpdateSourceTrigger=Explicit: writes the text back only after a
/// real user edit (leaving the box, or picking from the list), and only to the item that was being edited.
/// Without this, WPF pushes an empty Text into the host when the page is torn down (its ItemsSource binding breaks
/// first) and pushes one host's half-typed value into the next host when the selection changes.
/// </summary>
public static class UserEditCombo
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(UserEditCombo), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    /// <summary>The DataContext when the user started editing; the text is only ever written back to it.</summary>
    private static readonly DependencyProperty EditTargetProperty = DependencyProperty.RegisterAttached(
        "EditTarget", typeof(object), typeof(UserEditCombo), new PropertyMetadata(null));

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox combo || e.NewValue is not true) return;
        combo.GotKeyboardFocus += (_, _) => combo.SetValue(EditTargetProperty, combo.DataContext);
        combo.LostKeyboardFocus += (_, _) => { if (!combo.IsKeyboardFocusWithin) Commit(combo); };
        // Picking from the list: Text is updated after the popup closes.
        combo.DropDownClosed += (_, _) => combo.Dispatcher.BeginInvoke(() => Commit(combo), DispatcherPriority.Input);
        combo.KeyDown += (_, args) => { if (args.Key == Key.Enter) Commit(combo); };
    }

    /// <summary>Pushes the text if the box is still on screen and still shows the item the user was editing.</summary>
    public static void Commit(ComboBox combo)
    {
        if (!combo.IsLoaded || combo.DataContext is null || !ReferenceEquals(combo.DataContext, combo.GetValue(EditTargetProperty)))
            return;
        combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
    }
}

using System.Windows.Data;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Wpf.Ui.Controls;

namespace SshManager.App.Controls;

/// <summary>One icon from Microsoft's Fluent System Icons font.</summary>
public sealed class SymbolIcon : TextBlock
{
    public static readonly StyledProperty<SymbolRegular> SymbolProperty = AvaloniaProperty.Register<SymbolIcon, SymbolRegular>(nameof(Symbol));
    public static readonly StyledProperty<bool> FilledProperty = AvaloniaProperty.Register<SymbolIcon, bool>(nameof(Filled));
    private static readonly FontFamily Regular = new("avares://sshmanager/Assets/FluentIcons-Regular.ttf#FluentSystemIcons-Regular");
    private static readonly FontFamily Solid = new("avares://sshmanager/Assets/FluentIcons-Filled.ttf#FluentSystemIcons-Filled");

    public SymbolIcon()
    {
        FontFamily = Regular;
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);
    public SymbolRegular Symbol { get => GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }
    public bool Filled { get => GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SymbolProperty && change.Property != FilledProperty) return;
        FontFamily = Filled ? Solid : Regular;
        Text = Symbol == 0 ? "" : char.ConvertFromUtf32(Filled ? Symbols.Filled(Symbol) : (int)Symbol);
    }
}

public enum Appearance { Secondary, Primary, Transparent, Caution, Danger }

/// <summary>A button with an optional icon before its text. Looks are in App.axaml.</summary>
public class Button : Avalonia.Controls.Button
{
    public static readonly StyledProperty<SymbolRegular> IconProperty = AvaloniaProperty.Register<Button, SymbolRegular>(nameof(Icon));
    public static readonly StyledProperty<Appearance> AppearanceProperty = AvaloniaProperty.Register<Button, Appearance>(nameof(Appearance));
    public static readonly DirectProperty<Button, bool> HasIconProperty = AvaloniaProperty.RegisterDirect<Button, bool>(nameof(HasIcon), b => b.HasIcon);
    public static readonly DirectProperty<Button, bool> HasTextProperty = AvaloniaProperty.RegisterDirect<Button, bool>(nameof(HasText), b => b.HasText);

    protected override Type StyleKeyOverride => typeof(Button);
    public SymbolRegular Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Appearance Appearance { get => GetValue(AppearanceProperty); set => SetValue(AppearanceProperty, value); }
    public bool HasIcon => Icon != 0;
    public bool HasText => Content is not null;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty) RaisePropertyChanged(HasIconProperty, !HasIcon, HasIcon);
        if (change.Property == ContentProperty) RaisePropertyChanged(HasTextProperty, !HasText, HasText);
        if (change.Property == AppearanceProperty)
            foreach (var a in Enum.GetValues<Appearance>()) PseudoClasses.Set(":" + a.ToString().ToLowerInvariant(), a == Appearance);
        // Icon-only buttons are read out by their tooltip.
        if (change.Property == ToolTip.TipProperty && Content is null && AutomationProperties.GetName(this) is null or "" && change.NewValue is string tip)
            AutomationProperties.SetName(this, tip);
    }
}

/// <summary>Text box with an optional leading icon.</summary>
public class TextBox : Avalonia.Controls.TextBox
{
    public static readonly StyledProperty<SymbolRegular> IconProperty = AvaloniaProperty.Register<TextBox, SymbolRegular>(nameof(Icon));
    protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TextBox);
    public SymbolRegular Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty)
            InnerLeftContent = new SymbolIcon { Symbol = Icon, FontSize = 16, Margin = new Thickness(10, 0, 0, 0), Opacity = 0.7 };
    }
}

/// <summary>
/// Editable drop-down whose value is written back only after a real user edit (leaving the box, picking from the list, Enter),
/// and only to the item that was being edited.
/// </summary>
public class EditCombo : ComboBox
{
    public static readonly StyledProperty<string?> ValueProperty =
        AvaloniaProperty.Register<EditCombo, string?>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    private object? _target;
    private bool _editing;

    public EditCombo()
    {
        IsEditable = true;
        AddHandler(GotFocusEvent, (_, _) => Begin(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, _) => Dispatcher.UIThread.Post(() => { if (!IsKeyboardFocusWithin && !IsDropDownOpen) { Commit(); _editing = false; } }),
            RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter && !IsDropDownOpen) Commit(); }, RoutingStrategies.Tunnel);
        DropDownOpened += (_, _) => Begin();
        DropDownClosed += (_, _) => Dispatcher.UIThread.Post(Commit);
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    private void Begin()
    {
        if (_editing) return;
        _editing = true;
        _target = DataContext;
    }

    public void Commit()
    {
        if (!_editing || DataContext is null || !ReferenceEquals(DataContext, _target)) return;
        SetCurrentValue(ValueProperty, Text ?? "");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty && (Text ?? "") != (Value ?? "")) ShowValue();
        if (change.Property == DataContextProperty) { _editing = false; Dispatcher.UIThread.Post(ShowValue); }
        // A refreshed list of choices must not wipe the text.
        if (change.Property == ItemsSourceProperty) Dispatcher.UIThread.Post(() => { if (!_editing) ShowValue(); });
    }

    private void ShowValue()
    {
        if ((Text ?? "") == (Value ?? "")) return;
        SelectedItem = null;
        SetCurrentValue(TextProperty, Value ?? "");
    }
}

/// <summary>
/// List over a <see cref="CollectionView"/>, with group headings. <see cref="Selected"/> survives re-sorting and regrouping:
/// it becomes null only when the item is no longer shown.
/// </summary>
public class ViewList : ListBox
{
    public static readonly StyledProperty<ICollectionView?> ViewProperty = AvaloniaProperty.Register<ViewList, ICollectionView?>(nameof(View));
    public static readonly StyledProperty<object?> SelectedProperty =
        AvaloniaProperty.Register<ViewList, object?>(nameof(Selected), defaultBindingMode: BindingMode.TwoWay);
    private bool _syncing;

    protected override Type StyleKeyOverride => typeof(ListBox);
    public ICollectionView? View { get => GetValue(ViewProperty); set => SetValue(ViewProperty, value); }
    public object? Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ViewProperty)
        {
            if (change.OldValue is CollectionView old) old.RowsChanged -= OnRows;
            if (IsAttached && change.NewValue is CollectionView view) { view.RowsChanged += OnRows; view.Refresh(); Show(view); }
        }
        else if (change.Property == SelectedProperty && !_syncing) Sync(() => SelectedItem = ItemsSource is IEnumerable<object> i && i.Contains(Selected) ? Selected : null);
        else if (change.Property == SelectedItemProperty && !_syncing && SelectedItem is not GroupHeader) Sync(() => SetCurrentValue(SelectedProperty, SelectedItem));
    }

    private bool IsAttached => TopLevel.GetTopLevel(this) is not null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (View is not CollectionView view) return;
        view.RowsChanged -= OnRows;
        view.RowsChanged += OnRows;
        view.Refresh();
        Show(view);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (View is CollectionView view) view.RowsChanged -= OnRows;
    }

    private void OnRows(object? sender, EventArgs e) => Show((CollectionView)sender!);

    private void Show(CollectionView view)
    {
        var offset = Scroll?.Offset ?? default;
        Sync(() =>
        {
            ItemsSource = view.Rows;
            bool shown = Selected is not null && view.Rows.Contains(Selected);
            SelectedItem = shown ? Selected : null;
            if (!shown) SetCurrentValue(SelectedProperty, null);
        });
        Dispatcher.UIThread.Post(() => { if (Scroll is { } s) s.Offset = offset; }, DispatcherPriority.Loaded);
    }

    private void Sync(Action action)
    {
        _syncing = true;
        try { action(); } finally { _syncing = false; }
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        bool header = item is GroupHeader;
        container.IsEnabled = !header;
        container.Focusable = !header;
        container.Classes.Set("group", header);
    }
}

/// <summary>Plain (not selectable) items over a <see cref="CollectionView"/>.</summary>
public class ViewItems : ItemsControl
{
    public static readonly StyledProperty<ICollectionView?> ViewProperty = AvaloniaProperty.Register<ViewItems, ICollectionView?>(nameof(View));
    protected override Type StyleKeyOverride => typeof(ItemsControl);
    public ICollectionView? View { get => GetValue(ViewProperty); set => SetValue(ViewProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ViewProperty) return;
        if (change.OldValue is CollectionView old) old.RowsChanged -= OnRows;
        if (change.NewValue is not CollectionView view) { ItemsSource = null; return; }
        view.RowsChanged += OnRows;
        view.Refresh();
        ItemsSource = view.Rows;
    }

    private void OnRows(object? sender, EventArgs e) => ItemsSource = ((CollectionView)sender!).Rows;
}

/// <summary>
/// Runs a command of the page's view model on the row a context menu was opened for:
/// <c>&lt;MenuItem ui:Row.Command="ConnectCommand" /&gt;</c>.
/// </summary>
public static class Row
{
    public static readonly AttachedProperty<string?> CommandProperty = AvaloniaProperty.RegisterAttached<MenuItem, string?>("Command", typeof(Row));
    public static string? GetCommand(MenuItem item) => item.GetValue(CommandProperty);
    public static void SetCommand(MenuItem item, string? value) => item.SetValue(CommandProperty, value);

    static Row() => CommandProperty.Changed.AddClassHandler<MenuItem>((item, _) =>
    {
        item.Click += (_, _) => { if (Find(item) is { } c && c.CanExecute(item.DataContext)) c.Execute(item.DataContext); };
        item.AttachedToVisualTree += (_, _) => item.IsEnabled = Find(item)?.CanExecute(item.DataContext) == true;
    });

    private static ICommand? Find(MenuItem item)
    {
        // While open, a context menu lives in a popup of its own; the popup knows the row it was opened on.
        var menu = item.FindLogicalAncestorOfType<ContextMenu>();
        var row = menu?.PlacementTarget ?? (menu?.Parent as Popup)?.PlacementTarget ?? menu?.Parent as Control;
        var model = row?.FindAncestorOfType<UserControl>()?.DataContext;
        return model?.GetType().GetProperty(GetCommand(item)!)?.GetValue(model) as ICommand;
    }
}

public static class Choices
{
    public static string[] YesNo { get; } = ["yes", "no"];
}

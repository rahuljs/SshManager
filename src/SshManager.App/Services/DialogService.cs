using System.Windows;
using SshManager.App.Dialogs;
using SshManager.Core.Diff;

namespace SshManager.App.Services;

public sealed record FileDiff(string FileName, IReadOnlyList<DiffLine> Lines);

/// <summary>All modal UI goes through here so view models stay testable and free of windows.</summary>
public sealed class DialogService
{
    private static Window? Owner => Application.Current?.MainWindow;

    public bool Confirm(string title, string message, string yes = "Yes", bool danger = false)
        => DialogWindow.Show(Owner, title, message, yes, close: "Cancel", danger: danger) == DialogChoice.Primary;

    public DialogChoice Ask(string title, string message, string primary, string secondary, string close = "Cancel")
        => DialogWindow.Show(Owner, title, message, primary, secondary, close);

    public void Info(string title, string message) => DialogWindow.Show(Owner, title, message, "OK", close: "Close");

    public bool ShowForm(string title, object content, string primary, Func<string?>? validate = null)
        => DialogWindow.Show(Owner, title, content, primary, validate: validate) == DialogChoice.Primary;

    /// <summary>Where to save, or null when cancelled. Windows asks before replacing a file.</summary>
    public string? PickSaveFile(string title, string fileName, string filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = title, FileName = fileName, Filter = filter, AddExtension = true };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? PickOpenFile(string title, string filter)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public bool ReviewChanges(IReadOnlyList<FileDiff> diffs)
        => DialogWindow.Show(Owner, "Review changes", new ReviewChangesView { DataContext = diffs }, "Save") == DialogChoice.Primary;
}

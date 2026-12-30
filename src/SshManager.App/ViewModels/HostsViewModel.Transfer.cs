using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using SshManager.App.Dialogs;
using SshManager.App.Services;
using SshManager.Core.Config;
using SshManager.Core.Tools;
using SshManager.Core.Transfer;

namespace SshManager.App.ViewModels;

/// <summary>Export hosts to a file and import them from one.</summary>
public sealed partial class HostsViewModel
{
    /// <summary>From a host's right-click menu only that host is ticked; from the button, all of them.</summary>
    [RelayCommand]
    private void Export(HostItemViewModel? only)
    {
        if (Hosts.Count == 0)
        {
            _toast.Show("There are no hosts to export yet.");
            return;
        }

        var rows = Hosts.OrderBy(h => h.GroupOrder).ThenBy(h => h.GroupKey, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Order)
            .Select(h => new ExportRow(h) { IsSelected = only is null || h == only }).ToList();
        var model = new ExportModel(rows, Session.SshDirectory);
        if (!_dialogs.ShowForm("Export hosts", new ExportView { DataContext = model }, "Export…", model.Validate)) return;

        var path = _dialogs.PickSaveFile("Export hosts",
            $"{(model.AsConfig ? "ssh-config" : "ssh-manager-hosts")}-{DateTime.Now:yyyy-MM-dd}{(model.AsConfig ? ".txt" : ".json")}",
            model.AsConfig ? "ssh config|*.txt;*.conf;config|All files|*.*" : "SSH Manager export|*.json");
        if (path is null) return;
        if (Session.Sources.Any(s => Path.GetFullPath(s.FilePath).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
        {
            _dialogs.Info("Choose another file", "That is the ssh config you have open. An export would replace it.");
            return;
        }

        try
        {
            var blocks = model.Blocks.OrderBy(b => Hosts.First(h => h.Block == b).Order).ToList();
            var text = model.AsConfig
                ? HostExporter.ToConfig(blocks, Session.SshDirectory)
                : HostExporter.ToJson(blocks, State, Session.SshDirectory, model.Options, DateTime.Now);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            _toast.Success($"Exported {Count(blocks.Count)} to {Path.GetFileName(path)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.Info("Not exported", ex.Message);
        }
    }

    [RelayCommand]
    private void ImportFile()
    {
        var path = _dialogs.PickOpenFile("Import hosts", "All files|*.*|SSH Manager export|*.json");
        if (path is null) return;

        ImportFile file;
        try
        {
            if (new FileInfo(path).Length > HostImporter.MaxBytes) throw new FormatException("The file is too big to be a list of hosts.");
            file = HostImporter.Read(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            _dialogs.Info("Cannot import", ex.Message);
            return;
        }

        var model = new ImportModel(ImportRows(file), file.Notes, file.Entries.Any(e => !e.Extras.IsEmpty));
        if (model.Rows.All(r => !r.CanSelect))
        {
            _dialogs.Info("Nothing to import", "You already have every host in this file, with the same settings.");
            return;
        }
        if (!_dialogs.ShowForm("Import from " + Path.GetFileName(path), new ImportView { DataContext = model }, "Import",
                () => ImportPlan.Validate(model.Choices, Session.AliasTaken, HasPassword, Session.SshDirectory))) return;

        var (last, before) = ImportPlan.Apply(model.Choices, Session.Main.Document, SourceDoc, State, model.WithExtras);
        // Extras live outside the config, so the import's undo step carries them along.
        var after = before.Keys.ToDictionary(a => a, a => HostExtras.Of(State, a));
        Session.Commit(new ConfigSession.StepEffect(
            Undo: () =>
            {
                foreach (var alias in before.Keys) after[alias] = HostExtras.Of(State, alias);
                foreach (var (alias, extras) in before) extras.Restore(State, alias);
            },
            Redo: () => { foreach (var (alias, extras) in after) extras.Restore(State, alias); }));
        SearchText = "";
        Rebuild(last);

        if (Session.IsDirty) _toast.Success($"Imported {Count(model.Choices.Count)}. Save to write to the config, or Undo to take it back.");
        else
        {
            _saveState();
            _toast.Success($"Added extras to {Count(model.Choices.Count)}.");
        }
    }

    private List<ImportRow> ImportRows(ImportFile file)
    {
        var mine = Session.AllBlocks.Select(x => x.Block).ToList();
        var names = file.Entries.SelectMany(e => HostImporter.Names(e.Block)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return file.Entries.Select(entry =>
        {
            var existing = HostImporter.FindExisting(entry.Block, mine);
            var status = HostImporter.Compare(entry.Block, existing, Session.SshDirectory);
            var missing = entry.Block.GetAll("IdentityFile")
                .Where(k => !k.Trim('"').Equals("none", StringComparison.OrdinalIgnoreCase))
                .Where(k => !HostImporter.IsNetworkPath(k)) // never touch a path on another computer from here
                .Where(IsMissing).ToList();
            return new ImportRow(entry, existing, status, existing is { IsWildcard: false } && entry.Extras.AddsTo(State, existing.Alias), missing, NewName(entry.Block));
        }).OrderBy(r => r.Entry.Block.Group is not null ? 0 : r.Entry.Block.IsWildcard ? 2 : 1).ThenBy(r => r.Group, StringComparer.OrdinalIgnoreCase).ToList();

        bool IsMissing(string key)
        {
            try { return HostValidator.IdentityFileWarning(key, Session.SshDirectory) is not null; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return true; }
        }

        string NewName(ConfigBlock block)
        {
            for (int i = 2; ; i++)
            {
                var name = $"{block.Alias}-{i}";
                if (!Session.AliasTaken(name, null) && names.Add(name)) return name;
            }
        }
    }

    private static bool HasPassword(string alias)
    {
        try { return CredentialStore.Exists(alias); }
        catch (Exception) { return true; } // can't tell: be careful
    }

    private static string Count(int n) => n == 1 ? "1 host" : $"{n} hosts";
}

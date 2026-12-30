using SshManager.Core.Config;
using SshManager.Core.State;

namespace SshManager.Core.Transfer;

public enum ImportAction
{
    /// <summary>Add as a new host, under <see cref="ImportChoice.Name"/>.</summary>
    Add,
    /// <summary>Put the file's version in place of the existing host.</summary>
    Replace,
    /// <summary>The host is already the same: only add its extras.</summary>
    ExtrasOnly,
}

/// <param name="Name">The Host line to use for <see cref="ImportAction.Add"/>.</param>
/// <param name="Existing">The host here that it clashes with, if any.</param>
public sealed record ImportChoice(ImportEntry Entry, ImportAction Action, string Name, ConfigBlock? Existing);

/// <summary>Checks and carries out what the user chose to import. Only changes the open documents and state; nothing is saved here.</summary>
public static class ImportPlan
{
    /// <summary>Null when the choices can be imported, otherwise what to fix.</summary>
    public static string? Validate(IReadOnlyList<ImportChoice> choices, Func<string, ConfigBlock?, bool> taken, Func<string, bool> hasSavedPassword, string sshDirectory)
    {
        if (choices.Count == 0) return "Tick at least one host.";
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var replaced = new HashSet<ConfigBlock>();
        foreach (var c in choices.Where(c => c.Action != ImportAction.ExtrasOnly && !c.Entry.Block.IsMatch))
        {
            var name = NameOf(c);
            if (HostImporter.NameProblem(name) is { } problem) return problem;
            foreach (var n in Split(name))
            {
                if (!used.Add(n)) return $"\"{n}\" would be imported twice. Untick one of them or give it a new name.";
                if (taken(n, c.Action == ImportAction.Replace ? c.Existing : null)) return $"\"{n}\" is already used by another host. Choose a new name.";
            }
            if (c.Action == ImportAction.Replace && !replaced.Add(c.Existing!)) return $"\"{c.Existing!.Patterns}\" would be replaced twice. Untick one of them.";

            // A saved password belongs to a name: never let a file point that name at a different server.
            var alias = Split(name)[0];
            if (hasSavedPassword(alias) &&
                !(c.Action == ImportAction.Replace && HostImporter.SameLoginTarget(c.Entry.Block, c.Existing!, sshDirectory)))
                return $"A password is saved in Windows for \"{alias}\", but the file has a different login for it. Import it with a new name, or forget the saved password first.";
        }
        return null;
    }

    /// <summary>Applies the choices. Returns the last host added or replaced, and what each touched host's extras were before.</summary>
    public static (ConfigBlock? Last, Dictionary<string, HostExtras> Before) Apply(
        IReadOnlyList<ImportChoice> choices, SshConfigDocument main, Func<ConfigBlock, SshConfigDocument> documentOf, AppState state, bool withExtras)
    {
        var before = new Dictionary<string, HostExtras>(StringComparer.OrdinalIgnoreCase);
        ConfigBlock? last = null;
        foreach (var c in choices)
        {
            var block = c.Existing;
            HostExtras? moved = null;
            if (c.Action == ImportAction.Add)
            {
                block = main.AddBlock(c.Entry.Block);
                if (!block.IsMatch && block.Patterns != c.Name.Trim()) block.SetPatterns(c.Name.Trim());
                last = block;
            }
            else if (c.Action == ImportAction.Replace)
            {
                var doc = documentOf(c.Existing!);
                var oldAlias = c.Existing!.Alias;
                bool spaced = c.Existing.AllLines.Last().Kind == LineKind.Blank;
                last = block = doc.ReplaceBlock(c.Existing, doc.BlockToText(c.Entry.Block) + (spaced ? doc.NewLine : ""));
                if (!block.IsWildcard && !c.Existing.IsWildcard && !block.Alias.Equals(oldAlias, StringComparison.OrdinalIgnoreCase))
                {
                    // The host's main name changes: what was remembered for it goes along.
                    moved = Remember(oldAlias);
                    new HostExtras().Restore(state, oldAlias);
                }
            }

            if (block is null || block.IsWildcard) continue;
            Remember(block.Alias);
            moved?.MergeInto(state, block.Alias);
            if (withExtras) c.Entry.Extras.MergeInto(state, block.Alias);
        }
        return (last, before);

        HostExtras Remember(string alias)
        {
            var now = HostExtras.Of(state, alias);
            before.TryAdd(alias, now);
            return now;
        }
    }

    private static string NameOf(ImportChoice c) => c.Action == ImportAction.Add ? c.Name : c.Entry.Block.Patterns;
    private static string[] Split(string patterns) => patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

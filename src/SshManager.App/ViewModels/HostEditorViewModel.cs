using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Config;

namespace SshManager.App.ViewModels;

/// <summary>
/// Form fields for one Host block. Getters read straight from the block and setters write
/// straight into it, so the document is always the single source of truth.
/// </summary>
public sealed class HostEditorViewModel(ConfigBlock block, string newLine, Action changed) : ObservableObject
{
    private static readonly string[] TypedKeywords =
    [
        "HostName", "User", "Port", "IdentityFile", "IdentitiesOnly", "ProxyJump",
        "ForwardAgent", "ServerAliveInterval", "LocalForward",
    ];

    public ConfigBlock Block { get; } = block;

    public bool IsEditable => !Block.IsMatch;

    public string Patterns
    {
        get => Block.Patterns;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value.Trim() == Block.Patterns) return;
            Block.SetPatterns(value);
            OnPropertyChanged();
            changed();
        }
    }

    public string? Group
    {
        get => Block.Group;
        set
        {
            if ((value?.Trim() ?? "") == (Block.Group ?? "")) return;
            Block.SetGroup(value, newLine);
            OnPropertyChanged();
            changed();
        }
    }

    public string? HostName { get => Block.Get("HostName"); set => SetDirective("HostName", value); }
    public string? User { get => Block.Get("User"); set => SetDirective("User", value); }
    public string? Port { get => Block.Get("Port"); set => SetDirective("Port", value); }
    public string? IdentityFile { get => Block.Get("IdentityFile"); set => SetDirective("IdentityFile", value); }
    public string? IdentitiesOnly { get => Block.Get("IdentitiesOnly"); set => SetDirective("IdentitiesOnly", value); }
    public string? ProxyJump { get => Block.Get("ProxyJump"); set => SetDirective("ProxyJump", value); }
    public string? ForwardAgent { get => Block.Get("ForwardAgent"); set => SetDirective("ForwardAgent", value); }
    public string? ServerAliveInterval { get => Block.Get("ServerAliveInterval"); set => SetDirective("ServerAliveInterval", value); }
    public string? LocalForward { get => Block.Get("LocalForward"); set => SetDirective("LocalForward", value); }

    public int ExtraIdentityFiles => Math.Max(0, Block.GetAll("IdentityFile").Count - 1);

    /// <summary>Directives without a form field (and repeats of typed ones), edited in the Raw tab.</summary>
    public IReadOnlyList<string> OtherOptions =>
        Block.Directives
             .Where(l => !TypedKeywords.Contains(l.Keyword, StringComparer.OrdinalIgnoreCase)
                         || Block.Directives.First(d => d.IsKeyword(l.Keyword)) != l)
             .Select(l => $"{l.Keyword} {l.Value}")
             .ToList();

    private void SetDirective(string keyword, string? value, [CallerMemberName] string property = "")
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (normalized == Block.Get(keyword)) return;
        Block.Set(keyword, normalized, newLine);
        OnPropertyChanged(property);
        OnPropertyChanged(nameof(OtherOptions));
        changed();
    }
}

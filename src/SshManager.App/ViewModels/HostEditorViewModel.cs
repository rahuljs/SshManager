using System.Collections;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Config;

namespace SshManager.App.ViewModels;

public sealed record EditorContext(
    string SshDirectory,
    Func<string, ConfigBlock, bool> AliasTaken,
    Func<string, bool> IsKnownAlias,
    Action Changed,
    Action<string, string> Renamed);

/// <summary>
/// Form fields for one Host block. Valid values are written straight into the block (the
/// document stays the single source of truth); invalid ones are held here with an error and
/// never reach the file.
/// </summary>
public sealed class HostEditorViewModel(ConfigBlock block, string newLine, EditorContext ctx)
    : ObservableObject, INotifyDataErrorInfo
{
    private static readonly string[] TypedKeywords =
    [
        "HostName", "User", "Port", "IdentityFile", "IdentitiesOnly", "ProxyJump",
        "ForwardAgent", "ServerAliveInterval", "LocalForward",
    ];

    private readonly Dictionary<string, string> _errors = new();
    private readonly Dictionary<string, string?> _pending = new();

    public ConfigBlock Block { get; } = block;
    public bool IsEditable => !Block.IsMatch;

    public string Patterns
    {
        get => Pending() ?? Block.Patterns;
        set
        {
            if (SetError(HostValidator.ValidatePatterns(value, a => ctx.AliasTaken(a, Block)), value)) return;
            if (value.Trim() == Block.Patterns) return;
            var oldAlias = Block.Alias;
            Block.SetPatterns(value);
            ctx.Renamed(oldAlias, Block.Alias);
            OnPropertyChanged();
            ctx.Changed();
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
            ctx.Changed();
        }
    }

    public string? HostName { get => Block.Get("HostName"); set => SetDirective("HostName", value); }
    public string? User { get => Block.Get("User"); set => SetDirective("User", value); }
    public string? Port { get => Pending() ?? Block.Get("Port"); set => SetDirective("Port", value, HostValidator.ValidatePort); }
    public string? IdentityFile { get => Block.Get("IdentityFile"); set => SetDirective("IdentityFile", value); }
    public string? IdentitiesOnly { get => Pending() ?? Block.Get("IdentitiesOnly"); set => SetDirective("IdentitiesOnly", value, HostValidator.ValidateYesNo); }
    public string? ProxyJump { get => Block.Get("ProxyJump"); set => SetDirective("ProxyJump", value); }
    public string? ForwardAgent { get => Pending() ?? Block.Get("ForwardAgent"); set => SetDirective("ForwardAgent", value, HostValidator.ValidateYesNo); }
    public string? ServerAliveInterval { get => Pending() ?? Block.Get("ServerAliveInterval"); set => SetDirective("ServerAliveInterval", value, HostValidator.ValidateSeconds); }
    public string? LocalForward { get => Block.Get("LocalForward"); set => SetDirective("LocalForward", value); }

    public string? PatternsError => Error(nameof(Patterns));
    public string? PortError => Error(nameof(Port));
    public string? IdentitiesOnlyError => Error(nameof(IdentitiesOnly));
    public string? ForwardAgentError => Error(nameof(ForwardAgent));
    public string? ServerAliveIntervalError => Error(nameof(ServerAliveInterval));

    public string? IdentityFileWarning => HostValidator.IdentityFileWarning(IdentityFile, ctx.SshDirectory);
    public string? ProxyJumpWarning => HostValidator.ProxyJumpWarning(ProxyJump, ctx.IsKnownAlias);

    public int ExtraIdentityFiles => Math.Max(0, Block.GetAll("IdentityFile").Count - 1);

    /// <summary>Directives without a form field (and repeats of typed ones), edited in the Raw tab.</summary>
    public IReadOnlyList<string> OtherOptions =>
        Block.Directives
             .Where(l => !TypedKeywords.Contains(l.Keyword, StringComparer.OrdinalIgnoreCase)
                         || Block.Directives.First(d => d.IsKeyword(l.Keyword)) != l)
             .Select(l => $"{l.Keyword} {l.Value}")
             .ToList();

    public bool HasOtherOptions => OtherOptions.Count > 0;

    private void SetDirective(string keyword, string? value, Func<string?, string?>? validate = null,
        [CallerMemberName] string property = "")
    {
        if (validate is not null && SetError(validate(value), value, property)) return;

        var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (normalized == Block.Get(keyword)) return;
        Block.Set(keyword, normalized, newLine);
        OnPropertyChanged(property);
        OnPropertyChanged(nameof(OtherOptions));
        OnPropertyChanged(nameof(HasOtherOptions));
        OnPropertyChanged(nameof(IdentityFileWarning));
        OnPropertyChanged(nameof(ProxyJumpWarning));
        ctx.Changed();
    }

    // ----- validation plumbing -----

    public bool HasErrors => _errors.Count > 0;
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public IEnumerable GetErrors(string? propertyName)
        => propertyName is not null && _errors.TryGetValue(propertyName, out var e) ? new[] { e } : Array.Empty<string>();

    private string? Error(string property) => _errors.GetValueOrDefault(property);
    private string? Pending([CallerMemberName] string property = "") => _pending.GetValueOrDefault(property);

    /// <summary>Records or clears an error. Returns true when the value is invalid (and was not applied).</summary>
    private bool SetError(string? error, string? value, [CallerMemberName] string property = "")
    {
        bool had = _errors.ContainsKey(property);
        if (error is null)
        {
            _errors.Remove(property);
            _pending.Remove(property);
        }
        else
        {
            _errors[property] = error;
            _pending[property] = value;
        }

        if (had || error is not null)
        {
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(property));
            OnPropertyChanged(property + "Error");
        }
        return error is not null;
    }
}

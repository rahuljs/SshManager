using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Config;

namespace SshManager.App.ViewModels;

/// <summary>Fields of the "New host" dialog.</summary>
public sealed partial class NewHostModel(IReadOnlyList<string> keyFiles, IReadOnlyList<string> groups) : ObservableObject
{
    public IReadOnlyList<string> KeyFiles { get; } = keyFiles;
    public IReadOnlyList<string> Groups { get; } = groups;

    [ObservableProperty] private string _alias = "";
    [ObservableProperty] private string _hostName = "";
    [ObservableProperty] private string _user = "";
    [ObservableProperty] private string _port = "";
    [ObservableProperty] private string _identityFile = "";
    [ObservableProperty] private string _group = "";
    [ObservableProperty] private bool _testAfterAdding = true;

    public string? Validate(Func<string, bool> aliasTaken)
    {
        var aliasError = HostValidator.ValidatePatterns(Alias, aliasTaken);
        if (aliasError is not null) return aliasError;
        if (Alias.Trim().Contains(' ')) return "Use a single alias here; add more later in the Host field.";
        if (string.IsNullOrWhiteSpace(HostName)) return "HostName (IP or DNS name) is required.";
        return HostValidator.ValidatePort(Port);
    }
}

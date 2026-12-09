using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Import;

namespace SshManager.App.ViewModels;

public sealed partial class PuttyImportItem(PuttySession session, string alias, string? key, string? note) : ObservableObject
{
    public PuttySession Session { get; } = session;
    public string? Key { get; } = key;
    public string? Note { get; } = note;
    public string Target => (Session.User is null ? "" : Session.User + "@") + Session.HostName +
                            (Session.Port == 22 ? "" : ":" + Session.Port) + $"   ({Session.SessionName})";

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _alias = alias;
}

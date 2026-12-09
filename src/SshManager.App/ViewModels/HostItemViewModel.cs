using CommunityToolkit.Mvvm.ComponentModel;
using SshManager.Core.Config;

namespace SshManager.App.ViewModels;

/// <summary>One row in the host list.</summary>
public sealed class HostItemViewModel(ConfigBlock block) : ObservableObject
{
    public ConfigBlock Block { get; private set; } = block;

    public string Title => Block.IsMatch ? "Match " + Block.Patterns : Block.Patterns;

    public string Subtitle
    {
        get
        {
            if (Block.IsMatch) return "conditional block (edit in Raw tab)";
            var host = Block.Get("HostName") ?? (Block.IsWildcard ? "defaults for matching hosts" : Block.Alias);
            var user = Block.Get("User");
            var port = Block.Get("Port");
            return (user is null ? "" : user + "@") + host + (port is null ? "" : ":" + port);
        }
    }

    public string Group => Block.Group ?? (Block.IsWildcard ? "Defaults & patterns" : "Ungrouped");

    public bool CanConnect => !Block.IsWildcard;

    public bool Matches(string search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        return Contains(Block.Patterns) || Contains(Block.Get("HostName")) || Contains(Block.Get("User")) || Contains(Block.Group);

        bool Contains(string? s) => s?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true;
    }

    public void Replace(ConfigBlock block)
    {
        Block = block;
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Group));
        OnPropertyChanged(nameof(CanConnect));
    }
}

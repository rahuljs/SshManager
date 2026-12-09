using System.Reflection;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace SshManager.App.Services;

/// <summary>Loads (once) the embedded AvalonEdit syntax definitions in Assets/*.xshd.</summary>
public static class Syntax
{
    private static readonly Dictionary<string, IHighlightingDefinition?> Cache = new();

    public static IHighlightingDefinition? SshConfig => Load("SshConfig");
    public static IHighlightingDefinition? Log => Load("Log");

    private static IHighlightingDefinition? Load(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"SshManager.App.Assets.{name}.xshd");
        IHighlightingDefinition? definition = null;
        if (stream is not null)
        {
            using var reader = XmlReader.Create(stream);
            definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        }
        return Cache[name] = definition;
    }
}

using System.Reflection;
using SshManager.Core.Tools;

namespace SshManager.App.Services;

public static class AppInfo
{
    private static readonly string Informational =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>Display version, e.g. "1.2.0".</summary>
    public static string VersionText => Informational.Split('+')[0];

    public static Version Version => ReleaseCheck.ParseVersion(VersionText) ?? new Version(0, 0, 0);
}

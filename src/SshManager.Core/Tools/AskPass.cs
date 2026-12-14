using System.Text.RegularExpressions;

namespace SshManager.Core.Tools;

public enum PromptKind { Password, HostKey, Other }

/// <summary>
/// Hands a saved password to ssh without it ever appearing on a command line or in an environment
/// variable. ssh runs SshManager.exe as its SSH_ASKPASS program; the app sees the marker variables,
/// answers the prompt on stdout and exits. Only password prompts are answered from the saved credential;
/// unknown host keys are never accepted silently (refused in background checks, asked in a dialog when
/// the user connects); anything else (key passphrases, one-time codes) is refused.
/// </summary>
public static partial class AskPass
{
    /// <summary>Host alias whose saved password may be used. Its presence switches SshManager.exe into helper mode.</summary>
    public const string AliasVariable = "SSHMANAGER_ASKPASS_ALIAS";
    /// <summary>"interactive" when a person is watching (Connect / terminal commands); otherwise background.</summary>
    public const string ModeVariable = "SSHMANAGER_ASKPASS_MODE";

    /// <summary>ssh options for a saved-password login: allow prompts (answered by the helper) but only one try.</summary>
    public static readonly IReadOnlyList<string> PasswordOptions = ["-o", "BatchMode=no", "-o", "NumberOfPasswordPrompts=1"];

    public static IReadOnlyDictionary<string, string> Environment(string helperExe, string alias, bool interactive) => new Dictionary<string, string>
    {
        ["SSH_ASKPASS"] = helperExe,
        ["SSH_ASKPASS_REQUIRE"] = "force",
        [AliasVariable] = alias,
        [ModeVariable] = interactive ? "interactive" : "background",
    };

    [GeneratedRegex(@"continue connecting|authenticity of host|host key", RegexOptions.IgnoreCase)]
    private static partial Regex HostKeyRx();

    [GeneratedRegex(@"passphrase|verification code|one[- ]time|otp|token", RegexOptions.IgnoreCase)]
    private static partial Regex NotPasswordRx();

    [GeneratedRegex(@"password", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordRx();

    public static PromptKind Classify(string prompt)
    {
        if (HostKeyRx().IsMatch(prompt)) return PromptKind.HostKey;
        if (NotPasswordRx().IsMatch(prompt)) return PromptKind.Other;
        return PasswordRx().IsMatch(prompt) ? PromptKind.Password : PromptKind.Other;
    }

    /// <summary>
    /// The text to print for a prompt, or null to refuse (exit code 1).
    /// <paramref name="confirmHostKey"/> is asked only in interactive mode.
    /// </summary>
    public static string? Answer(string prompt, string alias, bool interactive, Func<string, string?> readPassword, Func<string, bool>? confirmHostKey)
    {
        switch (Classify(prompt))
        {
            case PromptKind.Password:
                return readPassword(alias);
            case PromptKind.HostKey:
                return interactive && confirmHostKey?.Invoke(prompt) == true ? "yes" : null;
            default:
                return null;
        }
    }
}

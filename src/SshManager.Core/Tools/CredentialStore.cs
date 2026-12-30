using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace SshManager.Core.Tools;

/// <summary>
/// Opt-in saved SSH passwords. On Linux: the login keyring (see SecretService). On Windows: Credential Manager (encrypted by Windows for the current
/// user, visible under Control Panel ▸ Credential Manager ▸ Windows Credentials as "SshManager:ssh/&lt;alias&gt;").
/// The app never writes a password anywhere else: not to the ssh config, state.json, logs or command lines.
/// </summary>
public static class CredentialStore
{
    public const string Prefix = "SshManager:ssh/";

    /// <summary>Lets tests use their own target names so they never touch real entries.</summary>
    public static string TargetFor(string alias, string prefix = Prefix) => prefix + alias.Trim().ToLowerInvariant();

    public static bool Exists(string alias, string prefix = Prefix) 
        => OperatingSystem.IsWindows() ? Read(alias, prefix) is not null : SavedPasswordIndex.Default.Contains(TargetFor(alias, prefix));

    public static void Save(string alias, string password, string prefix = Prefix)
    {
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Password is empty.", nameof(password));
        if (!OperatingSystem.IsWindows())
        {
            SecretService.Store(TargetFor(alias, prefix), "SSH Manager: " + alias.Trim(), password);
            SavedPasswordIndex.Default.Add(TargetFor(alias, prefix));
            return;
        }
        var blob = Encoding.Unicode.GetBytes(password);
        var blobPtr = Marshal.AllocCoTaskMem(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var cred = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = TargetFor(alias, prefix),
                Comment = "SSH password saved by SSH Manager",
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPtr,
                Persist = CRED_PERSIST_LOCAL_MACHINE, // this PC only; never roams to other machines
                UserName = alias.Trim(),
            };
            if (!CredWrite(ref cred, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            // Wipe our copies of the secret.
            Marshal.Copy(new byte[blob.Length], 0, blobPtr, blob.Length);
            Marshal.FreeCoTaskMem(blobPtr);
            Array.Clear(blob);
        }
    }

    public static string? Read(string alias, string prefix = Prefix)
    {
        if (!OperatingSystem.IsWindows()) return Exists(alias, prefix) ? SecretService.Lookup(TargetFor(alias, prefix)) : null;
        if (!CredRead(TargetFor(alias, prefix), CRED_TYPE_GENERIC, 0, out var ptr)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == IntPtr.Zero) return null;
            return Marshal.PtrToStringUni(cred.CredentialBlob, (int)cred.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public static bool Delete(string alias, string prefix = Prefix)
    {
        if (OperatingSystem.IsWindows()) return CredDelete(TargetFor(alias, prefix), CRED_TYPE_GENERIC, 0);
        if (!Exists(alias, prefix)) return false;
        SecretService.Clear(TargetFor(alias, prefix));
        SavedPasswordIndex.Default.Remove(TargetFor(alias, prefix));
        return true;
    }

    /// <summary>Moves a saved password when a host is renamed.</summary>
    public static void Rename(string oldAlias, string newAlias, string prefix = Prefix)
    {
        if (TargetFor(oldAlias, prefix) == TargetFor(newAlias, prefix)) return;
        var password = Read(oldAlias, prefix);
        if (password is null) return;
        Save(newAlias, password, prefix);
        Delete(oldAlias, prefix);
    }

    private const uint CRED_TYPE_GENERIC = 1;
    private const uint CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}

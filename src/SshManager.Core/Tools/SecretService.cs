using System.Runtime.InteropServices;

namespace SshManager.Core.Tools;

/// <summary>
/// The Linux login keyring (GNOME Keyring, KWallet) through libsecret, which Ubuntu Desktop ships with.
/// Entries show in "Passwords and Keys" as "SSH Manager: &lt;alias&gt;".
/// </summary>
internal static class SecretService
{
    private const string Lib = "libsecret-1.so.0";
    private const string Glib = "libglib-2.0.so.0";

    public static void Store(string target, string label, string password)
        => Call(target, attributes =>
        {
            var ok = secret_password_storev_sync(IntPtr.Zero, attributes, null, label, password, IntPtr.Zero, out var error);
            Check(error);
            if (!ok) throw new InvalidOperationException("The keyring did not save the password.");
            return true;
        });

    public static string? Lookup(string target)
        => Call(target, attributes =>
        {
            var ptr = secret_password_lookupv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out var error);
            Check(error);
            if (ptr == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUTF8(ptr); }
            finally { secret_password_free(ptr); } // wipes it first
        });

    public static bool Clear(string target)
        => Call(target, attributes =>
        {
            var ok = secret_password_clearv_sync(IntPtr.Zero, attributes, IntPtr.Zero, out var error);
            Check(error);
            return ok;
        });

    private static T Call<T>(string target, Func<IntPtr, T> action)
    {
        IntPtr table = IntPtr.Zero;
        var strings = new List<IntPtr>();
        IntPtr Text(string s) { var p = Marshal.StringToCoTaskMemUTF8(s); strings.Add(p); return p; }
        try
        {
            var glib = NativeLibrary.Load(Glib);
            table = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
            g_hash_table_insert(table, Text("application"), Text("sshmanager"));
            g_hash_table_insert(table, Text("target"), Text(target));
            return action(table);
        }
        catch (DllNotFoundException)
        {
            throw new InvalidOperationException("Saving passwords needs the libsecret library (package libsecret-1-0) and a keyring such as GNOME Keyring.");
        }
        finally
        {
            if (table != IntPtr.Zero) g_hash_table_unref(table);
            foreach (var p in strings) Marshal.FreeCoTaskMem(p);
        }
    }

    private static void Check(IntPtr error)
    {
        if (error == IntPtr.Zero) return;
        var message = Marshal.PtrToStringUTF8(Marshal.PtrToStructure<GError>(error).Message) ?? "unknown error";
        g_error_free(error);
        throw new InvalidOperationException("Keyring: " + message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GError { public uint Domain; public int Code; public IntPtr Message; }

    [DllImport(Glib)] private static extern IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);
    [DllImport(Glib)] private static extern int g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);
    [DllImport(Glib)] private static extern void g_hash_table_unref(IntPtr table);
    [DllImport(Glib)] private static extern void g_error_free(IntPtr error);

    [DllImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool secret_password_storev_sync(IntPtr schema, IntPtr attributes, [MarshalAs(UnmanagedType.LPUTF8Str)] string? collection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string label, [MarshalAs(UnmanagedType.LPUTF8Str)] string password, IntPtr cancellable, out IntPtr error);

    [DllImport(Lib)]
    private static extern IntPtr secret_password_lookupv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(Lib)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool secret_password_clearv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);

    [DllImport(Lib)] private static extern void secret_password_free(IntPtr password);
}

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SshManager.App.Services;

/// <summary>Global hotkey and "start with Windows" (HKCU Run key, opt-in).</summary>
public static class WindowsIntegration
{
    public const int HotkeyId = 0x5353;
    public const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000, VK_S = 0x53;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    /// <summary>Ctrl+Alt+S. Returns false if another program already owns it.</summary>
    public static bool RegisterQuickConnectHotkey(IntPtr hwnd) => RegisterHotKey(hwnd, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_S);

    public static void UnregisterQuickConnectHotkey(IntPtr hwnd) => UnregisterHotKey(hwnd, HotkeyId);

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "SshManager";

    public static bool IsStartWithWindowsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    public static void SetStartWithWindows(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && Environment.ProcessPath is { } exe) key.SetValue(RunValue, $"\"{exe}\" --tray");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}

using System.IO.Pipes;
using System.Runtime.InteropServices;
using BlueChat.Desktop.Core;
using Microsoft.Win32;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// What ties the app to Windows for the current user only (no administrator rights, docs/00 D69): the <c>bluechat:</c>
/// scheme and starting with Windows in HKCU, one running copy (a later start hands its link to it over a named pipe).
/// </summary>
internal static class WindowsIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "BlueChat";

    public static string Executable => Environment.ProcessPath ?? Application.ExecutablePath;

    /// <summary>Points <c>bluechat:</c> links at this copy of the app (each start, so an update takes them over).</summary>
    public static void RegisterScheme()
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{DesktopLinks.Scheme}");
        key.SetValue("", "URL:BlueChat");
        key.SetValue("URL Protocol", "");
        using var icon = key.CreateSubKey("DefaultIcon");
        icon.SetValue("", $"\"{Executable}\",0");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{Executable}\" \"%1\"");
    }

    public static void SetStartWithWindows(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on)
        {
            key.SetValue(RunValue, $"\"{Executable}\" --background");
        }
        else
        {
            key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }

    private static string PipeName => $"BlueChat.Desktop.{Environment.UserName}";

    /// <summary>Hands the arguments to the copy already running; false when none answers (this one carries on).</summary>
    public static bool HandToRunningCopy(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(500);
            using var writer = new StreamWriter(pipe);
            writer.WriteLine(args.FirstOrDefault(a => a.StartsWith(DesktopLinks.Scheme + ":", StringComparison.OrdinalIgnoreCase)) ?? "show");
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false; // nobody (of this user) answers: this copy carries on
        }
    }

    /// <summary>Listens for later starts: each sends one line (a link, or "show").</summary>
    public static async Task ListenAsync(Action<string> onMessage, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(pipe);
                if (await reader.ReadLineAsync(ct) is { Length: > 0 and < 2048 } line)
                {
                    onMessage(line);
                }
            }
            catch (IOException)
            {
                // A client that went away mid-line: wait for the next.
            }
            catch (UnauthorizedAccessException)
            {
                return; // the name is taken by someone else: no hand-over, the app itself still works
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // Screen capture prevention (T-592): WDA_EXCLUDEFROMCAPTURE leaves the window out of screenshots and recordings (Windows 10 2004
    // and later; earlier ones fall back to WDA_MONITOR, a black window).
    private const uint WdaNone = 0x0, WdaMonitor = 0x1, WdaExcludeFromCapture = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    /// <summary>Keeps a window out of screen captures, or lets them see it again.</summary>
    public static void ExcludeFromCapture(IntPtr window, bool on)
    {
        if (window == IntPtr.Zero)
        {
            return;
        }

        if (!on)
        {
            SetWindowDisplayAffinity(window, WdaNone);
        }
        else if (!SetWindowDisplayAffinity(window, WdaExcludeFromCapture))
        {
            SetWindowDisplayAffinity(window, WdaMonitor);
        }
    }

    // Global shortcut (RegisterHotKey, user32).
    public const int HotkeyMessage = 0x0312;

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    /// <summary>"Ctrl+Alt+M" and the like; false when it cannot be read or another app holds it.</summary>
    public static bool TryRegisterShortcut(IntPtr window, int id, string shortcut)
    {
        uint modifiers = 0x4000; // MOD_NOREPEAT
        Keys key = Keys.None;
        foreach (var part in shortcut.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL": modifiers |= 0x2; break;
                case "ALT": modifiers |= 0x1; break;
                case "SHIFT": modifiers |= 0x4; break;
                case "WIN": modifiers |= 0x8; break;
                default:
                    if (!Enum.TryParse(part, ignoreCase: true, out key))
                    {
                        return false;
                    }

                    break;
            }
        }

        return key != Keys.None && (modifiers & 0xF) != 0 && RegisterHotKey(window, id, modifiers, (uint)key);
    }

    public static void UnregisterShortcut(IntPtr window, int id) => UnregisterHotKey(window, id);
}

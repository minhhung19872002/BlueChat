using System.Diagnostics;
using BlueChat.Desktop.Core;
using Microsoft.Win32;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// The installed app in Windows (T-904), for this person only: its Start menu entry and its line in Settings > Installed apps, written at
/// each start so an update takes them over, and taking it all away again (<c>--uninstall</c>). A copy run from another folder writes nothing.
/// </summary>
internal static class Installation
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BlueChat";

    private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BlueChat.lnk");

    private static bool IsInstalled(string? program) => program is not null
        && Path.GetFullPath(program).StartsWith(Path.GetFullPath(Updater.AppsFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static void Register()
    {
        var program = WindowsIntegration.Executable;
        if (!IsInstalled(program))
        {
            return;
        }

        var folder = Path.GetDirectoryName(program)!;
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "BlueChat");
            key.SetValue("DisplayVersion", Updater.Current.ToString(3));
            key.SetValue("Publisher", "BlueChat");
            key.SetValue("DisplayIcon", program);
            key.SetValue("InstallLocation", folder);
            key.SetValue("UninstallString", $"\"{program}\" --uninstall");
            key.SetValue("QuietUninstallString", $"\"{program}\" --uninstall --quiet");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
            key.SetValue("EstimatedSize", (int)(new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024));
        }

        // Windows Script Host writes shortcuts on every Windows; where it is turned off, the app simply has no entry.
        if (Type.GetTypeFromProgID("WScript.Shell") is { } type)
        {
            try
            {
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic link = shell.CreateShortcut(Shortcut);
                link.TargetPath = program;
                link.WorkingDirectory = folder;
                link.Description = "BlueChat";
                link.Save();
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or IOException)
            {
            }
        }
    }

    /// <summary>Removes the app, its settings and its sign-in from this person's Windows. Chats stay on the server.</summary>
    public static void Uninstall(bool quiet)
    {
        if (!IsInstalled(WindowsIntegration.Executable)
            || (!quiet && MessageBox.Show(Texts.UninstallQuestion, "BlueChat", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes))
        {
            return;
        }

        foreach (var other in Process.GetProcessesByName("BlueChat").Where(p => p.Id != Environment.ProcessId))
        {
            using (other)
            {
                try
                {
                    if (IsInstalled(other.MainModule?.FileName))
                    {
                        other.Kill(entireProcessTree: true);
                        other.WaitForExit(5000);
                    }
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Gone meanwhile, or another person's.
                }
            }
        }

        WindowsIntegration.SetStartWithWindows(false);
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{DesktopLinks.Scheme}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        File.Delete(Shortcut);
        DesktopSettings.Delete();

        // This program runs from the folder: it goes once this program has ended.
        var data = Path.GetDirectoryName(Path.GetFullPath(Updater.AppsFolder))!;
        Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{data}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
        })?.Dispose();
    }
}

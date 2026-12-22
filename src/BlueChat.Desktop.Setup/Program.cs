using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BlueChat.Desktop.Setup;

/// <summary>
/// Installs the app for this person, where its updates go too (docs/00 D69): %LOCALAPPDATA%\BlueChat\app\{version} and current.txt.
/// The app itself keeps its Start menu entry and its line in Windows' installed apps. <c>--quiet</c>: no window, and the app is not opened.
/// </summary>
internal static class Program
{
    private const string Executable = "BlueChat.exe";

    [STAThread]
    private static int Main(string[] args)
    {
        var quiet = Array.IndexOf(args, "--quiet") >= 0;
        if (quiet)
        {
            try
            {
                Install();
                return 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return 1;
            }
        }

        Application.EnableVisualStyles();
        using var window = new Form
        {
            Text = "BlueChat", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ControlBox = false,
            StartPosition = FormStartPosition.CenterScreen, Font = new Font("Segoe UI", 10f), AutoScaleMode = AutoScaleMode.Font, ClientSize = new Size(360, 90),
            Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),
        };
        window.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Bounds = new Rectangle(20, 50, 320, 16) });
        window.Controls.Add(new Label { Text = "Installing BlueChat\u2026", AutoSize = true, Location = new Point(18, 18) });
        var result = 1;
        window.Shown += async (_, _) =>
        {
            try
            {
                var app = await Task.Run(Install);
                Process.Start(new ProcessStartInfo(app) { UseShellExecute = false })?.Dispose();
                result = 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(window, "BlueChat could not be installed.\n\n" + e.Message, "BlueChat", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            window.Close();
        };
        Application.Run(window);
        return result;
    }

    /// <summary>Unpacks this version and makes it the one that starts; returns its program.</summary>
    private static string Install()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueChat", "app");
        var target = Path.Combine(apps, version);
        var program = Path.Combine(target, Executable);
        Directory.CreateDirectory(apps);
        // Already there (perhaps open): kept as it is.
        if (!File.Exists(program))
        {
            var staging = target + ".partial";
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            using (var package = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.zip")
                ?? throw new InvalidDataException("This installer holds no app."))
            using (var zip = new ZipArchive(package, ZipArchiveMode.Read))
            {
                var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                foreach (var entry in zip.Entries)
                {
                    var path = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("This installer is damaged.");
                    }

                    if (entry.Name.Length == 0)
                    {
                        Directory.CreateDirectory(path);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var from = entry.Open();
                    using var to = File.Create(path);
                    from.CopyTo(to);
                }
            }

            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            Directory.Move(staging, target);
        }

        // An older installer never takes the place of a newer app.
        var current = Path.Combine(apps, "current.txt");
        if (!File.Exists(current) || !Version.TryParse(File.ReadAllText(current).Trim(), out var installed) || installed < Version.Parse(version))
        {
            File.WriteAllText(current, version);
        }

        return program;
    }
}

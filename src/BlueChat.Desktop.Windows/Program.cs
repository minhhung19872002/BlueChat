namespace BlueChat.Desktop.Windows;

/// <summary>
/// The Windows desktop app (spec Phase 13, docs/00 D69):
/// <c>BlueChat.exe [bluechat:link] [--background] [--server https://chat.example.com]</c>.
/// </summary>
internal static class Program
{
    /// <summary>WebView2 and Windows Forms need a single-threaded apartment.</summary>
    [STAThread]
    private static void Main(string[] arguments)
    {
        if (arguments.Contains("--uninstall"))
        {
            ApplicationConfiguration.Initialize();
            Texts.Language = DesktopSettings.Load().Language;
            Installation.Uninstall(quiet: arguments.Contains("--quiet"));
            return;
        }

        // A newer copy installed by an update starts instead of this one.
        if (Updater.RunNewestCopy(arguments))
        {
            return;
        }

        using var single = new Mutex(initiallyOwned: true, $@"Local\BlueChat.Desktop.{Environment.UserName}", out var first);
        if (!first)
        {
            // Already running: hand over the link (or just bring it to front).
            WindowsIntegration.HandToRunningCopy(arguments);
            return;
        }

        ApplicationConfiguration.Initialize();
        var settings = DesktopSettings.Load();
        Texts.Language = settings.Language;
        // --server only when no bluechat: link came with it: a link (from a page, a mail) never changes the saved server.
        var link = arguments.FirstOrDefault(a => a.StartsWith(BlueChat.Desktop.Core.DesktopLinks.Scheme + ":", StringComparison.OrdinalIgnoreCase));
        var serverArgument = link is null && Array.IndexOf(arguments, "--server") is var at && at >= 0 && at + 1 < arguments.Length ? arguments[at + 1] : null;
        var server = DesktopSettings.ParseServer(serverArgument ?? settings.ServerUrl ?? DesktopSettings.PackagedServer());
        if (server is null)
        {
            using var prompt = new ServerPrompt();
            if (prompt.ShowDialog() != DialogResult.OK || prompt.Server is null)
            {
                return;
            }

            server = prompt.Server;
        }

        if (settings.ServerUrl != server.ToString())
        {
            settings = settings with { ServerUrl = server.ToString() };
            settings.Save();
        }

        WindowsIntegration.RegisterScheme();
        Installation.Register();
        WindowsIntegration.SetStartWithWindows(settings.StartWithWindows);
        Updater.RemoveOldCopies();

        using var form = new MainForm(server, settings, arguments.Contains("--background"), link);
        using var stop = new CancellationTokenSource();
        _ = WindowsIntegration.ListenAsync(message => form.BeginInvoke(() => form.OnLaunch(message)), stop.Token);
        Application.Run(form);
        stop.Cancel();
    }
}

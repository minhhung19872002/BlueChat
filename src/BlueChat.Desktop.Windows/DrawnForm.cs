using BlueChat.Desktop.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// An empty window that a page of the server draws into itself: shared content (T-984) or the real-time text (T-845) of a call in a window
/// of its own (docs/00 D146). It never loads a page: anything but the empty one is refused, links open where they do from the other windows.
/// </summary>
internal sealed class DrawnForm : Form
{
    /// <summary>Tells every page of the app that it may open such windows; an app from before 1.11.0 does not say so.</summary>
    public const string Announcement = "window.bluechatHost = Object.freeze({ drawnWindows: true, topWindow: true });";

    /// <summary>The page's name for the small window of a call (T-1034): over every other window, without taking the keyboard, in the corner.</summary>
    private const string CallOnTop = "bc-call-top";

    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    private DrawnForm(CoreWebView2WindowFeatures wanted, Icon? icon, bool topMost, bool call)
    {
        Text = "BlueChat";
        Icon = icon;
        AlwaysOnTop = call;
        TopMost = topMost || call;
        MinimumSize = new Size(320, 240);
        StartPosition = FormStartPosition.CenterScreen;
        // Asked for in the page's units, which grow with the screen's scale.
        var scale = DeviceDpi / 96.0;
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = wanted.HasSize
            ? new Size((int)Math.Min(wanted.Width * scale, screen.Width * 0.9), (int)Math.Min(wanted.Height * scale, screen.Height * 0.9))
            : new Size(800, 600);
        if (call)
        {
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            var margin = (int)(16 * scale);
            Location = new Point(screen.Right - Width - margin, screen.Bottom - Height - margin);
        }

        Controls.Add(_web);
        Activated += (_, _) => _web.Focus();
    }

    /// <summary>Stays on top whether or not the app's windows are pinned.</summary>
    public bool AlwaysOnTop { get; }

    protected override bool ShowWithoutActivation => AlwaysOnTop;

    /// <summary>Whether the page of the server that is open in <paramref name="opener"/> asks for an empty window.</summary>
    public static bool IsAskedFor(CoreWebView2 opener, CoreWebView2NewWindowRequestedEventArgs e, Uri server) =>
        DesktopLinks.IsBlank(e.Uri) && Uri.TryCreate(opener.Source, UriKind.Absolute, out var page) && DesktopLinks.IsInside(page, server);

    /// <summary>Gives the page its window; <paramref name="opened"/> gets it before it is seen.</summary>
    public static async Task OpenAsync(CoreWebView2Environment environment, CoreWebView2NewWindowRequestedEventArgs e, Icon? icon, bool topMost,
        Action<DrawnForm> opened, Action<Uri> openLink)
    {
        e.Handled = true;
        // The page waits for its window until this is completed.
        var deferral = e.GetDeferral();
        var window = new DrawnForm(e.WindowFeatures, icon, topMost, e.Name == CallOnTop);
        try
        {
            opened(window);
            window.Show();
            await window._web.EnsureCoreWebView2Async(environment);
            var core = window._web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (_, starting) => starting.Cancel = !DesktopLinks.IsBlank(starting.Uri);
            core.PermissionRequested += (_, asked) => asked.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, link) =>
            {
                link.Handled = true;
                if (Uri.TryCreate(link.Uri, UriKind.Absolute, out var target))
                {
                    openLink(target);
                }
            };
            core.WindowCloseRequested += (_, _) => window.Close();
            core.DocumentTitleChanged += (_, _) => window.Text = string.IsNullOrWhiteSpace(core.DocumentTitle) || DesktopLinks.IsBlank(core.DocumentTitle)
                ? "BlueChat" : core.DocumentTitle;
            e.NewWindow = core;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException)
        {
            // Closed before it was ready, or the browser is going away: the page is told it has no window.
            window.Close();
        }
        finally
        {
            deferral.Complete();
        }
    }
}

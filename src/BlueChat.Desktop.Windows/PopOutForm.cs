using BlueChat.Desktop.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// A popped-out chat (T-351, T-450): one conversation in a small window of its own, as the web app opens one in a browser. It uses
/// the main window's web view profile (so it is signed in) and keeps the main window's rules: the organisation's server and its
/// sign-in only, everything else in the default browser; another page of the app goes to the main window.
/// </summary>
internal sealed class PopOutForm : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    private readonly string _opened;

    /// <summary>The page the window shows now, as path and query.</summary>
    public string Address => _web.CoreWebView2 is { } core && Uri.TryCreate(core.Source, UriKind.Absolute, out var now) && now.Scheme != "about" ? now.PathAndQuery : _opened;

    public CoreWebView2? Page => _web.CoreWebView2;

    private bool _left;
    private bool _leaving;

    /// <summary>Hides the window for good; its page still says goodbye.</summary>
    public void LeaveSight()
    {
        _leaving = true;
        Hide();
    }

    /// <summary>A call in this window: asked first, then hung up at once (BUG-236).</summary>
    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (_left || e.CloseReason != CloseReason.UserClosing || Page is not { } page)
        {
            base.OnFormClosing(e);
            return;
        }

        e.Cancel = true;
        base.OnFormClosing(e);
        if (await PageLeave.IsBusyAsync(page) && !PageLeave.Confirm(this))
        {
            return;
        }

        LeaveSight(); // at once; what it still saves may take a few seconds
        await PageLeave.SayGoodbyeAsync([page]); // a message or notes being written there are kept too (BUG-375)

        _left = true;
        Close();
    }

    public PopOutForm(CoreWebView2Environment environment, Uri target, Uri server, Uri? signIn, Icon? icon, bool topMost,
        Action<Uri> openPopOut, Action<Uri> openInMain, Action<Uri> openOutside, Action<CoreWebView2NewWindowRequestedEventArgs> openDrawn,
        Action<Form, bool> protectCapture)
    {
        _opened = target.PathAndQuery;
        Text = "BlueChat";
        Icon = icon;
        TopMost = topMost;
        MinimumSize = new Size(360, 420);
        Size = new Size(520, 760);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        // The keyboard goes to the page, not only to the window around it (T-935).
        Activated += (_, _) => _web.Focus();
        Load += async (_, _) =>
        {
            await _web.EnsureCoreWebView2Async(environment);
            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || DesktopLinks.IsInside(uri, server)
                    || (signIn is not null && DesktopLinks.IsInside(uri, signIn)) || uri.Scheme == "about")
                {
                    return;
                }

                e.Cancel = true;
                openOutside(uri);
            };
            core.PermissionRequested += (_, e) => e.State = MainForm.PermissionFor(e, server);
            // Of what a page tells the app, only this is about the window it is in: a call here, in a meeting that prevents captures (T-592,
            // BUG-368), its microphone (T-1026), and the way back to it (T-1034).
            core.WebMessageReceived += (_, e) =>
            {
                switch (MainForm.Read(e, server))
                {
                    case { Type: "captureProtection", On: { } protect }:
                        protectCapture(this, protect);
                        break;
                    case { Type: "showWindow" }:
                        WindowState = WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState;
                        Activate();
                        break;
                    case { Type: "mic", On: { } on }:
                        TaskbarMic.Show(core, on);
                        break;
                    case { Type: "micEnd" }:
                        TaskbarMic.End(core);
                        break;
                }
            };
            core.NewWindowRequested += (_, e) =>
            {
                if (DrawnForm.IsAskedFor(core, e, server))
                {
                    openDrawn(e);
                    return;
                }

                e.Handled = true;
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
                {
                    return;
                }

                if (DesktopLinks.IsPopOut(uri, server))
                {
                    openPopOut(uri);
                }
                else if (DesktopLinks.IsInside(uri, server))
                {
                    openInMain(uri);
                }
                else
                {
                    openOutside(uri);
                }
            };
            // The page closing itself (a window opened to start a chat, closed before one was started, T-454) closes the window.
            core.WindowCloseRequested += (_, _) => Close();
            // The page's title (the chat's name) names the window.
            core.DocumentTitleChanged += (_, _) => Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "BlueChat" : core.DocumentTitle;
            // The browser process is the main window's too: that one starts the app again (BUG-181).
            var recovery = new PageRecovery(_web, server, browserEnded: Close);
            core.ContentLoading += (_, _) => TaskbarMic.End(core);
            WindowSight.Tell(this, core, () => _leaving);
            FormClosed += (_, _) =>
            {
                TaskbarMic.End(core);
                recovery.Dispose();
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(DrawnForm.Announcement);
            core.Navigate(target.ToString());
            _web.Focus();
        };
    }
}

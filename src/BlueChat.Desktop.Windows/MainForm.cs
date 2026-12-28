using BlueChat.Desktop.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// The app window (docs/00 D69): the organisation's web app in WebView2, signed in through the web's own sign-in (the API
/// keeps the tokens, the web view only its session cookie). The web app talks to the host over the web view's messages
/// (<see cref="BridgeMessage"/>): notifications become Windows notifications, the unread count shows in the title and the
/// tray; the host sends the mute shortcut and links back. Closing the window keeps the app in the tray.
/// </summary>
internal sealed class MainForm : Form
{
    private const int MuteShortcutId = 1;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly NotifyIcon _tray = new();
    private readonly ToolStripMenuItem _startWithWindows = new(Texts.StartWithWindows) { CheckOnClick = true };
    private readonly ToolStripMenuItem _restart = new(Texts.Restart) { Visible = false };
    private readonly ToolStripMenuItem _keepOnTop = new(Texts.KeepOnTop) { CheckOnClick = true };
    private readonly Uri _server;
    private readonly Updater _updater;
    private DesktopSettings _settings;
    private int _unread;
    private bool _quiet;
    private readonly System.Windows.Forms.Timer _quietWatch = new() { Interval = 3000 };
    private bool _quitting;

    /// <summary>On the way out, hidden already: the pages are saying goodbye.</summary>
    private bool _leaving;
    private BridgeMessage? _ring;
    private string? _pendingPath;

    public MainForm(Uri server, DesktopSettings settings, bool background, string? link)
    {
        _server = server;
        _settings = settings;
        _updater = new Updater(server, new HttpClient { Timeout = TimeSpan.FromMinutes(10) });
        Text = "BlueChat";
        Icon = Icon.ExtractAssociatedIcon(WindowsIntegration.Executable);
        MinimumSize = new Size(480, 520);
        Size = new Size(1280, 840);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        _quietWatch.Tick += (_, _) => PostWindowsQuiet();
        // A call rings on a card of its own while this window is behind others, minimized or closed to the tray (T-945).
        Activated += (_, _) => NotificationWindow.EndRing();
        Deactivate += (_, _) => { if (_ring is not null && IsHandleCreated) BeginInvoke(ShowRing); };

        _tray.Icon = Icon;
        _tray.Text = "BlueChat";
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
        var menu = new ContextMenuStrip();
        var openItem = menu.Items.Add(Texts.Open, null, (_, _) => ShowWindow());
        _startWithWindows.Checked = settings.StartWithWindows;
        _startWithWindows.CheckedChanged += (_, _) =>
        {
            _settings = _settings with { StartWithWindows = _startWithWindows.Checked };
            _settings.Save();
            WindowsIntegration.SetStartWithWindows(_startWithWindows.Checked);
            PostStartsWithWindows();
        };
        menu.Items.Add(_startWithWindows);
        // Pin the window above other windows (T-318; Microsoft Support "What's new in Microsoft Teams", January 2026, read 2026-12-13:
        // "Pin window on top" under Settings and more), from the tray menu; remembered in desktop.json.
        _keepOnTop.Checked = settings.KeepOnTop;
        TopMost = settings.KeepOnTop;
        _keepOnTop.CheckedChanged += (_, _) => SetKeepOnTop(_keepOnTop.Checked);
        menu.Items.Add(_keepOnTop);
        var updates = menu.Items.Add(Texts.CheckUpdates, null, async (_, _) => await CheckUpdatesAsync(tell: true));
        _restart.Click += async (_, _) => { if (await LeavePageAsync()) Restart(); };
        menu.Items.Add(_restart);
        menu.Items.Add(new ToolStripSeparator());
        var quit = menu.Items.Add(Texts.Quit, null, async (_, _) => { if (await LeavePageAsync()) Quit(); });
        // In the language chosen since the app started (BUG-379).
        menu.Opening += (_, _) => (openItem.Text, _startWithWindows.Text, _keepOnTop.Text, updates.Text, _restart.Text, quit.Text) =
            (Texts.Open, Texts.StartWithWindows, Texts.KeepOnTop, Texts.CheckUpdates, Texts.Restart, Texts.Quit);
        _tray.ContextMenuStrip = menu;

        _pendingPath = link is null ? null : DesktopLinks.ToServerUri(link, server)?.PathAndQuery;
        if (background)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
        }

        Load += async (_, _) => await StartAsync(background);
    }

    private void SetKeepOnTop(bool on)
    {
        TopMost = on;
        // Popped-out chats follow the main window (T-455).
        foreach (var window in _popOuts.Concat<Form>(_drawn.Where(window => !window.AlwaysOnTop)).Where(window => !window.IsDisposed))
        {
            window.TopMost = on;
        }

        if (_keepOnTop.Checked != on)
        {
            _keepOnTop.Checked = on;
        }

        if (_settings.KeepOnTop != on)
        {
            _settings = _settings with { KeepOnTop = on };
            _settings.Save();
        }

        PostKeptOnTop();
    }

    /// <summary>Tells the page whether the window is pinned, so its menu reads "Pin" or "Unpin" (T-469).</summary>
    /// <summary>Tells the page whether the app starts with Windows, for its Settings switch (T-586).</summary>
    private void PostStartsWithWindows() =>
        _web.CoreWebView2?.PostWebMessageAsJson(new BridgeMessage("startsWithWindows", On: _startWithWindows.Checked).ToJson());

    private void PostKeptOnTop() => _web.CoreWebView2?.PostWebMessageAsJson(new BridgeMessage("keptOnTop", On: TopMost).ToJson());

    private async Task StartAsync(bool background)
    {
        if (background)
        {
            Hide();
        }

        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueChat", "WebView2");
            _environment = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(_environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(Texts.RuntimeMissing, "BlueChat", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Quit();
            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        // The window shows the organisation's server and its sign-in (BlueID) only: it has no address bar, so anything else
        // opens in the default browser instead of passing for BlueChat (security review, BUG-077).
        _signIn = await SignInOriginAsync();
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) || DesktopLinks.IsInside(target, _server)
                || (_signIn is not null && DesktopLinks.IsInside(target, _signIn)) || target.Scheme == "about")
            {
                return;
            }

            e.Cancel = true;
            OpenOutside(target);
        };
        // Links that open a new window: the server's own pages here, everything else in the default browser.
        core.NewWindowRequested += (_, e) =>
        {
            if (DrawnForm.IsAskedFor(core, e, _server))
            {
                OpenDrawn(e);
                return;
            }

            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target))
            {
                if (DesktopLinks.IsPopOut(target, _server))
                {
                    OpenPopOut(target);
                }
                else if (DesktopLinks.IsInside(target, _server))
                {
                    core.Navigate(target.ToString());
                }
                else
                {
                    OpenOutside(target);
                }
            }
        };
        // The microphone and camera for calls, and showing the screen, for the organisation's server only; nothing else.
        core.PermissionRequested += (_, e) => e.State = PermissionFor(e, _server);
        core.WebMessageReceived += (_, e) => OnWebMessage(e);
        // Ctrl+= / Ctrl+- / Ctrl+0 zoom the window (T-694); the level chosen comes back on the next start.
        _web.ZoomFactor = DesktopZoom.Restore(_settings.Zoom);
        _web.ZoomFactorChanged += (_, _) =>
        {
            var zoom = DesktopZoom.Store(_web.ZoomFactor);
            if (zoom != _settings.Zoom)
            {
                _settings = _settings with { Zoom = zoom };
                _settings.Save();
            }
        };
        // A page asking for full screen (the call's F11, T-387) gets the whole screen: no border, maximised; back as it was after.
        core.ContainsFullScreenElementChanged += (_, _) => FullScreen(core.ContainsFullScreenElement);
        // Started without a network, it neither has the page nor knows where people sign in: both are asked for again (BUG-181).
        var started = DateTime.UtcNow;
        _recovery = new PageRecovery(_web, _server,
            browserEnded: () => { if (!_quitting && DateTime.UtcNow - started > TimeSpan.FromMinutes(1)) { Restart(); } },
            beforeRetry: async () => _signIn ??= await SignInOriginAsync());
        core.ContentLoading += (_, _) => TaskbarMic.End(core); // a new document has no call yet
        WindowSight.Tell(this, core, () => _leaving);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(DrawnForm.Announcement);
        core.Navigate(new Uri(_server, _pendingPath ?? "/").ToString());
        _pendingPath = null;

        SystemEvents.SessionSwitch += OnSessionSwitch;
        if (!WindowsIntegration.TryRegisterShortcut(Handle, MuteShortcutId, _settings.MuteShortcut))
        {
            _tray.ShowBalloonTip(5000, "BlueChat", Texts.ShortcutTaken(_settings.MuteShortcut), ToolTipIcon.Warning);
        }

        _ = UpdateLoopAsync();
    }

    private CoreWebView2Environment? _environment;
    private Uri? _signIn;
    private PageRecovery? _recovery;
    private readonly List<PopOutForm> _popOuts = [];

    /// <summary>The windows with a meeting that prevents screen captures open (T-592): while there is one, every window stays out of them.</summary>
    private readonly HashSet<Form> _protecting = [];

    /// <summary>The empty windows pages draw into (T-984, T-845).</summary>
    private readonly List<DrawnForm> _drawn = [];

    private void SetCaptureProtected(Form window, bool on)
    {
        if (!(on ? _protecting.Add(window) : _protecting.Remove(window)))
        {
            return;
        }

        foreach (var each in _popOuts.Concat<Form>(_drawn).Append(this).Where(w => !w.IsDisposed))
        {
            WindowsIntegration.ExcludeFromCapture(each.Handle, _protecting.Count > 0);
        }
    }

    private void OpenDrawn(CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (_environment is null)
        {
            e.Handled = true;
            return;
        }

        _ = DrawnForm.OpenAsync(_environment, e, Icon, TopMost,
            opened: window =>
            {
                _drawn.Add(window);
                window.FormClosed += (_, _) => _drawn.Remove(window);
                WindowsIntegration.ExcludeFromCapture(window.Handle, _protecting.Count > 0);
            },
            openLink: uri =>
            {
                if (DesktopLinks.IsPopOut(uri, _server))
                {
                    OpenPopOut(uri);
                }
                else
                {
                    OpenOutside(uri);
                }
            });
    }

    /// <summary>
    /// A popped-out chat in a window of its own (T-351, T-450), as the web app opens one in a browser; the same chat again brings its
    /// window forward. It shares the main window's web view profile, so it is signed in already.
    /// </summary>
    private void OpenPopOut(Uri target)
    {
        if (_environment is null)
        {
            return;
        }

        // By what each window shows now: one opened on "New chat" has become its chat's window once that was started (BUG-169).
        if (_popOuts.Find(window => !window.IsDisposed && window.Address == target.PathAndQuery) is { } open)
        {
            open.WindowState = open.WindowState == FormWindowState.Minimized ? FormWindowState.Normal : open.WindowState;
            open.Activate();
            return;
        }

        var window = new PopOutForm(_environment, target, _server, _signIn, Icon, TopMost,
            openPopOut: OpenPopOut,
            openInMain: uri => { ShowWindow(); _web.CoreWebView2?.Navigate(uri.ToString()); },
            openOutside: OpenOutside,
            openDrawn: OpenDrawn,
            protectCapture: SetCaptureProtected);
        _popOuts.Add(window);
        window.FormClosed += (_, _) =>
        {
            _popOuts.Remove(window);
            SetCaptureProtected(window, false);
        };
        window.Show();
        WindowsIntegration.ExcludeFromCapture(window.Handle, _protecting.Count > 0);
    }

    /// <summary>Web links and mail in the default browser or mail app; nothing else is started.</summary>
    internal static void OpenOutside(Uri target)
    {
        if (target.Scheme == Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeMailto)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target.ToString()) { UseShellExecute = true })?.Dispose();
        }
    }

    /// <summary>Where the server signs people in (its /config.json names BlueID), so the window may go there.</summary>
    private async Task<Uri?> SignInOriginAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var config = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(new Uri(_server, "/config.json")));
            return config.RootElement.TryGetProperty("blueIdAuthority", out var authority) && authority.GetString() is { Length: > 0 } text
                && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null; // offline: the server's own pages still work
        }
    }

    /// <summary>What a page may use: the microphone and camera, the clipboard and notifications, for the organisation's server only.</summary>
    internal static CoreWebView2PermissionState PermissionFor(CoreWebView2PermissionRequestedEventArgs e, Uri server) =>
        Uri.TryCreate(e.Uri, UriKind.Absolute, out var origin) && DesktopLinks.IsInside(origin, server)
            && e.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera
                or CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Notifications
            ? CoreWebView2PermissionState.Allow
            : CoreWebView2PermissionState.Deny;

    private (FormBorderStyle Border, FormWindowState State)? _beforeFullScreen;

    private void FullScreen(bool on)
    {
        if (on && _beforeFullScreen is null)
        {
            _beforeFullScreen = (FormBorderStyle, WindowState);
            FormBorderStyle = FormBorderStyle.None;
            // Maximising again with no border covers the taskbar too.
            WindowState = FormWindowState.Normal;
            WindowState = FormWindowState.Maximized;
        }
        else if (!on && _beforeFullScreen is { } before)
        {
            _beforeFullScreen = null;
            FormBorderStyle = before.Border;
            WindowState = before.State;
        }
    }

    /// <summary>What a page says to the app: only the organisation's own pages speak to it.</summary>
    internal static BridgeMessage? Read(CoreWebView2WebMessageReceivedEventArgs e, Uri server)
    {
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || !DesktopLinks.IsInside(source, server))
        {
            return null;
        }

        string json;
        try
        {
            json = e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            json = e.WebMessageAsJson;
        }

        return BridgeMessage.Parse(json);
    }

    private void OnWebMessage(CoreWebView2WebMessageReceivedEventArgs e)
    {
        switch (Read(e, _server))
        {
            case { Type: "notify", Title: { } title } message:
                // Shown when the window is not in front, as the web app shows its own toast otherwise.
                // Windows' own "Do not disturb" silences it (T-909).
                if ((!ContainsFocus || WindowState == FormWindowState.Minimized || !Visible) && !WindowsQuiet.On)
                {
                    NotificationWindow.Show(message with { Title = title }, () => { ShowWindow(); Navigate(message.Path); },
                        answer => _web.CoreWebView2?.PostWebMessageAsJson(new BridgeMessage("reply", Body: answer, Chat: message.Chat).ToJson()));
                }

                break;
            case { Type: "ring", Title: not null, Call: not null, Buttons: not null } message:
                _ring = message;
                ShowRing();
                break;
            case { Type: "ringEnd" }:
                _ring = null;
                NotificationWindow.EndRing();
                break;
            // Ctrl+Shift+T in the page (T-410; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14:
            // "Pin a window on top." Ctrl+Shift+T): the same switch as the tray's "Keep window on top" (T-318).
            case { Type: "keepOnTop" }:
                SetKeepOnTop(!TopMost);
                break;
            // The page asks once it starts listening (T-469).
            case { Type: "keepOnTopState" }:
                PostKeptOnTop();
                break;
            // "Auto-start" in the web app's Settings (T-586; Microsoft Support "Change settings in Microsoft Teams", read 2026-12-15:
            // Settings > General > System, "Auto-start Teams"): the same switch as the tray's "Start with Windows".
            case { Type: "startWithWindows", On: { } on }:
                _startWithWindows.Checked = on;
                PostStartsWithWindows();
                break;
            case { Type: "startWithWindowsState" }:
                PostStartsWithWindows();
                break;
            // Whether Windows' "Do not disturb" is on (T-909): asked once, then told at each change.
            case { Type: "windowsQuietState" }:
                PostWindowsQuiet(always: true);
                _quietWatch.Start();
                break;
            // A meeting that prevents screen captures (T-592; Microsoft Support "Prevent screen captures in Microsoft Teams meetings", read
            // 2026-12-15: "Screenshots show a black rectangle around the meeting window, including popouts"): on while the page is in it.
            case { Type: "captureProtection", On: { } protect }:
                SetCaptureProtected(this, protect);
                break;
            // "Back" in the small window of a call (T-1034).
            case { Type: "showWindow" }:
                ShowWindow();
                break;
            // The microphone of a call here, for the taskbar (T-1026).
            case { Type: "mic", On: { } on } when _web.CoreWebView2 is { } page:
                TaskbarMic.Show(page, on);
                break;
            case { Type: "micEnd" }:
                TaskbarMic.End(_web.CoreWebView2);
                break;
            // The web app's language, for the app's own words from the next start (tray menu, messages).
            case { Type: "language", Language: "en" or "vi" } message when message.Language != _settings.Language:
                _settings = _settings with { Language = message.Language };
                Texts.Language = message.Language;
                _settings.Save();
                break;
            // Settings > "Position on the screen" and banner size (T-903), as the web app's own banners.
            case { Type: "banners" } message:
                NotificationWindow.Place(message.Corner, compact: message.On == true);
                break;
            case { Type: "badge", Count: { } count }:
                Text = count > 0 ? $"({count}) BlueChat" : "BlueChat";
                _tray.Text = Text;
                _unread = count;
                TaskbarBadge.Set(Handle, count);
                break;
        }
    }

    /// <summary>A <c>bluechat:</c> link or "show" from a later start.</summary>
    public void OnLaunch(string message)
    {
        ShowWindow();
        if (DesktopLinks.ToServerUri(message, _server) is { } target)
        {
            Navigate(target.PathAndQuery);
        }
    }

    private void Navigate(string? path)
    {
        if (path is null)
        {
            return;
        }

        if (_web.CoreWebView2 is null)
        {
            _pendingPath = path;
            return;
        }

        // The web app moves within itself (no reload of the call or the composer).
        _web.CoreWebView2.PostWebMessageAsJson(new BridgeMessage("navigate", Path: path).ToJson());
    }

    /// <summary>Also in Windows' "Do not disturb": a call still rings then (T-909), and a ring nobody can answer is worse than none.</summary>
    private void ShowRing()
    {
        if (_ring is not { } ring || (ContainsFocus && WindowState != FormWindowState.Minimized && Visible))
        {
            return;
        }

        NotificationWindow.Ring(ring, ShowWindow, answer =>
        {
            _ring = null;
            if (answer != "decline")
            {
                ShowWindow();
            }

            _web.CoreWebView2?.PostWebMessageAsJson(new BridgeMessage("ringAnswer", Body: answer, Call: ring.Call).ToJson());
        }, words =>
        {
            // Declined with a message (T-1036): the page declines and writes it in the call's chat; the window stays where it is.
            _ring = null;
            _web.CoreWebView2?.PostWebMessageAsJson(new BridgeMessage("ringReply", Body: words, Call: ring.Call).ToJson());
        });
    }

    private void ShowWindow()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
    }

    /// <summary>Tells the page whether Windows is in "Do not disturb", so its sounds keep quiet too (T-909).</summary>
    private void PostWindowsQuiet(bool always = false)
    {
        var on = WindowsQuiet.On;
        if (always || on != _quiet)
        {
            _quiet = on;
            _web.CoreWebView2?.PostWebMessageAsJson(new BridgeMessage("windowsQuiet", On: on).ToJson());
        }
    }

    /// <summary>
    /// Windows locked (T-681): the page hears <c>screenLocked</c> and, when the person chose so in Settings, a call turns their camera
    /// and microphone off. SystemEvents raises this on its own thread; the web view is the window's.
    /// </summary>
    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock && IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(() => _web.CoreWebView2?.PostWebMessageAsJson(new BridgeMessage("screenLocked").ToJson()));
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WindowsIntegration.HotkeyMessage && m.WParam == MuteShortcutId)
        {
            // The window with the call, which may be a popped-out one (T-1026).
            (TaskbarMic.Page ?? _web.CoreWebView2)?.PostWebMessageAsJson(new BridgeMessage("toggleMute").ToJson());
        }

        if (m.Msg == TaskbarBadge.ButtonCreated)
        {
            TaskbarBadge.Set(Handle, _unread);
        }

        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason == CloseReason.UserClosing)
        {
            // Closing keeps the app (and its notifications) in the tray.
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(3000, "BlueChat", Texts.StillRunning, ToolTipIcon.None);
            return;
        }

        TaskbarMic.End(TaskbarMic.Page);
        WindowsIntegration.UnregisterShortcut(Handle, MuteShortcutId);
        _tray.Visible = false;
        base.OnFormClosing(e);
    }

    /// <summary>Before the app goes away, every window's page is asked (<see cref="PageLeave"/>). False: stay.</summary>
    private async Task<bool> LeavePageAsync()
    {
        var pages = _popOuts.Where(w => !w.IsDisposed).Select(w => w.Page).Append(_web.CoreWebView2).OfType<CoreWebView2>().ToList();
        foreach (var page in pages)
        {
            // One question for the whole app, whichever window has the call.
            if (await PageLeave.IsBusyAsync(page))
            {
                if (!PageLeave.Confirm(this))
                {
                    return false;
                }

                break;
            }
        }

        // Gone from the screen at once: what the pages still save may take the server a few seconds (BUG-375).
        foreach (var window in _popOuts.Where(w => !w.IsDisposed))
        {
            window.LeaveSight();
        }

        _leaving = true;
        Hide();
        await PageLeave.SayGoodbyeAsync(pages);
        return true;
    }

    private void Quit()
    {
        _quitting = true;
        Close();
        Application.Exit();
    }

    private void Restart()
    {
        if (Updater.RunNewestCopy([]))
        {
            Quit();
        }
    }

    private async Task UpdateLoopAsync()
    {
        while (!_quitting)
        {
            await CheckUpdatesAsync(tell: false);
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    private async Task CheckUpdatesAsync(bool tell)
    {
        try
        {
            if (await _updater.CheckAsync(CancellationToken.None) is { } version)
            {
                _restart.Visible = true;
                _tray.ShowBalloonTip(8000, "BlueChat", Texts.UpdateReady(version), ToolTipIcon.Info);
            }
            else if (tell)
            {
                _tray.ShowBalloonTip(4000, "BlueChat", Texts.UpToDate, ToolTipIcon.None);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Offline or a broken download: try again later; nothing was installed.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // A static event: left subscribed, it would keep the form alive.
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _quietWatch.Dispose();
            _tray.Dispose();
            _web.Dispose();
        }

        base.Dispose(disposing);
    }
}

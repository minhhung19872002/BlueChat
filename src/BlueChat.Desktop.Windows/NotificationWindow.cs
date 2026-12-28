using System.Runtime.InteropServices;
using BlueChat.Desktop.Core;
using Microsoft.Win32;

namespace BlueChat.Desktop.Windows;

/// <summary>
/// The app's own notifications (T-902), at the corner of the main screen the person chose (bottom right at first): who wrote and what, a click opens it, and a chat message
/// can be answered in place. They never take the focus from what the person is doing, and go after a few seconds unless the pointer is
/// on them or an answer is being written. At most three show at once.
/// </summary>
internal sealed class NotificationWindow : Form
{
    private const int Most = 3;
    private static readonly TimeSpan Stay = TimeSpan.FromSeconds(8);
    private static readonly List<NotificationWindow> Open = [];

    private static string _corner = "bottomRight";
    private static bool _compact;

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private readonly TextBox? _answer;
    private readonly string? _chat;
    private readonly string? _call;
    private DateTime _until = DateTime.UtcNow + Stay;

    /// <summary>A call rings until the page says it ended; this only clears a card whose page went away.</summary>
    private static readonly TimeSpan LongestRing = TimeSpan.FromMinutes(2);

    /// <summary>Shows a notification, unless Windows says the person is presenting, in a full-screen app or away.</summary>
    public static void Show(BridgeMessage message, Action open, Action<string> reply)
    {
        if (SHQueryUserNotificationState(out var state) == 0 && state is not (AcceptsNotifications or WindowsStoreApp))
        {
            return;
        }

        // A newer message of the same chat takes the place of the older one, unless an answer is being written there.
        foreach (var old in Open.Where(w => message.Chat is not null && w._chat == message.Chat && !w.Writing).ToList())
        {
            old.Close();
        }

        while (Open.Count >= Most && Open.Find(w => !w.Writing && w._call is null) is { } oldest)
        {
            oldest.Close();
        }

        var window = new NotificationWindow(message, open, reply);
        Open.Add(window);
        Arrange();
        window.Show();
    }

    /// <summary>An incoming call while the window is not in front (T-945): stays until answered, declined or over.</summary>
    public static void Ring(BridgeMessage message, Action open, Action<string> answer, Action<string> say)
    {
        if (Open.Exists(w => w._call == message.Call) || SHQueryUserNotificationState(out var state) == 0 && state is not (AcceptsNotifications or WindowsStoreApp))
        {
            return;
        }

        EndRing();
        var window = new NotificationWindow(message, open, answer, say);
        Open.Add(window);
        Arrange();
        window.Show();
    }

    public static void EndRing()
    {
        foreach (var window in Open.Where(w => w._call is not null).ToList())
        {
            window.Close();
        }
    }

    /// <summary>Where notifications show and how big they are, for the ones open now too (the size from the next one).</summary>
    public static void Place(string? corner, bool compact)
    {
        _corner = corner is "topRight" or "bottomLeft" or "topLeft" ? corner : "bottomRight";
        _compact = compact;
        Arrange();
    }

    private bool Writing => _answer is { TextLength: > 0 } || (_answer?.Focused ?? false);

    private NotificationWindow(BridgeMessage message, Action open, Action<string> reply, Action<string>? say = null)
    {
        _chat = message.Chat;
        _call = message.Buttons is null ? null : message.Call;
        if (_call is not null)
        {
            _until = DateTime.UtcNow + LongestRing;
        }

        var dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        var (back, text, soft) = SystemInformation.HighContrast ? (SystemColors.Window, SystemColors.WindowText, SystemColors.WindowText)
            : dark ? (Color.FromArgb(32, 36, 44), Color.White, Color.FromArgb(200, 206, 216)) : (Color.White, Color.FromArgb(24, 28, 36), Color.FromArgb(75, 83, 97));
        int Px(int value) => value * DeviceDpi / 96;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = back;
        ForeColor = text;
        Font = new Font("Segoe UI", 9.5f);
        Text = AccessibleName = message.Title;
        // Compact shows one line of the text instead of two.
        var lines = _call is not null && string.IsNullOrEmpty(message.Body) ? 0 : _compact && _call is null ? 24 : 50;
        var replies = _call is not null && say is not null ? message.Replies : null;
        ClientSize = new Size(Px(360), Px((message.Chat is null && _call is null ? 42 : replies is null ? 82 : 120) + lines));
        Padding = new Padding(Px(14), Px(10), Px(10), Px(10));

        var close = new Button { Text = "\u00d7", AccessibleName = Texts.Close, FlatStyle = FlatStyle.Flat, Size = new Size(Px(26), Px(26)), Location = new Point(ClientSize.Width - Px(32), Px(6)), TabStop = false };
        close.FlatAppearance.BorderSize = 0;
        close.Click += (_, _) => Close();
        var title = new Label { Text = message.Title, Font = new Font(Font, FontStyle.Bold), AutoEllipsis = true, UseMnemonic = false,
            Bounds = new Rectangle(Px(14), Px(10), ClientSize.Width - Px(52), Px(20)) };
        var body = new Label { Text = message.Body, ForeColor = soft, AutoEllipsis = true, UseMnemonic = false,
            Bounds = new Rectangle(Px(14), Px(32), ClientSize.Width - Px(28), Px(Math.Max(0, lines - 4))) };
        Controls.AddRange([close, title, body]);
        foreach (Control part in new Control[] { this, title, body })
        {
            part.Cursor = Cursors.Hand;
            part.Click += (_, _) => { Close(); open(); };
        }

        if (message.Chat is not null)
        {
            var send = new Button { Text = Texts.Send, FlatStyle = FlatStyle.System, Enabled = false, Cursor = Cursors.Default,
                Bounds = new Rectangle(ClientSize.Width - Px(84), Px(42 + lines), Px(70), Px(28)) };
            _answer = new TextBox { PlaceholderText = Texts.Reply, AccessibleName = Texts.Reply, MaxLength = BridgeMessage.MaxReply, Cursor = Cursors.IBeam,
                Bounds = new Rectangle(Px(14), Px(44 + lines), ClientSize.Width - Px(106), Px(26)) };
            _answer.TextChanged += (_, _) => send.Enabled = _answer.Text.Trim().Length > 0;
            send.Click += (_, _) =>
            {
                var words = _answer.Text.Trim();
                Close();
                reply(words);
            };
            AcceptButton = send;
            Controls.AddRange([_answer, send]);
        }

        if (_call is not null)
        {
            var labels = message.Buttons!;
            var width = (ClientSize.Width - Px(28) - Px(8) * (labels.Count - 1)) / labels.Count;
            // Answering first, declining last, as in the page.
            for (var i = 0; i < labels.Count; i++)
            {
                var answer = BridgeMessage.RingAnswers[labels.Count - 1 - i];
                var button = new Button { Text = labels[labels.Count - 1 - i], AutoEllipsis = true, UseMnemonic = false, Cursor = Cursors.Hand, TabIndex = i,
                    Bounds = new Rectangle(Px(14) + i * (width + Px(8)), Px(42 + lines), width, Px(30)) };
                if (!SystemInformation.HighContrast)
                {
                    button.FlatStyle = FlatStyle.Flat;
                    button.FlatAppearance.BorderSize = 0;
                    button.ForeColor = Color.White;
                    button.BackColor = answer == "decline" ? Color.FromArgb(180, 35, 48) : Color.FromArgb(24, 112, 62);
                }

                button.Click += (_, _) =>
                {
                    Close();
                    reply(answer);
                };
                Controls.Add(button);
            }

            // "Decline with a message" (T-1036): ready-made words from the button's menu, or one's own.
            if (replies is not null)
            {
                void Say(string words)
                {
                    Close();
                    say!(words);
                }

                var menu = new ContextMenuStrip();
                foreach (var words in replies.Skip(1))
                {
                    menu.Items.Add(new ToolStripMenuItem(words.Replace("&", "&&", StringComparison.Ordinal), null, (_, _) => Say(words)));
                }

                Disposed += (_, _) => menu.Dispose();
                var ready = new Button { Text = replies[0] + " \u25be", AccessibleName = replies[0], AutoEllipsis = true, UseMnemonic = false, FlatStyle = FlatStyle.System,
                    TabIndex = labels.Count, Cursor = Cursors.Default, Bounds = new Rectangle(Px(14), Px(80 + lines), Px(98), Px(28)) };
                ready.Click += (_, _) => menu.Show(ready, new Point(0, ready.Height));
                var send = new Button { Text = Texts.Send, FlatStyle = FlatStyle.System, Enabled = false, TabIndex = labels.Count + 2, Cursor = Cursors.Default,
                    Bounds = new Rectangle(ClientSize.Width - Px(84), Px(80 + lines), Px(70), Px(28)) };
                _answer = new TextBox { PlaceholderText = replies[0], AccessibleName = replies[0], MaxLength = BridgeMessage.MaxReply, TabIndex = labels.Count + 1, Cursor = Cursors.IBeam,
                    Bounds = new Rectangle(Px(120), Px(82 + lines), ClientSize.Width - Px(212), Px(26)) };
                _answer.TextChanged += (_, _) => send.Enabled = _answer.Text.Trim().Length > 0;
                send.Click += (_, _) => Say(_answer.Text.Trim());
                AcceptButton = send;
                Controls.AddRange([ready, _answer, send]);
            }
        }

        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        _timer.Tick += (_, _) =>
        {
            if (_call is null && (Writing || Bounds.Contains(Cursor.Position)))
            {
                _until = DateTime.UtcNow + Stay;
            }
            else if (DateTime.UtcNow >= _until)
            {
                Close();
            }
        };
        _timer.Start();
    }

    /// <summary>The person keeps typing where they were.</summary>
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x8 | 0x80; // WS_EX_TOPMOST | WS_EX_TOOLWINDOW: above other windows, not in Alt+Tab
            parameters.ClassStyle |= 0x20000; // CS_DROPSHADOW
            return parameters;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Dispose();
        Open.Remove(this);
        Arrange();
        base.OnFormClosed(e);
    }

    /// <summary>The newest nearest the corner, the older ones next to it.</summary>
    private static void Arrange()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? SystemInformation.WorkingArea;
        var top = _corner.StartsWith("top", StringComparison.Ordinal);
        var left = _corner.EndsWith("Left", StringComparison.Ordinal);
        var edge = top ? area.Top : area.Bottom;
        foreach (var window in Enumerable.Reverse(Open))
        {
            var gap = 12 * window.DeviceDpi / 96;
            var y = top ? edge + gap : edge - gap - window.Height;
            window.Location = new Point(left ? area.Left + gap : area.Right - window.Width - gap, y);
            edge = top ? y + window.Height : y;
        }
    }

    // QUERY_USER_NOTIFICATION_STATE
    private const int AcceptsNotifications = 5;
    private const int WindowsStoreApp = 7;

    [DllImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHQueryUserNotificationState(out int state);
}

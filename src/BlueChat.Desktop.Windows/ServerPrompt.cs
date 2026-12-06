namespace BlueChat.Desktop.Windows;

/// <summary>First start: which organisation's BlueChat to open.</summary>
internal sealed class ServerPrompt : Form
{
    private readonly TextBox _address = new() { Dock = DockStyle.Top, PlaceholderText = "https://" };
    private readonly Label _error = new() { Dock = DockStyle.Top, ForeColor = SystemColors.GrayText, AutoSize = true };

    public ServerPrompt()
    {
        Text = Texts.ServerTitle;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(460, 150);
        Padding = new Padding(16);
        var ok = new Button { Text = Texts.Ok, DialogResult = DialogResult.None, Anchor = AnchorStyles.Right | AnchorStyles.Bottom, AutoSize = true };
        var cancel = new Button { Text = Texts.Cancel, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right | AnchorStyles.Bottom, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        Controls.Add(_error);
        Controls.Add(_address);
        Controls.Add(new Label { Text = Texts.ServerPrompt, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) });
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            Server = DesktopSettings.ParseServer(_address.Text);
            if (Server is null)
            {
                _error.Text = Texts.ServerInvalid;
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        };
    }

    public Uri? Server { get; private set; }
}

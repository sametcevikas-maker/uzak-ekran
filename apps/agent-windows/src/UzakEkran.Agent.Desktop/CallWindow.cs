namespace UzakEkran.Agent.Desktop;

/// <summary>The small window in the corner while somebody calls. It never takes the keyboard from another program.</summary>
internal sealed class CallWindow : Form
{
    private readonly Label _name = Line(13, FontStyle.Bold, Look.Night.Text);
    private readonly Label _detail = Line(10, FontStyle.Regular, Look.Night.Quiet);
    private readonly TableLayoutPanel _buttons = new() { Dock = DockStyle.Fill, RowCount = 1, Margin = Padding.Empty };

    public event Action? Refused;
    /// <summary>Answered, with the camera or without.</summary>
    public event Action<bool>? Answered;

    public CallWindow(Icon icon)
    {
        Text = "Gelen arama";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(380, 150);
        BackColor = Look.Night.Edge;
        Padding = new Padding(1);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Look.Night.Back, ColumnCount = 1, Padding = new Padding(12, 14, 12, 10) };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(_name, 0, 0);
        body.Controls.Add(_detail, 0, 1);
        body.Controls.Add(_buttons, 0, 2);
        Controls.Add(body);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW: not in Alt+Tab */;
            return p;
        }
    }

    public void ShowCall(IncomingCall call)
    {
        _name.Text = call.Name;
        _detail.Text = call.Detail;
        foreach (var old in _buttons.Controls.Cast<Control>().ToArray()) old.Dispose();
        _buttons.ColumnStyles.Clear();
        Add("Reddet", Look.Red, () => Refused?.Invoke());
        Add(call.Listen ? "Dinle" : "Sesli yanıtla", Look.Green, () => Answered?.Invoke(false));
        if (!call.Listen) Add("Görüntülü", Look.Green, () => Answered?.Invoke(true));
        _buttons.ColumnCount = _buttons.ColumnStyles.Count;
        ActiveControl = null;

        // On the screen that is being used, above the clock.
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        Show();
        Look.RoundCorners(this);
    }

    private void Add(string text, Color colour, Action act)
    {
        var button = Look.Button(text, colour);
        button.AutoSize = false;
        button.Dock = DockStyle.Fill;
        button.Padding = Padding.Empty;
        button.TabStop = false; // the keyboard stays with the other program, so no button looks chosen
        button.Click += (_, _) => act();
        _buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _buttons.Controls.Add(button, _buttons.ColumnStyles.Count - 1, 0);
    }

    private static Label Line(float size, FontStyle style, Color colour) => new()
    {
        AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, ForeColor = colour, Font = Look.Font(size, style),
        TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
    };
}

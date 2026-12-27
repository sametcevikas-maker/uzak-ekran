namespace UzakEkran.Agent.Desktop;

/// <summary>The main window: the panel, or a message in its place.</summary>
internal sealed class PanelWindow : Form
{
    private readonly TableLayoutPanel _cover = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
    private readonly Label _headline = new() { AutoSize = true, Anchor = AnchorStyles.None, Font = Look.Font(15, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _detail = new() { AutoSize = true, Anchor = AnchorStyles.None, Font = Look.Font(10), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(20, 8, 20, 12) };
    private readonly FlowLayoutPanel _buttons = new() { AutoSize = true, Anchor = AnchorStyles.None, WrapContents = false };
    private Control? _page;
    private Look _look = Look.Night;
    private (FormBorderStyle Border, FormWindowState State, Rectangle Bounds)? _beforeFullScreen;

    public PanelWindow(Icon icon)
    {
        Text = "Uzak Ekran";
        Icon = icon;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        MinimumSize = new Size(480, 400);
        ClientSize = new Size(1280, 800);
        StartPosition = FormStartPosition.CenterScreen;
        _cover.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        for (var i = 0; i < 3; i++) _cover.RowStyles.Add(new RowStyle());
        _cover.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        _cover.Controls.Add(_headline, 0, 1);
        _cover.Controls.Add(_detail, 0, 2);
        _cover.Controls.Add(_buttons, 0, 3);
        Controls.Add(_cover);
    }

    /// <summary>The window is in front and somebody can see the page.</summary>
    public bool InFront => Visible && WindowState != FormWindowState.Minimized && ActiveForm == this;

    public void Dress(Look look)
    {
        _look = look;
        BackColor = _cover.BackColor = look.Back;
        _headline.ForeColor = look.Text;
        _detail.ForeColor = look.Quiet;
        Look.TitleBar(this, look.Dark);
    }

    /// <summary>Puts another browser into the window, in place of the last one.</summary>
    public void SetPage(Control page)
    {
        _page = page;
        page.Visible = false;
        Controls.Add(page);
        _ = page.Handle; // the browser can start before the window is ever shown
    }

    /// <summary>Shows the page as soon as the window is seen. Until then it counts as hidden, to itself too.</summary>
    public void ShowPage()
    {
        _cover.Visible = false;
        ShowPageIfSeen();
    }

    public void ShowMessage(string headline, string detail, params (string Text, Action Do)[] actions)
    {
        _headline.Text = headline;
        _detail.Text = detail;
        foreach (var old in _buttons.Controls.Cast<Control>().ToArray()) old.Dispose();
        foreach (var (text, act) in actions)
        {
            var first = _buttons.Controls.Count == 0;
            var button = Look.Button(text, first ? Look.Blue : _look.Edge, first ? null : _look.Text);
            button.Click += (_, _) => act();
            _buttons.Controls.Add(button);
        }
        _cover.Visible = true;
        ShowPageIfSeen();
    }

    private void ShowPageIfSeen()
    {
        if (_page is not { IsDisposed: false }) return;
        var seen = Visible && !_cover.Visible && WindowState != FormWindowState.Minimized;
        if (seen == _page.Visible) return;
        _page.Visible = seen;
        if (seen) ActiveControl = _page; // the keyboard goes back to the page
    }

    /// <summary>
    /// The browser learns that nobody sees the page from its own control only. That control has to
    /// go first: once the window is hidden, it no longer notices anything.
    /// </summary>
    protected override void SetVisibleCore(bool value)
    {
        if (!value && _page is { IsDisposed: false }) _page.Visible = false;
        base.SetVisibleCore(value);
        ShowPageIfSeen();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ShowPageIfSeen();
    }

    /// <summary>Opens the window, wherever it is, in front of everything.</summary>
    public void BringUp()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    public void SetFullScreen(bool on)
    {
        if (on == _beforeFullScreen.HasValue) return;
        if (on)
        {
            _beforeFullScreen = (FormBorderStyle, WindowState, WindowState == FormWindowState.Normal ? Bounds : RestoreBounds);
            var screen = Screen.FromControl(this).Bounds;
            WindowState = FormWindowState.Normal; // a maximised window would leave the taskbar free
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen;
        }
        else
        {
            var (border, state, bounds) = _beforeFullScreen!.Value;
            _beforeFullScreen = null;
            FormBorderStyle = border;
            Bounds = bounds;
            WindowState = state;
        }
    }

    public void Remember(DesktopSettings settings)
    {
        if (_beforeFullScreen.HasValue) return;
        settings.Maximized = WindowState == FormWindowState.Maximized;
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (b.Width > 0) settings.Bounds = [b.X, b.Y, b.Width, b.Height];
    }

    /// <summary>Puts the window where it was, unless that screen is gone.</summary>
    public void Restore(DesktopSettings settings)
    {
        if (settings.Bounds is [var x, var y, var width, var height] && width >= MinimumSize.Width && height >= MinimumSize.Height)
        {
            var title = new Rectangle(x, y, width, 40);
            if (Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, title) is { Width: >= 100, Height: >= 20 }))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(x, y, width, height);
            }
        }
        if (settings.Maximized) WindowState = FormWindowState.Maximized;
    }
}

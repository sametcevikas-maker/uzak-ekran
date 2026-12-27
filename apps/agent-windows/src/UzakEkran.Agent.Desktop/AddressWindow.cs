namespace UzakEkran.Agent.Desktop;

/// <summary>Asks for the panel's address, and takes only one that has a panel.</summary>
internal sealed class AddressWindow : Form
{
    private readonly PanelFinder _finder;
    private readonly TextBox _address = new() { Font = Look.Font(11), Dock = DockStyle.Top };
    private readonly Label _problem = new() { AutoSize = true, MaximumSize = new Size(430, 0), Font = Look.Font(9), ForeColor = Color.FromArgb(248, 113, 113) };
    private readonly Button _open = Look.Button("Aç", Look.Blue);

    public Uri? Panel { get; private set; }

    public AddressWindow(Icon icon, PanelFinder finder, string address, Look look)
    {
        _finder = finder;
        Text = "Uzak Ekran";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = look.Back;
        ForeColor = look.Text;

        _address.Text = address;
        _address.BackColor = look.Edge;
        _address.ForeColor = look.Text;
        _address.BorderStyle = BorderStyle.FixedSingle;
        _open.Click += async (_, _) => await TryAsync();
        AcceptButton = _open;

        var cancel = Look.Button("Vazgeç", look.Edge, look.Text);
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange([_open, cancel]);
        var body = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(20) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 440));
        body.Controls.Add(new Label { Text = "Panelin adresi", AutoSize = true, Font = Look.Font(13, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) });
        body.Controls.Add(new Label { Text = "Paneli tarayıcıda açarken yazdığınız adres. Bir kez sorulur.", AutoSize = true, MaximumSize = new Size(430, 0), Font = Look.Font(9), ForeColor = look.Quiet, Margin = new Padding(0, 0, 0, 10) });
        body.Controls.Add(_address);
        body.Controls.Add(_problem);
        body.Controls.Add(buttons);
        Controls.Add(body);
        Shown += (_, _) => Activate();
        Look.TitleBar(this, look.Dark);
    }

    private async Task TryAsync()
    {
        _problem.Text = "";
        var candidates = PanelAddress.Candidates(_address.Text);
        if (candidates.Count == 0)
        {
            _problem.Text = "Bu bir adres değil. Örnek: https://bilgisayar.ornek.ts.net";
            return;
        }
        _open.Enabled = false;
        _open.Text = "Aranıyor…";
        var found = await _finder.FindAsync(candidates);
        if (IsDisposed) return;
        _open.Enabled = true;
        _open.Text = "Aç";
        if (found is null)
        {
            _problem.Text = "Bu adreste Uzak Ekran paneli bulunamadı. Adresi ve ağ bağlantısını (Tailscale) kontrol edin.";
            return;
        }
        Panel = found;
        DialogResult = DialogResult.OK;
    }
}

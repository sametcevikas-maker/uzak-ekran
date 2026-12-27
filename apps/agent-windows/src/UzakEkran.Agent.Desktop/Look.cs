using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace UzakEkran.Agent.Desktop;

/// <summary>The panel's colours (apps/panel/src/app/globals.css) for the parts that are not a page.</summary>
internal sealed record Look(Color Back, Color Text, Color Quiet, Color Edge, bool Dark)
{
    public static readonly Look Night = new(Color.FromArgb(2, 8, 23), Color.FromArgb(248, 250, 252), Color.FromArgb(148, 163, 184), Color.FromArgb(30, 41, 59), true);
    public static readonly Look Day = new(Color.White, Color.FromArgb(2, 8, 23), Color.FromArgb(100, 116, 139), Color.FromArgb(226, 232, 240), false);

    public static readonly Color Blue = Color.FromArgb(37, 99, 235);
    public static readonly Color Green = Color.FromArgb(21, 128, 61);
    public static readonly Color Red = Color.FromArgb(220, 38, 38);

    public static Look Of(bool dark) => dark ? Night : Day;

    public static Font Font(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style);

    /// <summary>A flat button in one colour.</summary>
    public static Button Button(string text, Color back, Color? fore = null)
    {
        var button = new Button { Text = text, BackColor = back, ForeColor = fore ?? Color.White, FlatStyle = FlatStyle.Flat, Font = Font(10), Cursor = Cursors.Hand, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 5, 10, 5), Margin = new Padding(4), UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.2f);
        return button;
    }

    /// <summary>A dark title bar for a dark window (Windows 10 2004 and later; others ignore it).</summary>
    public static void TitleBar(Form form, bool dark)
    {
        var on = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    /// <summary>Rounded corners on Windows 11 for a window without a frame.</summary>
    public static void RoundCorners(Form form)
    {
        var round = 2; // DWMWCP_ROUND
        _ = DwmSetWindowAttribute(form.Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
    }

    public static Icon AppIcon()
    {
        using var file = typeof(Look).Assembly.GetManifestResourceStream("uzak-ekran.ico")!;
        return new Icon(file);
    }

    /// <summary>The icon beside the clock, with a red dot while something is unread.</summary>
    public static Icon TrayIcon(Icon app, bool dot)
    {
        var size = SystemInformation.SmallIconSize;
        using var small = new Icon(app, size);
        if (!dot) return new Icon(small, size);
        using var picture = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(picture))
        {
            g.DrawIcon(small, new Rectangle(Point.Empty, size));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var d = size.Width * 9 / 16;
            using var red = new SolidBrush(Color.FromArgb(239, 68, 68));
            g.FillEllipse(red, size.Width - d, 0, d - 1, d - 1);
        }
        var handle = picture.GetHicon();
        try
        {
            using var made = Icon.FromHandle(handle);
            return (Icon)made.Clone(); // a copy that owns its handle
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}

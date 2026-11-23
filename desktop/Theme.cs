using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(21, 19, 30);
    public static readonly Color Panel = Color.FromArgb(30, 26, 41);
    public static readonly Color Raised = Color.FromArgb(41, 34, 52);
    public static readonly Color Border = Color.FromArgb(64, 52, 72);
    public static readonly Color Ink = Color.FromArgb(255, 241, 227);
    public static readonly Color Muted = Color.FromArgb(201, 186, 206);
    public static readonly Color Amber = Color.FromArgb(255, 186, 103);
    public static readonly Color Violet = Color.FromArgb(201, 175, 234);
    public static readonly Color Selection = Color.FromArgb(66, 44, 64);
    public static readonly Color Error = Color.FromArgb(255, 173, 182);
    public static readonly Color Complete = Color.FromArgb(158, 220, 177);
    public static readonly Color AmberInk = Color.FromArgb(40, 24, 14);
    public static readonly Font Body = new Font("Segoe UI", 10f);
    public static readonly Font Small = new Font("Segoe UI", 9f);
    public static readonly Font Bold = new Font("Segoe UI", 10f, FontStyle.Bold);
    public static readonly Font Section = new Font("Segoe UI", 12f, FontStyle.Bold);
    public static readonly Font Metric = new Font("Segoe UI", 22f, FontStyle.Bold);
    public static readonly Font Title = new Font("Segoe UI", 21f, FontStyle.Bold);

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    public static readonly bool Motion = ReadMotion();
    private static bool ReadMotion()
    {
        int enabled;
        return SystemParametersInfo(0x1042, 0, out enabled, 0) && enabled != 0;
    }

    public static Color Mix(Color a, Color b, double weight)
    {
        return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * weight),
            (int)Math.Round(a.G + (b.G - a.G) * weight), (int)Math.Round(a.B + (b.B - a.B) * weight));
    }

    public static GraphicsPath Rounded(Rectangle rectangle, int radius)
    {
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(rectangle.Width, rectangle.Height)));
        var path = new GraphicsPath();
        path.AddArc(rectangle.Left, rectangle.Top, d, d, 180, 90);
        path.AddArc(rectangle.Right - d, rectangle.Top, d, d, 270, 90);
        path.AddArc(rectangle.Right - d, rectangle.Bottom - d, d, d, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Label Label(string text, Font font, Color color)
    {
        return new Label { Text = text, Font = font, ForeColor = color, AutoSize = true, Margin = Padding.Empty };
    }

    public static Color Status(string state)
    {
        return state == "Completed" ? Complete : state == "Failed" ? Error
             : state == "Downloading" || state == "Paused" || state == "Pausing" ? Amber : Muted;
    }

    public static string Size(double number)
    {
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
        int unit = 0;
        while (number >= 1024 && unit < units.Length - 1) { number /= 1024; unit++; }
        return number.ToString(unit == 0 ? "0" : "0.0", CultureInfo.CurrentCulture) + " " + units[unit];
    }

    public static string Elapsed(double? seconds)
    {
        if (!seconds.HasValue) return "—";
        if (seconds.Value < 0.1) return "<0.1 s";
        if (seconds.Value < 60) return seconds.Value.ToString("0.0") + " s";
        var elapsed = TimeSpan.FromSeconds(seconds.Value);
        return elapsed.TotalHours >= 1 ? (int)elapsed.TotalHours + " h " + elapsed.Minutes.ToString("00") + " m"
            : elapsed.Minutes + " m " + elapsed.Seconds.ToString("00") + " s";
    }

    public static DateTime LocalDate(double stamp)
    {
        return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(stamp).ToLocalTime();
    }
}

internal sealed class DockButton : Button
{
    private readonly bool primary;
    private readonly bool specular;
    private int mouseX = -1;
    public bool Selected { get; set; }

    public DockButton(string text, bool primary = false, bool specular = false)
    {
        this.primary = primary;
        this.specular = specular;
        Text = text; Font = Theme.Bold; AutoSize = true;
        ForeColor = primary ? Theme.AmberInk : Theme.Ink;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        Padding = new Padding(10, 4, 10, 4); MinimumSize = new Size(36, 32);
        BackColor = Theme.Panel; Cursor = Cursors.Hand;
        DoubleBuffered = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (mouseX == -1 || (specular && Theme.Motion)) { mouseX = e.X; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e); mouseX = -1; Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent == null ? Theme.Background : Parent.BackColor);
        var bounds = new Rectangle(1, 1, Width - 2, Height - 2);
        Color fill = primary && Enabled ? Theme.Amber : Selected ? Theme.Selection : Theme.Raised;
        Color outline = Focused ? Theme.Violet : Selected ? Theme.Amber : Theme.Border;
        if (mouseX >= 0 && Enabled) fill = Theme.Mix(fill, primary ? Color.White : Theme.Violet, 0.12);
        using (GraphicsPath path = Theme.Rounded(bounds, 8))
        using (var baseBrush = new SolidBrush(fill))
        using (var edge = new Pen(outline))
        {
            graphics.FillPath(baseBrush, path);
            if (primary && specular && mouseX >= 0 && Enabled && Theme.Motion)
            {
                GraphicsState clip = graphics.Save();
                graphics.SetClip(path);
                using (var spot = new GraphicsPath())
                {
                    spot.AddEllipse(mouseX - 60, -26, 120, 54);
                    using (var light = new PathGradientBrush(spot) { CenterColor = Color.FromArgb(170, 255, 239, 208), SurroundColors = new[] { Color.Transparent } })
                        graphics.FillPath(light, spot);
                }
                graphics.Restore(clip);
            }
            graphics.DrawPath(edge, path);
        }
        Color ink = !Enabled ? Theme.Muted : primary ? Theme.AmberInk : Selected ? Theme.Amber : Theme.Ink;
        TextRenderer.DrawText(graphics, Text, Font, bounds, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

internal sealed class MetricCard : Control
{
    private readonly Color accent;
    private readonly bool graph;
    private string reading = "0";
    private double shownRate;
    private double startRate;
    private double targetRate;
    private DateTime started;
    private int mouseX = -1;
    private double[] samples = new double[0];

    public MetricCard(string title, Color accent, bool graph)
    {
        Text = title;
        this.accent = accent;
        this.graph = graph;
        Height = 100;
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetReading(graph ? "0 B/s" : "0");
    }

    public void SetReading(string value)
    {
        if (reading == value && AccessibleName != null) return;
        reading = value;
        AccessibleName = Text + " " + value;
        Invalidate();
    }

    public void SetSpeed(double value, double[] history)
    {
        if (!samples.SequenceEqual(history)) { samples = history; Invalidate(); }
        if (targetRate == value) return;
        targetRate = value; startRate = shownRate; started = DateTime.UtcNow;
        if (value == 0 || !Theme.Motion) { shownRate = value; SetReading(Theme.Size(value) + "/s"); }
    }

    public void Animate(DateTime now)
    {
        if (shownRate == targetRate) return;
        double fraction = Math.Max(0, Math.Min(1, (now - started).TotalMilliseconds / 180));
        shownRate = fraction == 1 ? targetRate : startRate + (targetRate - startRate) * (1 - Math.Pow(1 - fraction, 2));
        SetReading(Theme.Size(shownRate) + "/s");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Theme.Motion && graph) { mouseX = e.X; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e); mouseX = -1; Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Theme.Background);
        var bounds = new Rectangle(1, 1, Width - 2, Height - 2);
        using (GraphicsPath path = Theme.Rounded(bounds, 11))
        using (var background = new SolidBrush(Theme.Panel))
        using (var edge = new Pen(mouseX < 0 ? Theme.Border : Theme.Mix(Theme.Border, accent, 0.47)))
        {
            graphics.FillPath(background, path);
            if (mouseX >= 0)
            {
                GraphicsState clip = graphics.Save();
                graphics.SetClip(path);
                using (var spot = new GraphicsPath())
                {
                    spot.AddEllipse(mouseX - 100, -38, 200, 99);
                    using (var light = new PathGradientBrush(spot) { CenterColor = Color.FromArgb(90, accent), SurroundColors = new[] { Color.Transparent } })
                        graphics.FillPath(light, spot);
                }
                graphics.Restore(clip);
            }
            graphics.DrawPath(edge, path);
        }
        TextRenderer.DrawText(graphics, Text, Theme.Small, new Point(16, 15), Theme.Muted);
        TextRenderer.DrawText(graphics, reading, Theme.Metric, new Point(15, 35), accent);
        if (graph && Width >= 305) DrawGraph(graphics);
    }

    private void DrawGraph(Graphics graphics)
    {
        int left = (int)(Width * 0.58), right = Width - 18, bottom = Height - 23;
        using (var baseline = new Pen(Theme.Border)) graphics.DrawLine(baseline, left, bottom, right, bottom);
        double peak = samples.DefaultIfEmpty(0).Max();
        if (peak <= 0 || samples.Length < 2) return;
        PointF[] line = samples.Select((value, index) => new PointF(
            right - (samples.Length - 1 - index) * (right - left) / 31f,
            bottom - (float)(value / peak * (bottom - 28)))).ToArray();
        using (var pen = new Pen(accent, 1.5f)) graphics.DrawLines(pen, line);
    }
}

internal sealed class Gauge : Control
{
    private readonly Color fill;
    private double value;
    public double Value
    {
        get { return value; }
        set { if (this.value != value) { this.value = value; Invalidate(); } }
    }

    public Gauge(Color fill, int height)
    {
        this.fill = fill; Height = height;
        DoubleBuffered = true; ResizeRedraw = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Draw(e.Graphics, ClientRectangle, value, fill);
    }

    public static void Draw(Graphics graphics, Rectangle rectangle, double ratio, Color fill)
    {
        if (rectangle.Width < 1 || rectangle.Height < 1) return;
        using (GraphicsPath track = Theme.Rounded(rectangle, rectangle.Height / 2))
        using (var background = new SolidBrush(Theme.Border))
        using (var foreground = new SolidBrush(fill))
        {
            graphics.FillPath(background, track);
            GraphicsState clip = graphics.Save();
            graphics.SetClip(track, CombineMode.Intersect);
            graphics.FillRectangle(foreground, rectangle.X, rectangle.Y,
                (int)Math.Round(rectangle.Width * ratio), rectangle.Height);
            graphics.Restore(clip);
        }
    }
}

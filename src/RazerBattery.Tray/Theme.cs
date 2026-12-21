using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RazerBattery.Tray;

/// <summary>Windows 11 palette that follows the system light/dark setting.</summary>
internal static class Theme
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    public static readonly bool Dark = DetectDark();
    public static readonly Color Bg = Dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
    public static readonly Color Card = Dark ? Color.FromArgb(43, 43, 43) : Color.White;
    public static readonly Color Border = Dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(224, 224, 224);
    public static readonly Color Fg = Dark ? Color.White : Color.FromArgb(26, 26, 26);
    public static readonly Color Sub = Dark ? Color.FromArgb(205, 205, 205) : Color.FromArgb(70, 70, 70);
    public static readonly Color Control = Dark ? Color.FromArgb(55, 55, 55) : Color.FromArgb(251, 251, 251);
    public static readonly Color Hover = Dark ? Color.FromArgb(68, 68, 68) : Color.FromArgb(240, 240, 240);
    public static readonly Color Accent = Dark ? Color.FromArgb(96, 205, 255) : Color.FromArgb(0, 103, 192);
    public static readonly Color AccentFg = Dark ? Color.Black : Color.White;
    public static readonly Color Good = Dark ? Color.FromArgb(108, 203, 95) : Color.FromArgb(15, 123, 15);
    public static readonly Color Warn = Dark ? Color.FromArgb(252, 225, 0) : Color.FromArgb(157, 93, 0);
    public static readonly Color Bad = Dark ? Color.FromArgb(255, 153, 164) : Color.FromArgb(196, 43, 28);

    public static Font Text(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI Variable Text", size, style);
    public static Font Display(float size) => new("Segoe UI Variable Display", size, FontStyle.Bold);

    private static bool DetectDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    /// <summary>Rounded corners and dark title bar (Windows 11).</summary>
    public static void ApplyWindowChrome(IntPtr handle)
    {
        var round = 2;
        DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
        var dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }

    // Translucent control fills (white overlays in dark mode) so buttons stay see-through like the Windows start menu.
    public static readonly Color CtlFill = Dark ? Color.FromArgb(38, 255, 255, 255) : Control;
    public static readonly Color CtlHover = Dark ? Color.FromArgb(64, 255, 255, 255) : Hover;
    public static readonly Color CtlDown = Dark ? Color.FromArgb(50, 255, 255, 255) : Border;
    public static readonly Color CtlBorder = Dark ? Color.FromArgb(70, 255, 255, 255) : Border;

    /// <summary>Tint over the blurred backdrop; dark mirrors the Windhawk Start styler's #25323232.</summary>
    public static readonly Color GlassTint = Dark ? Color.FromArgb(0x25, 0x32, 0x32, 0x32) : Color.FromArgb(150, 243, 243, 243);

    public static void StyleList(ListView list)
    {
        list.BorderStyle = BorderStyle.None;
        list.BackColor = Card;
        list.ForeColor = Fg;
        list.Font = Text(10f);
        list.FullRowSelect = true;
        list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.HandleCreated += (_, _) =>
        {
            SetWindowTheme(list.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
        };
        // Owner-draw only the header so its text and background follow the theme.
        list.OwnerDraw = true;
        list.DrawItem += (_, e) => e.DrawDefault = true;
        list.DrawSubItem += (_, e) => e.DrawDefault = true;
        list.DrawColumnHeader += (_, e) =>
        {
            using (var b = new SolidBrush(Color.FromArgb(Dark ? 36 : 235, Dark ? 36 : 235, Dark ? 36 : 235))) e.Graphics.FillRectangle(b, e.Bounds);
            var r = Rectangle.Inflate(e.Bounds, -6, 0);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", list.Font, r, Sub, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        };
    }

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Flat rounded button in the Windows 11 style; Selected highlights it with the accent colour.</summary>
internal class FluentButton : Button
{
    private bool _hover, _down;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Selected { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Subtle { get; set; }

    public FluentButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        UseVisualStyleBackColor = false;
        BackColor = Color.Transparent;
        TabStop = true;
        Cursor = Cursors.Hand;
        Font = new Font("Segoe UI Semibold", 10f);
        Height = 36;
    }

    public void SetSelected(bool selected) { if (Selected != selected) { Selected = selected; Invalidate(); } }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { _down = true; Invalidate(); } base.OnKeyDown(e); }
    protected override void OnKeyUp(KeyEventArgs e) { _down = false; Invalidate(); base.OnKeyUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        InvokePaintBackground(this, e);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Color fill, text = Theme.Fg;
        if (Selected) { fill = _down ? Color.FromArgb(220, Theme.Accent) : Theme.Accent; text = Theme.AccentFg; }
        else if (_down) fill = Theme.CtlDown;
        else if (_hover) fill = Theme.CtlHover;
        else fill = Subtle ? Color.Transparent : Theme.CtlFill;

        var rect = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using var path = Theme.Round(rect, 5);
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        if (!Selected && !Subtle) { using var pen = new Pen(Theme.CtlBorder); g.DrawPath(pen, path); }
        if (Focused && ShowFocusCues) { using var ring = new Pen(Theme.Accent, 2f); g.DrawPath(ring, path); }
        if (Subtle && !Selected) text = Theme.Accent;
        // GDI+ text keeps the alpha channel intact, so it stays visible over the acrylic backdrop.
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var tb = new SolidBrush(text);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(Text, Font, tb, ClientRectangle, sf);
    }
}

/// <summary>Thin rounded progress bar for the battery level.</summary>
internal sealed class BatteryBar : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public double Percent { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public Color Fill { get; set; } = Theme.Good;

    public BatteryBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Height = 8;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        InvokePaintBackground(this, e);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(0, 0, Width - 1, Height - 1);
        using (var p = Theme.Round(track, Height / 2f)) using (var b = new SolidBrush(Theme.CtlHover)) g.FillPath(b, p);
        var w = (float)Math.Max(0, Math.Min(100, Percent)) / 100f * track.Width;
        if (w < Height) w = Percent > 0 ? Height : 0;
        if (w <= 0) return;
        using var fp = Theme.Round(new RectangleF(0, 0, w, track.Height), Height / 2f);
        using var fb = new SolidBrush(Fill);
        g.FillPath(fb, fp);
    }
}

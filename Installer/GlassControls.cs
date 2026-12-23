using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LeiWang.Installer;

internal static class GlassTheme
{
    public static readonly Color BgTop = Color.FromArgb(5, 10, 24);
    public static readonly Color BgBottom = Color.FromArgb(13, 19, 44);
    public static readonly Color Accent = Color.FromArgb(63, 200, 255);
    public static readonly Color Accent2 = Color.FromArgb(59, 120, 255);
    public static readonly Color Accent3 = Color.FromArgb(139, 108, 255);
    public static readonly Color Text = Color.FromArgb(244, 247, 255);
    public static readonly Color TextSecondary = Color.FromArgb(199, 210, 234);
    public static readonly Color Muted = Color.FromArgb(147, 161, 191);
    public static readonly Color Danger = Color.FromArgb(255, 115, 120);
    public static readonly Color FieldFill = Color.FromArgb(11, 18, 38);

    public static GraphicsPath RoundRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = radius * 2f;
        if (radius <= 0f || diameter >= rect.Width || diameter >= rect.Height)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180f, 90f);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270f, 90f);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public static void FillBlob(Graphics g, RectangleF bounds, Color color)
    {
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(bounds);
            using (var brush = new PathGradientBrush(path))
            {
                brush.CenterColor = color;
                brush.SurroundColors = new[] { Color.FromArgb(0, color) };
                brush.CenterPoint = new PointF(bounds.X + bounds.Width / 2f, bounds.Y + bounds.Height / 2f);
                g.FillPath(brush, path);
            }
        }
    }

    /// <summary>绘制窗口背景：深空渐变 + 柔光色团 + 左上角应用标志。</summary>
    public static void PaintBackdrop(Graphics g, Size size)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new Rectangle(0, 0, Math.Max(1, size.Width), Math.Max(1, size.Height));
        using (var brush = new LinearGradientBrush(bounds, BgTop, BgBottom, 158f))
        {
            g.FillRectangle(brush, bounds);
        }

        FillBlob(g, new RectangleF(-120, -150, 380, 360), Color.FromArgb(96, 34, 211, 238));
        FillBlob(g, new RectangleF(size.Width - 240, -170, 420, 380), Color.FromArgb(88, 124, 92, 255));
        FillBlob(g, new RectangleF(-160, size.Height - 200, 420, 360), Color.FromArgb(60, 255, 95, 162));
        FillBlob(g, new RectangleF(size.Width - 200, size.Height - 170, 360, 320), Color.FromArgb(52, 45, 212, 191));

        // 左上角应用标志
        var logo = new RectangleF(24f, 16f, 36f, 36f);
        using (GraphicsPath path = RoundRect(logo, 11f))
        using (var fill = new LinearGradientBrush(logo, Color.FromArgb(111, 216, 255), Accent2, 45f))
        {
            g.FillPath(fill, path);
        }
        using (var gloss = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
        {
            g.FillEllipse(gloss, 29f, 18f, 26f, 13f);
        }
        using (var font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold))
        {
            TextRenderer.DrawText(
                g,
                "雷",
                font,
                Rectangle.Round(logo),
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>绘制玻璃卡片底：渐变、顶部高光与描边。</summary>
    public static void PaintCard(Graphics g, int width, int height)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (width < 4 || height < 4)
        {
            return;
        }
        var bounds = new RectangleF(0.5f, 0.5f, width - 1.5f, height - 1.5f);
        using (GraphicsPath path = RoundRect(bounds, 20f))
        {
            using (var fill = new LinearGradientBrush(
                new RectangleF(0, 0, width, height),
                Color.FromArgb(232, 20, 31, 61),
                Color.FromArgb(232, 11, 18, 38),
                90f))
            {
                g.FillPath(fill, path);
            }
            using (var gloss = new LinearGradientBrush(
                new RectangleF(0, 0, width, height),
                Color.FromArgb(36, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                90f))
            {
                using (GraphicsPath glossPath = RoundRect(
                    new RectangleF(1.5f, 1.5f, width - 3f, Math.Max(4f, height * 0.42f)), 18f))
                {
                    g.FillPath(gloss, glossPath);
                }
            }
            using (var border = new Pen(Color.FromArgb(58, 255, 255, 255), 1f))
            {
                g.DrawPath(border, path);
            }
        }
    }
}

/// <summary>半透明玻璃卡片：圆角、描边与顶部高光。</summary>
internal sealed class GlassCard : Panel
{
    public GlassCard()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        GlassTheme.PaintCard(e.Graphics, Width, Height);
    }
}

/// <summary>透明页面容器：让 GlassCard 的渐变底色透出来。</summary>
internal sealed class GlassPage : Panel
{
    public GlassPage()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Dock = DockStyle.Fill;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        GlassTheme.PaintCard(e.Graphics, Width, Height);
    }
}

/// <summary>圆角玻璃按钮：主按钮使用强调色渐变，次按钮为半透明玻璃。</summary>
internal sealed class GlassButton : Button
{
    private bool _hovered;
    private bool _pressed;

    public bool Primary { get; set; }

    public GlassButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        BackColor = Color.Transparent;
        ForeColor = GlassTheme.Text;
        Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }
        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath path = GlassTheme.RoundRect(bounds, 11f))
        {
            if (Primary)
            {
                Color from = _pressed
                    ? Color.FromArgb(45, 150, 225)
                    : _hovered ? Color.FromArgb(92, 216, 255) : GlassTheme.Accent;
                Color to = _pressed ? Color.FromArgb(45, 96, 220) : _hovered ? Color.FromArgb(86, 140, 255) : GlassTheme.Accent2;
                using (var fill = new LinearGradientBrush(bounds, from, to, 45f))
                {
                    g.FillPath(fill, path);
                }
                using (var border = new Pen(Color.FromArgb(90, 255, 255, 255), 1f))
                {
                    g.DrawPath(border, path);
                }
            }
            else
            {
                int topAlpha = _pressed ? 20 : _hovered ? 24 : 14;
                int bottomAlpha = _pressed ? 12 : _hovered ? 16 : 8;
                using (var fill = new LinearGradientBrush(
                    bounds,
                    Color.FromArgb(topAlpha + 10, 255, 255, 255),
                    Color.FromArgb(bottomAlpha + 4, 255, 255, 255),
                    90f))
                {
                    g.FillPath(fill, path);
                }
                using (var border = new Pen(Color.FromArgb(_hovered ? 78 : 52, 255, 255, 255), 1f))
                {
                    g.DrawPath(border, path);
                }
            }
        }

        Color textColor = Enabled
            ? Primary ? Color.White : GlassTheme.TextSecondary
            : Color.FromArgb(110, 147, 161, 191);
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            ClientRectangle,
            textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

/// <summary>自绘圆形角开关复选框。</summary>
internal sealed class GlassCheckBox : CheckBox
{
    public GlassCheckBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        ForeColor = GlassTheme.TextSecondary;
        Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
        Cursor = Cursors.Hand;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size textSize = TextRenderer.MeasureText(Text ?? string.Empty, Font);
        return new Size(26 + textSize.Width, Math.Max(24, textSize.Height + 2));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const float boxSize = 18f;
        float top = (Height - boxSize) / 2f;
        var box = new RectangleF(0.5f, top + 0.5f, boxSize, boxSize);
        using (GraphicsPath path = GlassTheme.RoundRect(box, 6f))
        {
            if (Checked)
            {
                using (var fill = new LinearGradientBrush(box, GlassTheme.Accent, GlassTheme.Accent2, 45f))
                {
                    g.FillPath(fill, path);
                }
                using (var pen = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(box.X + 4.2f, box.Y + 9.2f),
                        new PointF(box.X + 7.8f, box.Y + 12.6f),
                        new PointF(box.X + 13.8f, box.Y + 5.8f)
                    });
                }
            }
            else
            {
                using (var fill = new SolidBrush(Color.FromArgb(140, 11, 18, 38)))
                {
                    g.FillPath(fill, path);
                }
                using (var border = new Pen(Color.FromArgb(110, 255, 255, 255), 1.1f))
                {
                    g.DrawPath(border, path);
                }
            }
        }

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            new Rectangle((int)(box.Right + 9f), 0, Math.Max(0, Width - (int)(box.Right + 9f)), Height),
            Enabled ? GlassTheme.TextSecondary : Color.FromArgb(110, 147, 161, 191),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>圆角进度条。</summary>
internal sealed class GlassProgress : Control
{
    private int _value;

    public GlassProgress()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
    }

    public int Value
    {
        get => _value;
        set
        {
            int next = Math.Max(0, Math.Min(100, value));
            if (_value == next)
            {
                return;
            }
            _value = next;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float height = Math.Min(Height, 12f);
        float top = (Height - height) / 2f;
        var track = new RectangleF(0.5f, top + 0.5f, Math.Max(2f, Width - 1f), height - 1f);
        using (GraphicsPath trackPath = GlassTheme.RoundRect(track, height / 2f))
        {
            using (var fill = new SolidBrush(Color.FromArgb(38, 255, 255, 255)))
            {
                g.FillPath(fill, trackPath);
            }
            using (var border = new Pen(Color.FromArgb(40, 255, 255, 255), 1f))
            {
                g.DrawPath(border, trackPath);
            }
            if (_value > 0)
            {
                float width = Math.Max(height, (track.Width * _value) / 100f);
                var filled = new RectangleF(track.X, track.Y, Math.Min(track.Width, width), track.Height);
                using (GraphicsPath fillPath = GlassTheme.RoundRect(filled, height / 2f))
                using (var fill = new LinearGradientBrush(
                    new RectangleF(0, track.Y, Math.Max(2f, Width), track.Height),
                    GlassTheme.Accent,
                    GlassTheme.Accent2,
                    0f))
                {
                    g.FillPath(fill, fillPath);
                }
            }
        }
    }
}

/// <summary>圆角输入框外壳，内部承载无边框 TextBox。</summary>
internal sealed class GlassField : Panel
{
    private readonly TextBox _inner;
    private bool _focused;

    public GlassField(TextBox inner)
    {
        _inner = inner;
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        _inner.BorderStyle = BorderStyle.None;
        _inner.BackColor = GlassTheme.FieldFill;
        _inner.ForeColor = GlassTheme.Text;
        _inner.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular);
        _inner.Enter += (_, _) =>
        {
            _focused = true;
            Invalidate();
        };
        _inner.Leave += (_, _) =>
        {
            _focused = false;
            Invalidate();
        };
        Controls.Add(_inner);
    }

    public TextBox Inner => _inner;

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        LayoutInner();
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        LayoutInner();
    }

    private void LayoutInner()
    {
        int innerHeight = Math.Min(Math.Max(18, _inner.PreferredHeight), Math.Max(18, Height - 10));
        _inner.SetBounds(12, Math.Max(2, (Height - innerHeight) / 2), Math.Max(10, Width - 24), innerHeight);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath path = GlassTheme.RoundRect(bounds, 10f))
        {
            using (var fill = new SolidBrush(GlassTheme.FieldFill))
            {
                g.FillPath(fill, path);
            }
            if (_focused)
            {
                using (var glow = new Pen(Color.FromArgb(70, GlassTheme.Accent), 3.5f))
                {
                    g.DrawPath(glow, path);
                }
                using (var border = new Pen(GlassTheme.Accent, 1.2f))
                {
                    g.DrawPath(border, path);
                }
            }
            else
            {
                using (var border = new Pen(Color.FromArgb(56, 255, 255, 255), 1f))
                {
                    g.DrawPath(border, path);
                }
            }
        }
    }
}

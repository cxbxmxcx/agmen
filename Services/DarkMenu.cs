using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Agmen.Services;

/// <summary>The tray menu in the workspace's colors. Windows Forms draws it, so the theme doesn't reach it.</summary>
internal sealed class DarkMenu() : ToolStripProfessionalRenderer(new Palette())
{
    private static readonly Color Back = Color.FromArgb(0x1E, 0x1E, 0x28), Edge = Color.FromArgb(0x3F, 0x3F, 0x52),
        Hover = Color.FromArgb(0x34, 0x34, 0x4A), Ink = Color.FromArgb(0xEC, 0xEC, 0xF1),
        Dim = Color.FromArgb(0x9A, 0x9A, 0xAC), Accent = Color.FromArgb(0xB1, 0x8C, 0xFF);

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        using var fill = new SolidBrush(Hover);
        e.Graphics.FillRectangle(fill, 2, 0, e.Item.Width - 4, e.Item.Height);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = Ink;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Dim;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var box = e.ImageRectangle;
        float unit = box.Height / 16f;
        using var pen = new Pen(Accent, 1.8f * unit) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, new PointF[] { new(box.X + 3 * unit, box.Y + 8.5f * unit), new(box.X + 6.5f * unit, box.Y + 12 * unit), new(box.X + 13 * unit, box.Y + 4.5f * unit) });
        e.Graphics.SmoothingMode = SmoothingMode.Default;
    }

    private sealed class Palette : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Edge;
        public override Color SeparatorDark => Edge;
        public override Color SeparatorLight => Back;
    }
}

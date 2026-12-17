using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WebTabScreenShare
{
    internal static class UiColors
    {
        public static readonly Color BgWindow = Color.FromArgb(15, 17, 23);
        public static readonly Color BgCard = Color.FromArgb(24, 28, 37);
        public static readonly Color BgInput = Color.FromArgb(30, 35, 47);
        public static readonly Color BorderSubtle = Color.FromArgb(44, 51, 67);
        public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
        public static readonly Color TextSecondary = Color.FromArgb(148, 163, 184);
        public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);

        public static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentBlueHover = Color.FromArgb(59, 130, 246);
        public static readonly Color LiveGreen = Color.FromArgb(34, 197, 94);
        public static readonly Color WarnAmber = Color.FromArgb(245, 158, 11);
        public static readonly Color DangerRed = Color.FromArgb(220, 38, 38);
        public static readonly Color DangerRedHover = Color.FromArgb(239, 68, 68);
        public static readonly Color NeutralBtn = Color.FromArgb(38, 44, 58);
        public static readonly Color NeutralBtnHover = Color.FromArgb(51, 60, 78);
    }

    internal sealed class RoundedButton : Control
    {
        private bool _hover;
        private bool _pressed;

        public Color NormalColor { get; set; }
        public Color HoverColor { get; set; }
        public Color BorderColor { get; set; }
        public int CornerRadius { get; set; }

        public RoundedButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint |
                     ControlStyles.SupportsTransparentBackColor, true);

            NormalColor = UiColors.NeutralBtn;
            HoverColor = UiColors.NeutralBtnHover;
            BorderColor = Color.Transparent;
            CornerRadius = 9;
            ForeColor = UiColors.TextPrimary;
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Regular);
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            _pressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _pressed = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fill = !Enabled
                ? Color.FromArgb(30, 34, 44)
                : (_pressed ? NormalColor : (_hover ? HoverColor : NormalColor));

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = IconHelper.CreateRoundedRect(rect.X, rect.Y, rect.Width, rect.Height, CornerRadius))
            using (SolidBrush br = new SolidBrush(fill))
            {
                g.FillPath(br, path);
                if (BorderColor != Color.Transparent)
                {
                    using (Pen pen = new Pen(BorderColor, 1f))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }

            Color textCol = Enabled ? ForeColor : UiColors.TextMuted;
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                ClientRectangle,
                textCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class RoundedCardPanel : Panel
    {
        public Color FillColor { get; set; }
        public Color BorderColor { get; set; }
        public int CornerRadius { get; set; }

        public RoundedCardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint, true);
            FillColor = UiColors.BgCard;
            BorderColor = UiColors.BorderSubtle;
            CornerRadius = 12;
            BackColor = UiColors.BgWindow;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = IconHelper.CreateRoundedRect(rect.X, rect.Y, rect.Width, rect.Height, CornerRadius))
            using (SolidBrush br = new SolidBrush(FillColor))
            using (Pen pen = new Pen(BorderColor, 1f))
            {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }
        }
    }
}

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Kiddo.UI
{
    internal enum KButtonKind
    {
        /// <summary>Azul, para la acción principal.</summary>
        Primary,
        /// <summary>Gris, para acciones secundarias.</summary>
        Secondary,
        /// <summary>Solo texto, como un enlace.</summary>
        Link,
    }

    /// <summary>Botón dibujado a mano para que se vea como Windows 11 en modo oscuro.</summary>
    internal sealed class KButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private KButtonKind _kind;

        public KButton(KButtonKind kind)
        {
            _kind = kind;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand;
            BackColor = Theme.Background;
            Font = kind == KButtonKind.Link ? Theme.Small() : Theme.Button();
        }

        public KButtonKind Kind
        {
            get { return _kind; }
            set { _kind = value; Invalidate(); }
        }

        /// <summary>Alineación del texto (los enlaces se alinean a la izquierda o derecha).</summary>
        public ContentAlignment TextAlign { get; set; } = ContentAlignment.MiddleCenter;

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);

            Color fill, border, text;
            switch (_kind)
            {
                case KButtonKind.Primary:
                    fill = _pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
                    border = fill;
                    text = Theme.OnAccent;
                    break;
                case KButtonKind.Secondary:
                    fill = _pressed ? Theme.SecondaryPressed : _hover ? Theme.SecondaryHover : Theme.Secondary;
                    border = Theme.SecondaryBorder;
                    text = Theme.Text;
                    break;
                default:
                    fill = Color.Empty;
                    border = Color.Empty;
                    text = _hover ? Theme.Accent : Theme.TextSecondary;
                    break;
            }

            if (!Enabled)
            {
                text = Color.FromArgb(0x78, 0x78, 0x78);
                if (_kind != KButtonKind.Link) { fill = Theme.Secondary; border = Theme.SecondaryBorder; }
            }

            if (_kind != KButtonKind.Link)
            {
                float radius = Dpi.S(4);
                var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                using (var path = Theme.RoundedRect(rect, radius))
                using (var brush = new SolidBrush(fill))
                using (var pen = new Pen(border))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
            }

            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            if (TextAlign == ContentAlignment.MiddleLeft) flags |= TextFormatFlags.Left;
            else if (TextAlign == ContentAlignment.MiddleRight) flags |= TextFormatFlags.Right;
            else flags |= TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text, flags);
        }
    }
}

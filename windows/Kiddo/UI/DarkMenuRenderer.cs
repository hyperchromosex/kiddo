using System.Drawing;
using System.Windows.Forms;

namespace Kiddo.UI
{
    /// <summary>Menú del clic derecho en modo oscuro.</summary>
    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.TextSecondary;
            base.OnRenderItemText(e);
        }

        private sealed class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Theme.Card;
            public override Color ImageMarginGradientBegin => Theme.Card;
            public override Color ImageMarginGradientMiddle => Theme.Card;
            public override Color ImageMarginGradientEnd => Theme.Card;
            public override Color MenuBorder => Theme.WindowBorder;
            public override Color MenuItemBorder => Theme.SecondaryHover;
            public override Color MenuItemSelected => Theme.SecondaryHover;
            public override Color MenuItemSelectedGradientBegin => Theme.SecondaryHover;
            public override Color MenuItemSelectedGradientEnd => Theme.SecondaryHover;
            public override Color SeparatorDark => Theme.Divider;
            public override Color SeparatorLight => Theme.Divider;
        }
    }
}

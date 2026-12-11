using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // The dock's right-click menus, made a pleasure to use (Story 7074, Tony: "The context menu on the
    // compose box is tiny and ugly. Can you make it fancy, perhaps icons and pretty so clicking it will
    // be a pleasure?"). A ContextMenuStrip with:
    //   - roomy rows in Segoe UI, a colored icon tile on every item (glyphs from the icon font Windows
    //     ships: Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on Windows 10; no image files),
    //   - a rounded highlight under the pointer, shortcut hints in a quieter color, soft separators,
    //   - colors that follow the compose box theme (light or dark), and rounded corners on Windows 11.
    // Build one with Create(theme), add items with Item / Header / Separator, Show as usual.
    internal static class cFancyMenu {

        // Glyphs (code points in the Segoe icon fonts; built with casts so the source stays ASCII).
        public static readonly string GLYPH_UNDO       = ((char)0xE7A7).ToString();
        public static readonly string GLYPH_CUT        = ((char)0xE8C6).ToString();
        public static readonly string GLYPH_COPY       = ((char)0xE8C8).ToString();
        public static readonly string GLYPH_PASTE      = ((char)0xE77F).ToString();
        public static readonly string GLYPH_DELETE     = ((char)0xE74D).ToString();
        public static readonly string GLYPH_SELECT_ALL = ((char)0xE8B3).ToString();
        public static readonly string GLYPH_CHECK      = ((char)0xE73E).ToString();
        public static readonly string GLYPH_ADD        = ((char)0xE710).ToString();
        public static readonly string GLYPH_HIDE       = ((char)0xED1A).ToString();
        public static readonly string GLYPH_REPLY      = ((char)0xE97A).ToString();
        public static readonly string GLYPH_POPUP      = ((char)0xE8A7).ToString();
        public static readonly string GLYPH_INFO       = ((char)0xE946).ToString();

        // Tile colors: one per kind of action, so the eye learns where things are.
        public static readonly Color TINT_UNDO    = Color.FromArgb(100, 116, 139);
        public static readonly Color TINT_CUT     = Color.FromArgb(234, 88, 12);
        public static readonly Color TINT_COPY    = Color.FromArgb(37, 99, 235);
        public static readonly Color TINT_PASTE   = Color.FromArgb(22, 163, 74);
        public static readonly Color TINT_DELETE  = Color.FromArgb(220, 38, 38);
        public static readonly Color TINT_SELECT  = Color.FromArgb(147, 51, 234);
        public static readonly Color TINT_WORD    = Color.FromArgb(5, 150, 105);
        public static readonly Color TINT_ADD     = Color.FromArgb(13, 148, 136);
        public static readonly Color TINT_IGNORE  = Color.FromArgb(107, 114, 128);
        public static readonly Color TINT_REPLY   = Color.FromArgb(79, 70, 229);
        public static readonly Color TINT_POPUP   = Color.FromArgb(202, 138, 4);

        // What an item draws in its image place.
        private sealed class cGlyph {
            public string Glyph;
            public Color Tint;
        }

        private static string mstrIconFont;
        private static bool mblnFontLooked;

        private static string IconFont() {
            if (mblnFontLooked) return mstrIconFont;
            mblnFontLooked = true;
            try {
                using (InstalledFontCollection fonts = new InstalledFontCollection()) {
                    foreach (string strWant in new string[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }) {
                        foreach (FontFamily ff in fonts.Families) {
                            if (String.Equals(ff.Name, strWant, StringComparison.OrdinalIgnoreCase)) { mstrIconFont = strWant; return mstrIconFont; }
                        }
                    }
                }
            } catch (Exception) { }
            return mstrIconFont;
        }

        // The palette a menu draws with, from the compose box theme (or a clean light one).
        internal sealed class cPalette {
            public Color Back, Fore, Muted, Border, Hover, HoverEdge, Separator;
            public bool Dark;
        }

        internal static cPalette PaletteFor(cComposeTheme aTheme) {
            cPalette p = new cPalette();
            if (aTheme == null || aTheme.IsSystem) {
                p.Back = Color.White; p.Fore = Color.FromArgb(31, 41, 55); p.Muted = Color.FromArgb(120, 128, 140);
                p.Border = Color.FromArgb(214, 219, 226); p.Hover = Color.FromArgb(232, 240, 254);
                p.HoverEdge = Color.FromArgb(191, 212, 250); p.Separator = Color.FromArgb(233, 236, 240);
                p.Dark = false;
                return p;
            }
            p.Dark = aTheme.IsDark;
            p.Back = aTheme.InputBack;
            p.Fore = aTheme.InputFore;
            p.Muted = Blend(aTheme.InputFore, aTheme.InputBack, 0.45);
            p.Border = aTheme.Border;
            p.Hover = Blend(aTheme.PromptEdge, aTheme.InputBack, p.Dark ? 0.30 : 0.14);
            p.HoverEdge = Blend(aTheme.PromptEdge, aTheme.InputBack, p.Dark ? 0.55 : 0.35);
            p.Separator = Blend(aTheme.InputFore, aTheme.InputBack, p.Dark ? 0.16 : 0.10);
            return p;
        }

        private static Color Blend(Color a, Color b, double aWeightOfA) {
            double w = Math.Max(0, Math.Min(1, aWeightOfA));
            return Color.FromArgb(
                (int)Math.Round(a.R * w + b.R * (1 - w)),
                (int)Math.Round(a.G * w + b.G * (1 - w)),
                (int)Math.Round(a.B * w + b.B * (1 - w)));
        }

        // A new menu in the theme's colors. Dispose it when it closes if it is built each time.
        public static ContextMenuStrip Create(cComposeTheme aTheme) {
            cPalette pal = PaletteFor(aTheme);
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Font = new Font("Segoe UI", 10F);
            int intIcon = menu.Font.Height + 8;
            menu.ImageScalingSize = new Size(intIcon, intIcon);
            menu.ShowImageMargin = true;
            menu.ShowCheckMargin = false;
            menu.Padding = new Padding(6, 6, 6, 6);
            menu.BackColor = pal.Back;
            menu.ForeColor = pal.Fore;
            menu.Renderer = new cRenderer(pal);
            menu.Opened += delegate { RoundCorners(menu); };
            return menu;
        }

        // A clickable row: icon tile, text, optional shortcut hint and tooltip.
        public static ToolStripMenuItem Item(ContextMenuStrip amenu, string astrText, string astrGlyph, Color aTint,
                                             string astrShortcut, bool ablnEnabled, EventHandler aClick) {
            ToolStripMenuItem mnu = new ToolStripMenuItem(astrText);
            int intIcon = amenu.ImageScalingSize.Width;
            mnu.Image = new Bitmap(intIcon, intIcon);   // blank: holds the place, the renderer draws the tile
            mnu.ImageScaling = ToolStripItemImageScaling.None;
            mnu.Tag = new cGlyph { Glyph = astrGlyph, Tint = aTint };
            mnu.Padding = new Padding(2, 4, 10, 4);
            if (!String.IsNullOrEmpty(astrShortcut)) mnu.ShortcutKeyDisplayString = astrShortcut;
            mnu.Enabled = ablnEnabled;
            if (aClick != null) mnu.Click += aClick;
            mnu.Disposed += delegate { if (mnu.Image != null) mnu.Image.Dispose(); };
            amenu.Items.Add(mnu);
            return mnu;
        }

        // A quiet heading row (not clickable), e.g. the misspelled word.
        public static ToolStripLabel Header(ContextMenuStrip amenu, string astrText) {
            ToolStripLabel lbl = new ToolStripLabel(astrText.Replace("&", "&&"));
            lbl.Font = new Font(amenu.Font.FontFamily, amenu.Font.Size - 1F, FontStyle.Italic);
            lbl.Padding = new Padding(8, 2, 8, 4);
            lbl.Tag = "header";
            lbl.Disposed += delegate { lbl.Font.Dispose(); };
            amenu.Items.Add(lbl);
            return lbl;
        }

        public static void Separator(ContextMenuStrip amenu) {
            ToolStripSeparator sep = new ToolStripSeparator();
            sep.Margin = new Padding(0, 3, 0, 3);
            amenu.Items.Add(sep);
        }

        // Windows 11 draws rounded corners on a popup when asked; elsewhere this does nothing.
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        private static void RoundCorners(ToolStripDropDown amenu) {
            try {
                int intPref = DWMWCP_ROUND;
                DwmSetWindowAttribute(amenu.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref intPref, sizeof(int));
            } catch (Exception) { }
        }

        private static GraphicsPath Rounded(Rectangle r, int aintRadius) {
            GraphicsPath gp = new GraphicsPath();
            int d = Math.Max(1, Math.Min(aintRadius * 2, Math.Min(r.Width, r.Height)));
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        private sealed class cRenderer : ToolStripProfessionalRenderer {
            private readonly cPalette mPal;

            public cRenderer(cPalette aPal) { mPal = aPal; this.RoundedEdges = false; }

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) {
                using (SolidBrush br = new SolidBrush(mPal.Back)) e.Graphics.FillRectangle(br, e.AffectedBounds);
            }

            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) {
                // No gray strip down the left: the tiles stand on the menu's own color.
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
                Rectangle r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
                using (Pen pen = new Pen(mPal.Border)) e.Graphics.DrawRectangle(pen, r);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                // Inside what the menu shows: the item can be wider than the visible area.
                int intRight = Math.Min(e.Item.Width, e.ToolStrip.DisplayRectangle.Right - e.Item.Bounds.X) - 3;
                Rectangle r = new Rectangle(2, 1, Math.Max(10, intRight - 2), e.Item.Height - 2);
                Graphics g = e.Graphics;
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath gp = Rounded(r, 6))
                using (SolidBrush br = new SolidBrush(mPal.Hover))
                using (Pen pen = new Pen(mPal.HoverEdge)) {
                    g.FillPath(br, gp);
                    g.DrawPath(pen, gp);
                }
                g.SmoothingMode = old;
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) {
                int y = e.Item.Height / 2;
                using (Pen pen = new Pen(mPal.Separator)) e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
                bool blnHeader = "header".Equals(e.Item.Tag);
                bool blnShortcut = e.Item is ToolStripMenuItem && e.Text != e.Item.Text;
                if (!e.Item.Enabled) e.TextColor = Blend(mPal.Muted, mPal.Back, 0.75);
                else if (blnHeader || blnShortcut) e.TextColor = mPal.Muted;
                else e.TextColor = mPal.Fore;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) {
                cGlyph glyph = e.Item.Tag as cGlyph;
                if (glyph == null) { base.OnRenderItemImage(e); return; }
                Rectangle r = e.ImageRectangle;
                if (r.Width <= 0) return;
                Graphics g = e.Graphics;
                bool blnOn = e.Item.Enabled;
                Color tint = blnOn ? glyph.Tint : Blend(glyph.Tint, mPal.Back, 0.35);
                int intTileAlpha = mPal.Dark ? 70 : 34;
                if (blnOn && e.Item.Selected) intTileAlpha = mPal.Dark ? 110 : 60;
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath gp = Rounded(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), 6))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(blnOn ? intTileAlpha : intTileAlpha / 2, tint)))
                    g.FillPath(br, gp);
                g.SmoothingMode = old;
                Color glyphColor = blnOn ? (mPal.Dark ? Blend(tint, Color.White, 0.75) : tint) : tint;
                string strFont = IconFont();
                if (strFont != null) {
                    using (Font f = new Font(strFont, r.Height * 0.52F, GraphicsUnit.Pixel)) {
                        TextRenderer.DrawText(g, glyph.Glyph, f, r, glyphColor,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    }
                } else {
                    // No icon font (very old Windows): a dot in the tile's color.
                    int d = r.Width / 3;
                    using (SolidBrush br = new SolidBrush(glyphColor))
                        g.FillEllipse(br, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                }
            }
        }
    }
}

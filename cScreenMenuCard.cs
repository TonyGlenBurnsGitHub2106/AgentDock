using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // Draws a menu read off an agent's screen (cScreenMenu) as a card in the conversation's own
    // colors and fonts (Story 7111): the title, its tabs, the search line, one rounded row per
    // choice with its details in a quieter color, the cursor's row lit, check marks in green,
    // notes, and the keys as small key caps. Rows and the keys a click can press are hit boxes.
    //
    // One function does both jobs: with ablnPaint false it only measures (and fills the hit
    // boxes), with it true it also draws. Everything is in content coordinates; adintDy is the
    // scroll offset added when drawing.
    internal static class cScreenMenuCard {

        internal sealed class Hit {
            public Rectangle        Box;          // content coordinates
            public int              Row = -1;     // index in cScreenMenu.Rows, or -1
            public cScreenMenuHint  Hint;         // a key cap, or null
        }

        private const int CNST_PAD      = 14;    // inside the card
        private const int CNST_ROW_PAD  = 7;     // above and below a row's text
        private const int CNST_ROW_GAP  = 3;
        private const int CNST_RADIUS   = 10;

        private static string S(int aintChar) { return ((char)aintChar).ToString(); }

        // The whole height, card and the lines above and under it. arcCursor: the cursor's row.
        public static int Layout(Graphics g, bool ablnPaint, cScreenMenu m, Rectangle aarea, int adintDy,
                                 Font afnt, cComposeTheme th, int aintHoverRow, cScreenMenuHint ahHover,
                                 List<Hit> alstHits, int aintCardHeight, out Rectangle arcCursor) {
            arcCursor = Rectangle.Empty;
            if (alstHits != null) alstHits.Clear();
            using (Font fntSmall = new Font(afnt.FontFamily, Math.Max(7.5F, afnt.Size - 1.5F)))
            using (Font fntSmallBold = new Font(afnt.FontFamily, Math.Max(7.5F, afnt.Size - 1.5F), FontStyle.Bold))
            using (Font fntBold = new Font(afnt.FontFamily, afnt.Size, FontStyle.Bold))
            using (Font fntTitle = new Font(afnt.FontFamily, afnt.Size + 2F, FontStyle.Bold))
            using (Font fntMono = new Font("Consolas", Math.Max(8F, afnt.Size - 1F))) {
                Color clrText  = th.AnswerText;
                Color clrQuiet = th.Caption;
                Color clrFill  = th.AnswerFill;
                Color clrEdge  = th.AnswerEdge;
                Color clrAccent = th.PromptEdge;
                Color clrCheck = th.IsDark ? Color.FromArgb(110, 210, 140) : Color.FromArgb(30, 140, 70);
                TextFormatFlags tffLine = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
                TextFormatFlags tffWrap = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;

                int x0 = aarea.X, w = Math.Max(160, aarea.Width);
                int y = aarea.Y;

                // Over the card: what was sent.
                string strSent = m.IsResult ? "You sent " + m.Command + ". Its answer:" : "You sent " + m.Command;
                if (m.Command.Length == 0) strSent = "The pane shows a menu";
                if (ablnPaint) TextRenderer.DrawText(g, strSent, fntSmall, new Point(x0 + 4, y + adintDy), clrQuiet, TextFormatFlags.NoPrefix);
                y += fntSmall.Height + 4;

                Rectangle rcCard = new Rectangle(x0, y, w, Math.Max(20, aintCardHeight));
                if (ablnPaint) {
                    Rectangle rc = rcCard; rc.Offset(0, adintDy);
                    using (GraphicsPath path = Rounded(rc, CNST_RADIUS))
                    using (SolidBrush br = new SolidBrush(clrFill))
                    using (Pen pen = new Pen(clrEdge, 1F)) { g.FillPath(br, path); g.DrawPath(pen, path); }
                }
                int ix = x0 + CNST_PAD, iw = w - 2 * CNST_PAD;
                int cy = y + CNST_PAD;

                // The title and its tabs.
                if (m.Title.Length > 0) {
                    Size szT = TextRenderer.MeasureText(g, m.Title, fntTitle, new Size(iw, 0), tffWrap);
                    if (ablnPaint) TextRenderer.DrawText(g, m.Title, fntTitle, new Rectangle(ix, cy + adintDy, iw, szT.Height), clrText, tffWrap);
                    int tx = ix + Math.Min(iw, szT.Width) + 12;
                    int intChipH = fntSmall.Height + 6;
                    int ty = cy + Math.Max(0, (szT.Height - intChipH) / 2);
                    int intLineBottom = cy + szT.Height;
                    foreach (string strTab in m.Tabs) {
                        int cw = TextRenderer.MeasureText(g, strTab, fntSmall, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + 16;
                        if (tx + cw > ix + iw) { tx = ix; ty = intLineBottom + 6; intLineBottom = ty + intChipH; }
                        if (ablnPaint) {
                            Rectangle rcChip = new Rectangle(tx, ty + adintDy, cw, intChipH);
                            using (GraphicsPath p = Rounded(rcChip, intChipH / 2))
                            using (SolidBrush br = new SolidBrush(Blend(clrFill, clrText, 0.08))) g.FillPath(br, p);
                            TextRenderer.DrawText(g, strTab, fntSmall, rcChip, clrQuiet, TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                        }
                        tx += cw + 6;
                        intLineBottom = Math.Max(intLineBottom, ty + intChipH);
                    }
                    cy = intLineBottom + 6;
                }

                if (m.IsResult) {
                    string strBody = String.Join("\r\n", m.Result.ToArray());
                    Size sz = TextRenderer.MeasureText(g, strBody, afnt, new Size(iw, 0), tffWrap);
                    if (ablnPaint) TextRenderer.DrawText(g, strBody, afnt, new Rectangle(ix, cy + adintDy, iw, sz.Height), clrText, tffWrap);
                    cy += sz.Height + 4;
                }

                // The lines under the title.
                foreach (string strLine in m.Lines) cy = Para(g, ablnPaint, strLine, afnt, clrQuiet, ix, cy, iw, adintDy, tffWrap) + 2;
                if (m.Lines.Count > 0) cy += 4;

                // The search line, as a search box.
                if (m.Search != null) {
                    int h = afnt.Height + 10;
                    if (ablnPaint) {
                        Rectangle rc = new Rectangle(ix, cy + adintDy, iw, h);
                        using (GraphicsPath p = Rounded(rc, h / 2))
                        using (SolidBrush br = new SolidBrush(th.InputBack))
                        using (Pen pen = new Pen(Blend(clrEdge, clrText, 0.15), 1F)) { g.FillPath(br, p); g.DrawPath(pen, p); }
                        string strSearch = S(0x2315) + "  " + (m.Search.Length > 0 ? m.Search : "Search");
                        TextRenderer.DrawText(g, strSearch, afnt, new Rectangle(rc.X + 12, rc.Y, rc.Width - 24, rc.Height), Blend(th.InputFore, th.InputBack, 0.45), tffLine);
                    }
                    cy += h + 8;
                }

                // The rows.
                bool blnChecks = false, blnNumbers = false;
                foreach (cScreenMenuRow r in m.Rows) { if (r.IsChecked) blnChecks = true; if (r.Number != null) blnNumbers = true; }
                int intCheckW  = blnChecks ? TextRenderer.MeasureText(g, S(0x2713), fntBold).Width + 2 : 0;
                int intNumberW = blnNumbers ? TextRenderer.MeasureText(g, "88", fntSmallBold).Width + 8 : 0;
                for (int i = 0; i < m.Rows.Count; i++) {
                    cScreenMenuRow r = m.Rows[i];
                    if (r.IsMore) {
                        string strMore = (r.MoreText.StartsWith("More above") ? S(0x2191) : S(0x2193)) + "  " + r.MoreText;
                        int hm = fntSmall.Height + 6;
                        if (ablnPaint) TextRenderer.DrawText(g, strMore, fntSmall, new Rectangle(ix, cy + adintDy, iw, hm), clrQuiet,
                            TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                        cy += hm + CNST_ROW_GAP;
                        continue;
                    }
                    if (r.IsHeader) {
                        int hh = fntSmallBold.Height + 8;
                        if (ablnPaint) TextRenderer.DrawText(g, r.Label.ToUpperInvariant(), fntSmallBold, new Rectangle(ix + 4, cy + 4 + adintDy, iw - 8, hh - 4), clrQuiet, tffLine);
                        cy += hh;
                        continue;
                    }
                    Font fntLabel = r.IsCursor ? fntBold : afnt;
                    int lx = ix + 12 + intNumberW + (blnChecks ? intCheckW + 6 : 0);
                    int lw = ix + iw - 10 - lx;
                    int intLabelW = TextRenderer.MeasureText(g, r.Label, fntLabel, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                    int intDetailW = r.Detail.Length == 0 ? 0 : TextRenderer.MeasureText(g, r.Detail, fntSmall, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                    // The detail sits at the right when both fit on one line, else under the label.
                    bool blnBeside = r.Detail.Length == 0 || intLabelW + 24 + intDetailW <= lw;
                    int hRow = CNST_ROW_PAD * 2 + afnt.Height + (blnBeside ? 0 : fntSmall.Height + 1);
                    Rectangle rcRow = new Rectangle(ix, cy, iw, hRow);
                    if (alstHits != null) { Hit hit = new Hit(); hit.Box = rcRow; hit.Row = i; alstHits.Add(hit); }
                    if (r.IsCursor) arcCursor = rcRow;
                    if (ablnPaint) {
                        Rectangle rc = rcRow; rc.Offset(0, adintDy);
                        bool blnHover = i == aintHoverRow;
                        if (r.IsCursor || blnHover) {
                            Color clrRow = r.IsCursor ? Blend(clrFill, clrAccent, blnHover ? 0.32 : 0.24) : Blend(clrFill, clrText, 0.07);
                            using (GraphicsPath p = Rounded(rc, 7))
                            using (SolidBrush br = new SolidBrush(clrRow)) g.FillPath(br, p);
                        }
                        if (r.IsCursor)
                            using (SolidBrush br = new SolidBrush(clrAccent)) g.FillRectangle(br, rc.X + 3, rc.Y + 6, 3, rc.Height - 12);
                        int ty = rc.Y + CNST_ROW_PAD;
                        int nx = ix + 12;
                        if (r.Number != null)
                            TextRenderer.DrawText(g, r.Number, fntSmallBold, new Rectangle(nx, ty, intNumberW - 6, afnt.Height), clrQuiet,
                                TextFormatFlags.NoPrefix | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                        nx += intNumberW;
                        if (r.IsChecked)
                            TextRenderer.DrawText(g, S(0x2713), fntBold, new Rectangle(nx, ty, intCheckW + 4, afnt.Height), clrCheck, tffLine);
                        TextRenderer.DrawText(g, r.Label, fntLabel, new Rectangle(lx, ty, blnBeside && intDetailW > 0 ? lw - intDetailW - 16 : lw, afnt.Height), clrText, tffLine);
                        if (r.Detail.Length > 0) {
                            if (blnBeside)
                                TextRenderer.DrawText(g, r.Detail, fntSmall, new Rectangle(lx + lw - intDetailW - 4, ty, intDetailW + 4, afnt.Height), clrQuiet,
                                    TextFormatFlags.NoPrefix | TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                            else
                                TextRenderer.DrawText(g, r.Detail, fntSmall, new Rectangle(lx, ty + afnt.Height + 1, lw, fntSmall.Height), clrQuiet, tffLine);
                        }
                    }
                    cy += hRow + CNST_ROW_GAP;
                    if (r.MoreBelow) {
                        int hm = fntSmall.Height + 6;
                        if (ablnPaint) TextRenderer.DrawText(g, S(0x2193) + "  More below", fntSmall, new Rectangle(ix, cy + adintDy, iw, hm), clrQuiet,
                            TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                        cy += hm;
                    }
                }
                if (m.Rows.Count > 0) cy += 4;

                // A sample between dashed rules (/theme): in a code box.
                if (m.Preview.Count > 0) {
                    int hp = m.Preview.Count * fntMono.Height + 12;
                    if (ablnPaint) {
                        Rectangle rc = new Rectangle(ix, cy + adintDy, iw, hp);
                        using (GraphicsPath p = Rounded(rc, 6))
                        using (SolidBrush br = new SolidBrush(th.InputBack)) g.FillPath(br, p);
                        for (int i = 0; i < m.Preview.Count; i++)
                            TextRenderer.DrawText(g, m.Preview[i], fntMono, new Point(rc.X + 10, rc.Y + 6 + i * fntMono.Height), th.InputFore, TextFormatFlags.NoPrefix);
                    }
                    cy += hp + 8;
                }

                foreach (string strNote in m.Notes) cy = Para(g, ablnPaint, strNote, fntSmall, clrQuiet, ix, cy, iw, adintDy, tffWrap) + 2;
                if (m.Notes.Count > 0) cy += 6;

                // The keys: a key cap, then what it does. A key a click can press is a hit box.
                if (m.Hints.Count > 0) {
                    if (ablnPaint)
                        using (Pen pen = new Pen(Blend(clrFill, clrText, 0.12), 1F)) g.DrawLine(pen, ix, cy + adintDy, ix + iw, cy + adintDy);
                    cy += 8;
                    int intCapH = fntSmall.Height + 6;
                    int hx = ix, hy = cy;
                    foreach (cScreenMenuHint h in m.Hints) {
                        int kw = h.Keys.Length == 0 ? 0 : TextRenderer.MeasureText(g, h.Keys, fntSmallBold, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + 14;
                        int ww = h.Words.Length == 0 ? 0 : TextRenderer.MeasureText(g, h.Words, fntSmall, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + 4;
                        int tw = kw + (kw > 0 && ww > 0 ? 6 : 0) + ww;
                        if (hx > ix && hx + tw > ix + iw) { hx = ix; hy += intCapH + 6; }
                        Rectangle rcHint = new Rectangle(hx, hy, tw, intCapH);
                        if (alstHits != null && h.Send != null) { Hit hit = new Hit(); hit.Box = Rectangle.Inflate(rcHint, 3, 2); hit.Hint = h; alstHits.Add(hit); }
                        if (ablnPaint) {
                            bool blnHover = h == ahHover;
                            if (kw > 0) {
                                Rectangle rcCap = new Rectangle(hx, hy + adintDy, kw, intCapH);
                                Color clrCapBack = blnHover ? Blend(th.ButtonBack, clrAccent, 0.35) : th.ButtonBack;
                                using (GraphicsPath p = Rounded(rcCap, 5))
                                using (SolidBrush br = new SolidBrush(clrCapBack))
                                using (Pen pen = new Pen(Blend(th.Border, th.ButtonFore, 0.2), 1F)) {
                                    g.FillPath(br, p); g.DrawPath(pen, p);
                                    // a key's lower edge, as on a keyboard
                                    g.DrawLine(pen, rcCap.X + 3, rcCap.Bottom, rcCap.Right - 3, rcCap.Bottom);
                                }
                                TextRenderer.DrawText(g, h.Keys, fntSmallBold, rcCap, th.ButtonFore,
                                    TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                            }
                            if (ww > 0)
                                TextRenderer.DrawText(g, h.Words, fntSmall, new Rectangle(hx + tw - ww, hy + adintDy, ww + 2, intCapH),
                                    blnHover ? clrText : clrQuiet, TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                        }
                        hx += tw + 16;
                    }
                    cy = hy + intCapH + 2;
                }

                int intCard = cy + CNST_PAD - y;
                y += (ablnPaint ? Math.Max(20, aintCardHeight) : intCard) + 6;

                // Under the card: how to work it.
                string strHow = m.IsResult
                    ? "Type in the box below to go back to the conversation."
                    : "Click a row to pick it. While the box below is empty, the arrows, Enter, Esc, Tab and Space go to the pane. Typing in the box brings the conversation back.";
                y = Para(g, ablnPaint, strHow, fntSmall, clrQuiet, x0 + 4, y, w - 8, adintDy, tffWrap);
                return ablnPaint ? y - aarea.Y : (intCard << 16 | Math.Min(0xFFFF, y - aarea.Y));
            }
        }

        // The card's own height from a measuring pass (Layout returns it packed with the total).
        public static int CardHeight(int aintPacked) { return aintPacked >> 16; }
        public static int TotalHeight(int aintPacked) { return aintPacked & 0xFFFF; }

        private static int Para(Graphics g, bool ablnPaint, string astr, Font afnt, Color aclr, int ax, int ay, int aw, int adintDy, TextFormatFlags atff) {
            Size sz = TextRenderer.MeasureText(g, astr, afnt, new Size(aw, 0), atff);
            if (ablnPaint) TextRenderer.DrawText(g, astr, afnt, new Rectangle(ax, ay + adintDy, aw, sz.Height), aclr, atff);
            return ay + sz.Height;
        }

        private static Color Blend(Color a, Color b, double adblB) {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * adblB), (int)(a.G + (b.G - a.G) * adblB), (int)(a.B + (b.B - a.B) * adblB));
        }

        private static GraphicsPath Rounded(Rectangle arc, int aintRadius) {
            int d = Math.Max(2, Math.Min(aintRadius * 2, Math.Min(arc.Width, arc.Height)));
            GraphicsPath p = new GraphicsPath();
            p.AddArc(arc.X, arc.Y, d, d, 180, 90);
            p.AddArc(arc.Right - d, arc.Y, d, d, 270, 90);
            p.AddArc(arc.Right - d, arc.Bottom - d, d, d, 0, 90);
            p.AddArc(arc.X, arc.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}

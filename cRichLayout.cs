using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // Story 7096, round two (Tony: "When put in the upper pane, it should show as the formatting, and not as
    // markdown, the way notes do in view mode and edit mode."): lays formatted paragraphs (cRichFormat) out
    // for the conversation view, word by word, wrapping at a width: bold, italic and underline in their own
    // fonts, a list line indented with its bullet or number before it (a list starts one step in, as in the
    // compose box). Layout measures; Draw paints what Layout placed.
    internal static class cRichLayout {

        internal sealed class Piece {
            public string    Text;
            public FontStyle Style;
            public int       X, Y;
        }

        internal sealed class Laid {
            public readonly List<Piece> Pieces  = new List<Piece>();
            public readonly List<Piece> Markers = new List<Piece>();   // bullets and numbers
            public Size Size;
        }

        private const TextFormatFlags FLAGS = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        private static readonly string BULLET = ((char)0x2022).ToString();

        private static readonly Dictionary<string, Font> mdicFonts = new Dictionary<string, Font>();

        // One font per face, size and style, kept for the life of the dock (a handful at most).
        public static Font FontFor(Font abase, FontStyle astyle) {
            if (astyle == FontStyle.Regular) return abase;
            string strKey = abase.Name + "|" + abase.SizeInPoints + "|" + (int)abase.Style + "|" + (int)astyle;
            Font f;
            lock (mdicFonts) {
                if (!mdicFonts.TryGetValue(strKey, out f)) {
                    f = new Font(abase, abase.Style | astyle);
                    mdicFonts[strKey] = f;
                }
            }
            return f;
        }

        // Measured on the view's own Graphics: without one, TextRenderer ignores NoPadding and adds about
        // 7 pixels to every word (found 2026-12-14: the words stood apart and a colon stood off its word).
        private static int Width(Graphics ag, string astr, Font afnt) {
            return TextRenderer.MeasureText(ag, astr, afnt, Size.Empty, FLAGS).Width;
        }

        // The step one list level takes, from the font, so it follows the zoom and the screen's scaling.
        private static int Step(Graphics ag, Font afnt) { return Math.Max(12, Width(ag, "MMM", afnt) * 2 / 3); }

        public static Laid Layout(Graphics ag, List<cFmtPara> alst, Font afnt, int aintMaxWidth) {
            Laid laid = new Laid();
            int intLineH = afnt.Height;
            int intStep  = Step(ag, afnt);
            int intSpace = Math.Max(2, Width(ag, "a a", afnt) - Width(ag, "aa", afnt));
            int y = 0, intRight = 0;
            int[] aintCount = new int[cRichFormat.CNST_MAX_LEVEL + 2];
            foreach (cFmtPara para in alst) {
                int intLeft = 0;
                if (para.List == cFmtPara.LIST_NONE) {
                    Array.Clear(aintCount, 0, aintCount.Length);
                } else {
                    int intLevel = Math.Max(0, Math.Min(cRichFormat.CNST_MAX_LEVEL, para.Level));
                    for (int k = intLevel + 1; k < aintCount.Length; k++) aintCount[k] = 0;
                    string strMark;
                    if (para.List == cFmtPara.LIST_NUMBER) {
                        aintCount[intLevel] = para.Number > 0 ? para.Number : aintCount[intLevel] + 1;   // Story 7106: the number written
                        strMark = aintCount[intLevel] + ".";
                    }
                    else { aintCount[intLevel] = 0; strMark = BULLET; }
                    intLeft = intStep * (intLevel + cRichFormat.CNST_LIST_FIRST_STEPS);
                    Piece mk = new Piece();
                    mk.Text = strMark;
                    mk.X = Math.Max(0, intLeft - intStep / 3 - Width(ag, strMark, afnt));
                    mk.Y = y;
                    laid.Markers.Add(mk);
                }
                int x = intLeft;
                foreach (cFmtRun r in para.Runs) {
                    FontStyle st = (r.Bold ? FontStyle.Bold : 0) | (r.Italic ? FontStyle.Italic : 0) | (r.Underline ? FontStyle.Underline : 0);
                    Font f = FontFor(afnt, st);
                    foreach (string tok in Tokens(r.Text)) {
                        if (tok == "\n") { y += intLineH; x = intLeft; continue; }
                        bool blnSpace = tok[0] == ' ' || tok[0] == '\t';
                        if (blnSpace) {
                            if (x == intLeft) continue;   // no spaces at the start of a wrapped line
                            int w = tok[0] == '\t' ? intSpace * 4 : intSpace * tok.Length;
                            // An underlined run underlines its spaces too.
                            if (r.Underline) AddPiece(laid, new string(' ', tok[0] == '\t' ? 4 : tok.Length), st, x, y);
                            x += w;
                            continue;
                        }
                        int wWord = Width(ag, tok, f);
                        if (x + wWord > aintMaxWidth && x > intLeft) { y += intLineH; x = intLeft; }
                        AddPiece(laid, tok, st, x, y);
                        x += wWord;
                        if (x > intRight) intRight = x;
                    }
                }
                y += intLineH;
            }
            laid.Size = new Size(Math.Min(aintMaxWidth, Math.Max(intRight, 1)), Math.Max(y, intLineH));
            return laid;
        }

        private static void AddPiece(Laid alaid, string astrText, FontStyle astyle, int x, int y) {
            Piece p = new Piece();
            p.Text = astrText; p.Style = astyle; p.X = x; p.Y = y;
            alaid.Pieces.Add(p);
        }

        // Words, runs of spaces, tabs and line breaks, in order.
        private static IEnumerable<string> Tokens(string astr) {
            StringBuilder sb = new StringBuilder();
            int intKind = -1;   // 0 word, 1 space, 2 tab
            foreach (char c in astr ?? "") {
                if (c == '\n' || c == '\r') {
                    if (sb.Length > 0) { yield return sb.ToString(); sb.Length = 0; }
                    if (c == '\n') yield return "\n";
                    intKind = -1;
                    continue;
                }
                int k = c == ' ' ? 1 : c == '\t' ? 2 : 0;
                if (k != intKind && sb.Length > 0) { yield return sb.ToString(); sb.Length = 0; }
                intKind = k;
                sb.Append(c);
            }
            if (sb.Length > 0) yield return sb.ToString();
        }

        public static void Draw(Graphics g, Laid alaid, Font afnt, Point aptOrigin, Color aclr) {
            foreach (Piece mk in alaid.Markers)
                TextRenderer.DrawText(g, mk.Text, afnt, new Point(aptOrigin.X + mk.X, aptOrigin.Y + mk.Y), aclr, FLAGS);
            foreach (Piece p in alaid.Pieces)
                TextRenderer.DrawText(g, p.Text, FontFor(afnt, p.Style), new Point(aptOrigin.X + p.X, aptOrigin.Y + p.Y), aclr, FLAGS);
        }

        // The paragraphs of a prompt to draw formatted, or null when it has no formatting (or would not come back
        // exactly as written): then the view draws it as plain text, as it always has.
        public static List<cFmtPara> ParasFor(string astrText) {
            if (String.IsNullOrEmpty(astrText) || (astrText.IndexOf('*') < 0 && astrText.IndexOf("<u>", StringComparison.Ordinal) < 0
                && astrText.IndexOf("- ", StringComparison.Ordinal) < 0 && astrText.IndexOf(". ", StringComparison.Ordinal) < 0)) return null;
            List<cFmtPara> lst = cRichFormat.FromMarkdown(astrText);
            return lst != null && cRichFormat.HasFormatting(lst) ? lst : null;
        }

        // Story 7106 (asked for: "if popup would show a bullet, then I should see a bullet in the bubble"): any
        // message, the agent's answers included, drawn the way the Popup draws it: read as markdown for
        // display (ForDisplay), never ParasFor, which takes a line it does not know ("## x", "  - y") as
        // plain text and so lets marks through. Null when there is nothing to format: the view then draws
        // the plain text, as it always has.
        public static List<cFmtPara> DisplayParasFor(string astrText) {
            if (String.IsNullOrEmpty(astrText)) return null;
            List<cFmtPara> lst = cRichFormat.ForDisplay(astrText);
            if (cRichFormat.HasFormatting(lst)) return lst;
            // Only code, a table or a rule: still drawn this way when it changed what shows (ticks, pipes, fences).
            return cRichFormat.ToMarkdown(lst) == cRichFormat.Normalize(astrText).TrimEnd() ? null : lst;
        }
    }
}

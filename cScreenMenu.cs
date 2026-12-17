using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentDockStandalone {

    // One row of a menu a slash command shows (Story 7111).
    internal sealed class cScreenMenuRow {
        public string Label  = "";
        public string Detail = "";     // the columns after the label, or the line under it (/resume)
        public string Number;          // "1" in a numbered list, else null
        public bool   IsCursor;        // the row the agent's cursor is on
        public bool   IsChecked;       // a check mark before it (on, current, connected)
        public bool   MoreBelow;       // the agent marks it: more rows follow below it
        public bool   IsMore;          // not a row: "31 more" (MoreText)
        public bool   IsHeader;        // not a row: a group's name (/mcp "Other MCPs"), the cursor skips it
        public string MoreText = "";
    }

    // One key in the hint line under a menu ("enter to resume"): the key, what it does, and what
    // to type into the pane when it is clicked (null: shown only).
    internal sealed class cScreenMenuHint {
        public string Keys  = "";
        public string Words = "";
        public string Send;
    }

    // A menu or a command's answer read off an agent's screen (Story 7111, asked: "when I say
    // /resume and other slash commands, the options are presented in a non cosmetic way"). The
    // agent draws its menus in the terminal with box lines, arrows and spaces. The compose box
    // used to show those lines as they are, in a fixed-width font. This reads them into parts
    // (title, tabs, search, rows with their details, notes, keys) so the conversation view can
    // draw them as a card, and a row can be clicked. Null when the screen holds no menu.
    //
    // The shapes, read from Claude Code 2.1.341:
    //   "  Resume session (1 of 50)"              title (tabs follow it, 2+ spaces apart: /config)
    //   "  Choose the text style ..."             a line under the title
    //   "  <search glyph> type to search"         the search line (or the same inside a box)
    //   "  <cursor> Fix the login bug"            the row the cursor is on
    //   "    19 seconds ago . main . 1.2MB"       under a /resume row: its details
    //   "    <check> claude.ai Gmail   31 tools"  a row, checked, with a second column
    //   "  <down arrow> 31 more"                  more rows below
    //   "  Learn more: https://..."               a note after the rows
    //   "  space to preview . enter to resume ... esc to close"   the keys, may wrap to two lines
    internal sealed class cScreenMenu {

        internal const char CH_CURSOR  = (char)0x276F;
        internal const char CH_RULE    = (char)0x2500;
        internal const char CH_DASH    = (char)0x254C;
        internal const char CH_SEARCH  = (char)0x2315;
        internal const char CH_CHECK   = (char)0x2714;
        internal const char CH_CHECK2  = (char)0x2713;
        internal const char CH_DOWN    = (char)0x2193;
        internal const char CH_UP      = (char)0x2191;
        internal const char CH_TRI     = (char)0x25B8;
        internal const char CH_SUB     = (char)0x203A;
        internal const char CH_DOT     = (char)0x00B7;
        internal const char CH_RESULT  = (char)0x23BF;
        internal const char CH_VBAR    = (char)0x2502;
        internal const char CH_VBAR2   = (char)0x2503;
        internal const char CH_ELLIPS  = (char)0x2026;

        public string Command = "";                          // what was sent ("/resume")
        public string Title   = "";
        public readonly List<string> Tabs    = new List<string>();
        public readonly List<string> Lines   = new List<string>();   // under the title, before the rows
        public string Search;                                // the search line's text, or null
        public readonly List<cScreenMenuRow> Rows = new List<cScreenMenuRow>();
        public readonly List<string> Preview = new List<string>();   // a sample between dashed rules (/theme)
        public readonly List<string> Notes   = new List<string>();   // after the rows
        public readonly List<cScreenMenuHint> Hints = new List<cScreenMenuHint>();

        // A command that answered with text and no menu ("/agents", "/output-style").
        public bool IsResult;
        public readonly List<string> Result = new List<string>();

        // The index in Rows of the cursor's row, or -1.
        public int CursorIndex {
            get { for (int i = 0; i < Rows.Count; i++) if (Rows[i].IsCursor) return i; return -1; }
        }

        // Rows a click can pick (every row but the "N more" lines), with their index in Rows.
        public int PickIndex(int aintRow) {
            int n = 0;
            for (int i = 0; i < Rows.Count; i++) {
                if (Rows[i].IsMore || Rows[i].IsHeader) continue;
                if (i == aintRow) return n;
                n++;
            }
            return -1;
        }

        // Everything drawn, as one string: the view redraws only when it changes.
        public string Signature {
            get {
                StringBuilder sb = new StringBuilder();
                sb.Append(Command).Append('|').Append(Title).Append('|').Append(String.Join("/", Tabs.ToArray()))
                  .Append('|').Append(String.Join("/", Lines.ToArray())).Append('|').Append(Search).Append('|');
                foreach (cScreenMenuRow r in Rows)
                    sb.Append(r.Label).Append('~').Append(r.Detail).Append('~').Append(r.IsCursor ? "C" : "")
                      .Append(r.IsChecked ? "K" : "").Append(r.MoreBelow ? "M" : "").Append(r.MoreText).Append(';');
                sb.Append('|').Append(String.Join("/", Preview.ToArray())).Append('|').Append(String.Join("/", Notes.ToArray()));
                foreach (cScreenMenuHint h in Hints) sb.Append(h.Keys).Append(h.Words);
                sb.Append('|').Append(String.Join("/", Result.ToArray()));
                return sb.ToString();
            }
        }

        private static readonly Regex RX_NUMBER = new Regex(@"^(\d{1,2})[.)]\s+(.*)$");
        private static readonly Regex RX_MORE   = new Regex(@"^\d+\s+more\b", RegexOptions.IgnoreCase);
        private static readonly Regex RX_META   = new Regex(@"\b(ago|just now|yesterday)\b", RegexOptions.IgnoreCase);
        private static readonly Regex RX_COLS   = new Regex(@"\s{2,}");

        // The menu on the screen, or the command's answer, or null.
        public static cScreenMenu Parse(string[] aastrLines, string astrCommand) {
            if (aastrLines == null) return null;
            string[] a = new string[aastrLines.Length];
            for (int i = 0; i < a.Length; i++) a[i] = Unframe((aastrLines[i] ?? "").TrimEnd());
            cScreenMenu m = ParseMenu(a);
            if (m == null) m = ParseResult(a, astrCommand);
            if (m != null) m.Command = (astrCommand ?? "").Trim();
            return m;
        }

        // Copilot draws its lists inside heavy side bars: drop them, keep the indent.
        private static string Unframe(string astr) {
            string t = astr.TrimStart();
            if (t.Length > 0 && t[0] == CH_VBAR2) {
                int intAt = astr.IndexOf(CH_VBAR2);
                astr = astr.Substring(0, intAt) + " " + astr.Substring(intAt + 1);
                astr = astr.TrimEnd().TrimEnd(CH_VBAR2).TrimEnd();
            }
            return astr;
        }

        // A key named and what it does: "esc to close", "ctrl+a to show all". The line may end
        // anywhere, even between "esc to" and "close" (a pane of 62 columns did exactly that, and
        // no menu was found), so "to" may end the line.
        private static readonly Regex RX_KEY_TO = new Regex(
            @"(^|[\s\u00B7])(esc|enter|space|tab|shift\+tab|ctrl\+[a-z]|[\u2190-\u2193/]+)\s+to(\s|$)",
            RegexOptions.IgnoreCase);

        // Story 7111, for GitHub Copilot CLI (no menu of it seen yet; its question form reads
        // "enter accept, tab next, ctrl+d decline, esc clear"): a line naming two or more keys is a
        // key line too, whatever joins them.
        private static readonly Regex RX_KEY_NAME = new Regex(
            @"(^|[\s\u00B7\u2022,|(])(esc|escape|enter|return|tab|space|shift\+tab|ctrl\+[a-z]|[\u2190-\u2193]+|[\u2190-\u2193]/[\u2190-\u2193])(?=$|[\s,|)\u00B7\u2022])",
            RegexOptions.IgnoreCase);

        private static readonly Regex RX_ESC_ENTER = new Regex(@"(^|[^a-z])(esc|escape|enter|return)([^a-z]|$)", RegexOptions.IgnoreCase);

        private static bool IsHint(string astr) {
            string s = astr.ToLowerInvariant();
            if (s.IndexOf("esc to interrupt") >= 0) return false;
            // ... and one of them is Esc or Enter: every menu offers one, and an idle footer such as
            // "(shift+tab to cycle) . <- for agents" does not.
            if (RX_KEY_NAME.Matches(s).Count >= 2 && RX_ESC_ENTER.IsMatch(s)) return true;
            return RX_KEY_TO.IsMatch(s) || s.IndexOf("to navigate") >= 0
                || s.IndexOf("enter accept") >= 0 || s.IndexOf("esc cancel") >= 0 || s.IndexOf("to select") >= 0
                || (s.IndexOf("to switch") >= 0 && s.IndexOf(CH_DOT) >= 0);
        }

        internal static bool IsRule(string at) {
            string t = at.Trim();
            if (t.Length < 6) return false;
            foreach (char c in t) if (c != CH_RULE && c != (char)0x2501 && c != (char)0x2550) return false;
            return true;
        }

        private static bool IsDashedRule(string at) {
            string t = at.Trim();
            if (t.Length < 6) return false;
            foreach (char c in t) if (c != CH_DASH && c != (char)0x2504 && c != (char)0x2508) return false;
            return true;
        }

        private static bool IsBoxEdge(string at) {
            string t = at.Trim();
            if (t.Length == 0) return false;
            char c = t[0];
            // Copilot CLI draws its box with half blocks: a top edge of U+257B then U+2584s, a bottom
            // edge of U+2579 then U+2580s (Story 7111).
            return c == (char)0x256D || c == (char)0x2570 || c == (char)0x250C || c == (char)0x2514
                || c == (char)0x257B || c == (char)0x2579 || c == (char)0x2584 || c == (char)0x2580;
        }

        private static int Indent(string astr) {
            int n = 0;
            while (n < astr.Length && astr[n] == ' ') n++;
            return n;
        }

        // A command's echo in the history ("<cursor> /resume"), at the left edge. A menu row whose
        // name starts with "/" (a /resume session named by its first command, "  <cursor> /agents")
        // is indented, and is not one: taking it for the echo cut the menu above its rows.
        private static bool IsEcho(string at) {
            if (Indent(at) > 1) return false;
            string t = at.Trim();
            return t.Length > 2 && (t[0] == CH_CURSOR || t[0] == '>') && t.Substring(1).TrimStart().StartsWith("/");
        }

        // A menu this reader cannot read row by row (a GitHub Copilot CLI screen whose shape is not
        // known yet): the lines between the rule (or the command's echo) above its key line and that
        // key line, with box borders taken off, and its keys. Shown as a card the arrows, Enter and
        // Esc work, rather than nothing. Null when the screen has no key line.
        public bool IsLoose;

        public static cScreenMenu ParseLoose(string[] aastrLines, string astrCommand) {
            if (aastrLines == null) return null;
            string[] a = new string[aastrLines.Length];
            for (int i = 0; i < a.Length; i++) a[i] = Unframe((aastrLines[i] ?? "").TrimEnd());
            int intFoot = -1, intSeen = 0;
            for (int i = a.Length - 1; i >= 0 && intSeen < 6; i--) {
                if (a[i].Trim().Length == 0) continue;
                intSeen++;
                if (IsHint(a[i])) { intFoot = i; break; }
            }
            if (intFoot < 0) return null;
            int intTop = intFoot;
            while (intTop > 0 && !IsRule(a[intTop - 1]) && !IsEcho(a[intTop - 1]) && intFoot - intTop < 30) intTop--;
            cScreenMenu m = new cScreenMenu();
            m.IsLoose = true;
            m.Command = (astrCommand ?? "").Trim();
            ReadHints(a[intFoot].Trim(), m.Hints);
            for (int i = intTop; i < intFoot; i++) {
                string t = a[i].Trim().Trim((char)0x2502, (char)0x2503, (char)0x256D, (char)0x256E, (char)0x2570, (char)0x256F,
                    (char)0x2584, (char)0x2580, (char)0x257B, (char)0x2579).Trim();
                if (t.Length == 0 || IsRule(t)) continue;
                if (m.Title.Length == 0) m.Title = t; else m.Lines.Add(t);
            }
            if (m.Title.Length == 0) return null;
            return m;
        }

        // The command of the last echo on the screen ("/resume"), or "" when none shows.
        public static string LastEcho(string[] aastrLines) {
            if (aastrLines == null) return "";
            for (int i = aastrLines.Length - 1; i >= 0; i--) {
                string s = (aastrLines[i] ?? "").TrimEnd();
                if (!IsEcho(s)) continue;
                string t = s.Trim().Substring(1).Trim();
                int intSp = t.IndexOf(' ');
                return intSp > 0 ? t.Substring(0, intSp) : t;
            }
            return "";
        }

        private static cScreenMenu ParseMenu(string[] a) {
            // The keys line: the lowest line naming keys, among the last few lines with text.
            int intFoot = -1, intSeen = 0;
            for (int i = a.Length - 1; i >= 0 && intSeen < 6; i--) {
                if (a[i].Trim().Length == 0) continue;
                intSeen++;
                if (IsHint(a[i])) { intFoot = i; break; }
            }
            if (intFoot < 0) return null;
            // The rest of a wrapped key line under it ("close"): lines at its indent, to the end.
            int intFootEnd = intFoot;
            while (intFootEnd + 1 < a.Length && a[intFootEnd + 1].Trim().Length > 0 && !IsRule(a[intFootEnd + 1])
                   && Indent(a[intFootEnd + 1]) == Indent(a[intFoot])) intFootEnd++;
            // A narrow pane wraps the keys over several lines, and a piece ("projects . ctrl+b to
            // only show current") may name no key word itself: a line at the key line's indent
            // holding a separator dot belongs to it too.
            int intFootTop = intFoot;
            while (intFootTop > 0) {
                string strUp = a[intFootTop - 1];
                if (strUp.Trim().Length == 0 || strUp.IndexOf(CH_CURSOR) >= 0 || IsRule(strUp)) break;
                bool blnSameIndent = Indent(strUp) == Indent(a[intFootTop]);
                if (blnSameIndent && (strUp.IndexOf(" " + CH_DOT + " ") >= 0 || strUp.IndexOf(" " + (char)0x2022 + " ") >= 0
                    || (strUp.IndexOf(", ") >= 0 && RX_KEY_NAME.IsMatch(strUp.ToLowerInvariant())))) intFootTop--;
                else break;
            }
            // The menu starts under the rule (or the command's echo) above it.
            int intTop = intFootTop;
            while (intTop > 0) {
                string s = a[intTop - 1];
                if (IsRule(s) || IsEcho(s)) break;
                intTop--;
            }
            List<string> lst = new List<string>();
            for (int i = intTop; i < intFootTop; i++) if (a[i].Trim().Length > 0) lst.Add(a[i]);
            if (lst.Count == 0) return null;

            cScreenMenu m = new cScreenMenu();
            StringBuilder sbFoot = new StringBuilder();
            for (int i = intFootTop; i <= intFootEnd; i++) sbFoot.Append(' ').Append(a[i].Trim());
            ReadHints(sbFoot.ToString(), m.Hints);

            int b = Indent(lst[0]);
            int k = 0;
            string strFirst = lst[0].Trim();
            if (strFirst.Length > 0 && strFirst[0] != CH_CURSOR && strFirst.IndexOf(CH_SEARCH) < 0 && !IsBoxEdge(strFirst)) {
                string[] parts = RX_COLS.Split(strFirst);
                bool blnTabs = parts.Length > 1;
                foreach (string p in parts) if (p.Length > 24) blnTabs = false;
                m.Title = blnTabs ? parts[0] : strFirst;
                if (blnTabs) for (int j = 1; j < parts.Length; j++) m.Tabs.Add(parts[j]);
                k = 1;
            }
            bool blnPreview = false, blnAfterPreview = false;
            for (; k < lst.Count; k++) {
                string s = lst[k];
                string t = s.Trim();
                if (IsDashedRule(t)) { blnPreview = !blnPreview; blnAfterPreview = true; continue; }
                if (blnPreview) { m.Preview.Add(s.Length > b ? s.Substring(b) : t); continue; }
                if (blnAfterPreview) { m.Notes.Add(t); continue; }
                if (IsBoxEdge(t)) continue;
                int intSearch = t.IndexOf(CH_SEARCH);
                if (intSearch >= 0 && m.Rows.Count == 0) {
                    m.Search = t.Substring(intSearch + 1).Trim().Trim(CH_VBAR).Trim();
                    continue;
                }
                int ind = Indent(s);
                char c = s.Length > b ? s[b] : ' ';
                if (ind <= b && c != CH_CURSOR && c != CH_DOWN && c != CH_UP && c != '>') {
                    if (m.Rows.Count == 0) m.Lines.Add(t); else m.Notes.Add(t);
                    continue;
                }
                string strRest = s.Length > b + 1 ? s.Substring(b + 1) : "";
                if (c == CH_DOWN || c == CH_UP) {
                    string strMore = strRest.Trim();
                    if (RX_MORE.IsMatch(strMore) || strMore.Length == 0) {
                        cScreenMenuRow more = new cScreenMenuRow();
                        more.IsMore = true;
                        more.MoreText = (c == CH_DOWN ? "More below" : "More above") + (strMore.Length > 0 ? ": " + strMore : "");
                        m.Rows.Add(more);
                        continue;
                    }
                }
                bool blnCursor = c == CH_CURSOR || (c == '>' && strRest.StartsWith(" "));
                string strText = strRest.Trim();
                // GitHub Copilot CLI's pickers (/resume in 1.0.108, Story 7111) put the cursor a
                // column further in than Claude Code: "   <cursor> <dot> name (main)   <dot>   1h ago".
                if (!blnCursor && strText.Length > 1 && (strText[0] == CH_CURSOR || strText[0] == (char)0x203A) && strText[1] == ' ') {
                    blnCursor = true;
                    strText = strText.Substring(1).Trim();
                }
                if (strText.Length > 1 && (strText[0] == CH_DOWN || strText[0] == CH_UP) && RX_MORE.IsMatch(strText.Substring(1).Trim())) {
                    cScreenMenuRow more = new cScreenMenuRow();
                    more.IsMore = true;
                    more.MoreText = (strText[0] == CH_DOWN ? "More below" : "More above") + ": " + strText.Substring(1).Trim();
                    m.Rows.Add(more);
                    continue;
                }
                // /resume: the line under a session's name holds its details.
                if (!blnCursor && c == ' ' && m.Rows.Count > 0 && RX_META.IsMatch(strText) && strText.IndexOf(CH_DOT) >= 0) {
                    cScreenMenuRow prev = m.Rows[m.Rows.Count - 1];
                    if (!prev.IsMore && prev.Detail.Length == 0) { prev.Detail = strText; continue; }
                }
                cScreenMenuRow r = new cScreenMenuRow();
                r.IsCursor  = blnCursor;
                r.MoreBelow = c == CH_DOWN;
                if (strText.Length > 0 && (strText[0] == CH_CHECK || strText[0] == CH_CHECK2)) {
                    r.IsChecked = true;
                    strText = strText.Substring(1).Trim();
                }
                Match mn = RX_NUMBER.Match(strText);
                if (mn.Success) { r.Number = mn.Groups[1].Value; strText = mn.Groups[2].Value.Trim(); }
                if (strText.Length > 0 && strText[0] == CH_TRI) strText = strText.Substring(1).Trim();
                // A check mark after the label ("Opus 5.5 <check>") is the current one.
                int intTick = strText.IndexOf(CH_CHECK);
                if (intTick > 0) { r.IsChecked = true; strText = strText.Remove(intTick, 1); }
                // A status mark before the name (Copilot: a dot or circle) is not part of it.
                strText = WithoutMark(strText.Trim());
                string[] cols = RX_COLS.Split(strText.Trim());
                r.Label = cols[0].Trim();
                List<string> lstDetail = new List<string>();
                for (int j = 1; j < cols.Length; j++) {
                    string d = cols[j].Trim().TrimEnd(CH_SUB).Trim();
                    if (d.Length > 0 && !IsMark(d)) lstDetail.Add(d);
                }
                r.Detail = String.Join("   ", lstDetail.ToArray());
                m.Rows.Add(r);
            }
            // A group's name among rows with details or checks (/mcp: "claude.ai", "Other MCPs"):
            // no check, no detail, not the cursor, while most rows have one.
            // Also /resume's project name ("neutral") over its sessions: a row with no details, not
            // the cursor, right above a row that has details, while most rows have details. A last
            // row with no details (/memory "Open auto-memory folder") is a real row.
            int intMarked = 0, intRows = 0;
            foreach (cScreenMenuRow r in m.Rows) {
                if (r.IsMore) continue;
                intRows++;
                if (r.Detail.Length > 0) intMarked++;
            }
            if (intMarked >= 1 && intMarked * 2 >= intRows)
                for (int i = 0; i < m.Rows.Count; i++) {
                    cScreenMenuRow r = m.Rows[i];
                    if (r.IsMore || r.IsChecked || r.IsCursor || r.Detail.Length > 0 || r.Number != null) continue;
                    cScreenMenuRow next = null;
                    for (int j = i + 1; j < m.Rows.Count && next == null; j++) if (!m.Rows[j].IsMore) next = m.Rows[j];
                    if (next != null && next.Detail.Length > 0) r.IsHeader = true;
                }
            // A table's column names over its rows (Copilot /resume: "Session  Status  Last updated
            // Created"): the first row, three or more columns of words with no digit, not the cursor,
            // followed by rows. Shown as nothing to pick.
            for (int i = 0; i < m.Rows.Count; i++) {
                cScreenMenuRow r = m.Rows[i];
                if (r.IsMore) continue;
                if (!r.IsCursor && r.Number == null && !r.IsChecked && i + 1 < m.Rows.Count
                    && (r.Label + " " + r.Detail).IndexOfAny("0123456789".ToCharArray()) < 0
                    && RX_COLS.Split((r.Label + "   " + r.Detail).Trim()).Length >= 3) r.IsHeader = true;
                break;
            }
            // Two cursors (/memory marks a setting with the same glyph): the last is the cursor.
            int intLast = -1;
            for (int i = 0; i < m.Rows.Count; i++) if (m.Rows[i].IsCursor) intLast = i;
            for (int i = 0; i < m.Rows.Count; i++) m.Rows[i].IsCursor = i == intLast;
            // No row read: not a menu this reader understands. The terminal's own lines show instead.
            if (m.Rows.Count == 0) return null;
            return m;
        }

        // "space to preview . enter to resume . esc to close" (Claude Code) or
        // "select . enter accept . esc cancel" (Copilot CLI): one hint per part.
        private static void ReadHints(string astrFoot, List<cScreenMenuHint> alst) {
            foreach (string p in astrFoot.Split(new char[] { CH_DOT, (char)0x2022, ',' })) {
                string s = p.Trim();
                if (s.Length == 0) continue;
                cScreenMenuHint h = new cScreenMenuHint();
                int intTo = s.IndexOf(" to ", StringComparison.OrdinalIgnoreCase);
                if (intTo > 0) { h.Keys = s.Substring(0, intTo).Trim(); h.Words = s.Substring(intTo + 4).Trim(); }
                else {
                    int intSp = s.IndexOf(' ');
                    string strKey = intSp > 0 ? s.Substring(0, intSp) : s;
                    if (KeySend(strKey) != null || strKey.IndexOf('/') > 0 || IsArrows(strKey)) { h.Keys = strKey; h.Words = intSp > 0 ? s.Substring(intSp + 1).Trim() : ""; }
                    else { h.Keys = ""; h.Words = s; }
                }
                h.Send = KeySend(h.Keys);
                h.Keys = KeyWords(h.Keys);
                alst.Add(h);
            }
        }

        // A one-character status mark (a dot, a circle, a star, a square) that is not a word.
        private static bool IsMark(string astr) {
            if (astr == null || astr.Length != 1) return false;
            char c = astr[0];
            return (c >= (char)0x25A0 && c <= (char)0x25FF) || (c >= (char)0x2600 && c <= (char)0x27BF)
                || c == (char)0x2022 || c == (char)0x00B7 || c == '*';
        }

        // The name without a status mark in front of it ("<dot> x (main)" -> "x (main)").
        private static string WithoutMark(string astr) {
            if (astr.Length > 2 && astr[1] == ' ' && IsMark(astr.Substring(0, 1))) return astr.Substring(2).Trim();
            return astr;
        }

        // "U+2191U+2193", "U+2190/U+2192": arrow keys named in a key line.
        private static bool IsArrows(string astr) {
            if (String.IsNullOrEmpty(astr)) return false;
            foreach (char c in astr) if ((c < (char)0x2190 || c > (char)0x2193) && c != '/') return false;
            return true;
        }

        // What to type for a key named in a hint, or null when a click should not press it.
        internal static string KeySend(string astrKey) {
            string k = (astrKey ?? "").Trim().ToLowerInvariant();
            switch (k) {
                case "enter": case "return": return "\r";
                case "esc": case "escape":   return "\u001b";
                case "space":                return " ";
                case "tab":                  return "\t";
                case "shift+tab":            return "\u001b[Z";
            }
            if (k.Length == 6 && k.StartsWith("ctrl+") && k[5] >= 'a' && k[5] <= 'z') return ((char)(k[5] - 'a' + 1)).ToString();
            if (k.Length == 1 && k[0] >= 'a' && k[0] <= 'z') return k;
            return null;
        }

        // "ctrl+a" -> "Ctrl+A", "esc" -> "Esc".
        private static string KeyWords(string astrKey) {
            string k = (astrKey ?? "").Trim();
            if (k.Length == 0) return k;
            string[] parts = k.Split('+');
            for (int i = 0; i < parts.Length; i++) {
                string p = parts[i];
                if (p.Length == 1) parts[i] = p.ToUpperInvariant();
                else if (p.Length > 1 && Char.IsLetter(p[0])) parts[i] = Char.ToUpperInvariant(p[0]) + p.Substring(1);
            }
            return String.Join("+", parts);
        }

        // A command that answered in text: the lines after its echo that start with the answer
        // mark, and the lines indented under them, up to the next rule or prompt.
        private static cScreenMenu ParseResult(string[] a, string astrCommand) {
            string strCmd = (astrCommand ?? "").Trim();
            int intSp = strCmd.IndexOf(' ');
            if (intSp > 0) strCmd = strCmd.Substring(0, intSp);
            if (strCmd.Length < 2) return null;
            int intEcho = -1;
            for (int i = a.Length - 1; i >= 0; i--) {
                string t = a[i].Trim();
                if (IsEcho(t) && t.Substring(1).TrimStart().StartsWith(strCmd, StringComparison.OrdinalIgnoreCase)) { intEcho = i; break; }
            }
            if (intEcho < 0) return null;
            cScreenMenu m = new cScreenMenu();
            int intBase = -1;
            for (int i = intEcho + 1; i < a.Length; i++) {
                string s = a[i];
                string t = s.Trim();
                if (t.Length == 0) { if (m.Result.Count > 0) m.Result.Add(""); continue; }
                if (IsRule(t) || IsEcho(t) || t[0] == CH_CURSOR) break;
                if (intBase < 0) {
                    int intMark = s.IndexOf(CH_RESULT);
                    if (intMark < 0) return null;
                    string strAfter = s.Substring(intMark + 1);
                    intBase = intMark + 1 + Indent(strAfter);
                    m.Result.Add(strAfter.Trim());
                    continue;
                }
                m.Result.Add(Indent(s) >= intBase ? s.Substring(intBase) : t);
            }
            while (m.Result.Count > 0 && m.Result[m.Result.Count - 1].Length == 0) m.Result.RemoveAt(m.Result.Count - 1);
            if (m.Result.Count == 0) return null;
            m.IsResult = true;
            m.Title = strCmd;
            return m;
        }
    }
}

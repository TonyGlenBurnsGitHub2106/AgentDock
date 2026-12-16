using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentDockStandalone {

    // Story 7096 (Tony: "Can we also add the same kind of formatting options that notes has in echo to
    // the compose box? I would want this so if I want to later copy and send somewhere else, it is
    // well formatted."): the formatting the compose box keeps, and the ways in and out of it.
    //
    // Like Echo's notes (Stories 6958 / 6959), what you see is formatted (bold looks bold, a bullet is
    // a bullet) and what goes to the agent is markdown: **bold**, *italic*, "- " bullets, "1. " numbers,
    // four spaces a level, and <u>underline</u> (markdown has no underline of its own; every agent reads the
    // tag). The kinds kept are only those: bold, italic, underline, bulleted and numbered lists, and list levels. Everything else a paste brings (fonts, colors, sizes, tables) is dropped.
    //
    //   FromRtf       the rich text box's own RTF (RichEdit writes a small regular dialect) -> paragraphs
    //   ToMarkdown    paragraphs -> what the agent is sent
    //   FromMarkdown  markdown -> paragraphs, or null when the text would not come back exactly the
    //                 same (then it is shown as plain text, so a prompt is never changed by being shown)
    //   ToRtf         paragraphs -> RTF for the box (a paste, a prompt brought back with Up)
    //   FromHtml      a copy from a web page, Outlook, Teams or Word (the clipboard's HTML) -> paragraphs
    //   ToHtml        paragraphs -> HTML for the clipboard, so Outlook, Teams, Gmail or Word keep the look
    internal sealed class cFmtRun {
        public string Text = "";
        public bool   Bold;
        public bool   Italic;
        public bool   Underline;   // Story 7096, round two: Ctrl+U
    }

    internal sealed class cFmtPara {
        public const int LIST_NONE   = 0;
        public const int LIST_BULLET = 1;
        public const int LIST_NUMBER = 2;

        public int List;                          // LIST_*
        public int Level;                         // 0 = top; lists only
        public int Number;                        // Story 7106: the number written ("3."), 0 = count them; display only
        public List<cFmtRun> Runs = new List<cFmtRun>();

        public string PlainText {
            get {
                StringBuilder sb = new StringBuilder();
                foreach (cFmtRun r in Runs) sb.Append(r.Text);
                return sb.ToString();
            }
        }

        public void Add(string astrText, bool ablnBold, bool ablnItalic) { Add(astrText, ablnBold, ablnItalic, false); }

        public void Add(string astrText, bool ablnBold, bool ablnItalic, bool ablnUnderline) {
            if (String.IsNullOrEmpty(astrText)) return;
            if (Runs.Count > 0) {
                cFmtRun last = Runs[Runs.Count - 1];
                if (last.Bold == ablnBold && last.Italic == ablnItalic && last.Underline == ablnUnderline) { last.Text += astrText; return; }
            }
            cFmtRun r = new cFmtRun();
            r.Text = astrText; r.Bold = ablnBold; r.Italic = ablnItalic; r.Underline = ablnUnderline;
            Runs.Add(r);
        }
    }

    internal static class cRichFormat {

        public const int CNST_LEVEL_TWIPS = 360;   // one list level in the box
        // A list's top level sits one step in from the margin, as in every editor: the bullet at one step,
        // its text at two. So RTF's \li for level L is (L + 2) steps.
        public const int CNST_LIST_FIRST_STEPS = 2;
        public const int CNST_MAX_LEVEL   = 8;

        // ================================================================ RTF in

        private sealed class RtfState {
            public bool Bold, Italic, Underline;
            public int  Skip;            // 0 = text counts; 1 = an ignored destination; 2 = a \pn group
            public int  UnicodeSkip = 1;
            public int  Font = -1;           // \fN in use
            public bool FontTable;           // inside {\fonttbl ...}
            public RtfState Copy() {
                RtfState s = new RtfState();
                s.Bold = Bold; s.Italic = Italic; s.Underline = Underline; s.Skip = Skip; s.UnicodeSkip = UnicodeSkip;
                s.Font = Font; s.FontTable = FontTable;
                return s;
            }
        }

        private static readonly HashSet<string> SKIP_DESTS = new HashSet<string>(new string[] {
            "fonttbl", "colortbl", "stylesheet", "info", "pntext", "pict", "object", "listtext", "header",
            "footer", "headerl", "headerr", "footerl", "footerr", "footnote", "field", "fldinst", "xe", "tc",
            "listtable", "listoverridetable", "rsidtbl", "generator", "themedata", "colorschememapping",
            "datastore", "latentstyles", "mmathPr", "pgdsctbl", "filetbl", "revtbl", "nonshppict", "bkmkstart", "bkmkend" });

        // The paragraphs of an RTF document or selection, as RichEdit writes them.
        public static List<cFmtPara> FromRtf(string astrRtf) {
            List<cFmtPara> lst = new List<cFmtPara>();
            if (String.IsNullOrEmpty(astrRtf)) return lst;
            Stack<RtfState> stk = new Stack<RtfState>();
            RtfState st = new RtfState();
            Encoding enc = Encoding.GetEncoding(1252);
            Dictionary<int, int> dicFontCharset = new Dictionary<int, int>();
            int intTableFont = -1;
            Func<Encoding> encNow = delegate {
                int intCharset;
                if (st.Font >= 0 && dicFontCharset.TryGetValue(st.Font, out intCharset)) {
                    int intCp = CodePageOfCharset(intCharset);
                    if (intCp > 0) { try { return Encoding.GetEncoding(intCp); } catch (Exception) { } }
                }
                return enc;
            };
            cFmtPara para = new cFmtPara();
            int intList = 0, intLi = 0;
            bool blnGroupStart = false, blnStarDest = false;
            int intPendingSkip = 0;                       // \uN fallback characters still to skip
            List<byte> lstHex = new List<byte>();        // consecutive \'hh bytes, decoded together

            Action flushHex = delegate {
                if (lstHex.Count == 0) return;
                if (st.Skip == 0) para.Add(encNow().GetString(lstHex.ToArray()), st.Bold, st.Italic, st.Underline);
                lstHex.Clear();
            };
            Action endPara = delegate {
                flushHex();
                para.List  = intList;
                para.Level = intList == 0 ? 0 : Math.Max(0, Math.Min(CNST_MAX_LEVEL, (int)Math.Round(intLi / (double)CNST_LEVEL_TWIPS) - CNST_LIST_FIRST_STEPS));
                lst.Add(para);
                para = new cFmtPara();
            };

            string s = astrRtf;
            int i = 0, n = s.Length;
            while (i < n) {
                char c = s[i];
                if (c == '{') {
                    flushHex();
                    stk.Push(st); st = st.Copy();
                    blnGroupStart = true; blnStarDest = false;
                    i++; continue;
                }
                if (c == '}') {
                    flushHex();
                    st = stk.Count > 0 ? stk.Pop() : new RtfState();
                    blnGroupStart = false; blnStarDest = false;
                    i++; continue;
                }
                if (c == '\r' || c == '\n') { i++; continue; }
                if (c != '\\') {
                    flushHex();
                    if (intPendingSkip > 0) { intPendingSkip--; }
                    else if (st.Skip == 0) para.Add(c.ToString(), st.Bold, st.Italic, st.Underline);
                    blnGroupStart = false;
                    i++; continue;
                }
                // A control symbol or word.
                i++;
                if (i >= n) break;
                c = s[i];
                if (c == '\'') {
                    if (i + 2 < n) {
                        int intByte;
                        if (Int32.TryParse(s.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out intByte)) {
                            if (intPendingSkip > 0) intPendingSkip--;
                            else lstHex.Add((byte)intByte);
                        }
                    }
                    i += 3; blnGroupStart = false; continue;
                }
                if (!Char.IsLetter(c)) {
                    flushHex();
                    i++;
                    if (c == '*') { blnStarDest = true; continue; }
                    if (c == '\r' || c == '\n') { if (st.Skip == 0) endPara(); continue; }
                    if (st.Skip != 0) continue;
                    if (c == '\\' || c == '{' || c == '}') para.Add(c.ToString(), st.Bold, st.Italic, st.Underline);
                    else if (c == '~') para.Add(((char)0xA0).ToString(), st.Bold, st.Italic, st.Underline);
                    else if (c == '_') para.Add("-", st.Bold, st.Italic, st.Underline);
                    blnGroupStart = false;
                    continue;
                }
                int intWordStart = i;
                while (i < n && Char.IsLetter(s[i])) i++;
                string strWord = s.Substring(intWordStart, i - intWordStart);
                bool blnHasParam = false; int intParam = 0;
                int intParamStart = i;
                if (i < n && (s[i] == '-' || Char.IsDigit(s[i]))) {
                    i++;
                    while (i < n && Char.IsDigit(s[i])) i++;
                    blnHasParam = Int32.TryParse(s.Substring(intParamStart, i - intParamStart), out intParam);
                }
                if (i < n && s[i] == ' ') i++;          // the delimiter space belongs to the word
                if (strWord != "u") flushHex();

                bool blnFirst = blnGroupStart;
                blnGroupStart = false;
                if (blnFirst) {
                    if (strWord == "fonttbl") { st.Skip = Math.Max(st.Skip, 1); st.FontTable = true; continue; }
                    if (blnStarDest && strWord == "pn") { st.Skip = 2; continue; }
                    if (blnStarDest || SKIP_DESTS.Contains(strWord)) { st.Skip = Math.Max(st.Skip, 1); continue; }
                }
                if (st.FontTable) {
                    if (strWord == "f" && blnHasParam) intTableFont = intParam;
                    else if (strWord == "fcharset" && blnHasParam && intTableFont >= 0) dicFontCharset[intTableFont] = intParam;
                    continue;
                }
                if (strWord == "f" && blnHasParam) { st.Font = intParam; continue; }
                if (st.Skip == 2) {
                    // Inside {\*\pn ...}: only the kind of list matters.
                    if (strWord == "pnlvlblt") intList = cFmtPara.LIST_BULLET;
                    else if (intList != cFmtPara.LIST_BULLET && (strWord == "pndec" || strWord == "pnucltr"
                             || strWord == "pnlcltr" || strWord == "pnucrm" || strWord == "pnlcrm")) intList = cFmtPara.LIST_NUMBER;
                    continue;
                }
                switch (strWord) {
                    case "par":   if (st.Skip == 0) endPara(); break;
                    case "pard":  intList = 0; intLi = 0; break;
                    case "li":    intLi = blnHasParam ? intParam : 0; break;
                    case "b":     st.Bold   = !blnHasParam || intParam != 0; break;
                    case "i":     st.Italic = !blnHasParam || intParam != 0; break;
                    case "plain": st.Bold = false; st.Italic = false; st.Underline = false; break;
                    case "ul":     st.Underline = !blnHasParam || intParam != 0; break;
                    case "ulnone": st.Underline = false; break;
                    case "ansicpg":
                        try { if (blnHasParam) enc = Encoding.GetEncoding(intParam); } catch (Exception) { /* keep 1252 */ }
                        break;
                    case "uc":    st.UnicodeSkip = blnHasParam ? intParam : 1; break;
                    case "u":
                        if (blnHasParam) {
                            flushHex();
                            int intCode = intParam < 0 ? intParam + 65536 : intParam;
                            if (st.Skip == 0) para.Add(((char)intCode).ToString(), st.Bold, st.Italic, st.Underline);
                            intPendingSkip = st.UnicodeSkip;
                        }
                        break;
                    default:
                        if (st.Skip != 0) break;
                        string strChar = SymbolWord(strWord);
                        if (strChar != null) para.Add(strChar, st.Bold, st.Italic, st.Underline);
                        break;
                }
            }
            flushHex();
            if (para.Runs.Count > 0) endPara();          // a selection that stops mid-paragraph
            return lst;
        }

        // The Windows code page of an RTF \fcharset; 0 = the document's own.
        private static int CodePageOfCharset(int aintCharset) {
            switch (aintCharset) {
                case 128: return 932;  case 129: return 949;  case 130: return 1361; case 134: return 936;
                case 136: return 950;  case 161: return 1253; case 162: return 1254; case 163: return 1258;
                case 177: return 1255; case 178: return 1256; case 186: return 1257; case 204: return 1251;
                case 222: return 874;  case 238: return 1250;
            }
            return 0;
        }

        private static string SymbolWord(string astrWord) {
            switch (astrWord) {
                case "tab":       return "\t";
                case "line":      return "\n";
                case "emdash":    return ((char)0x2014).ToString();
                case "endash":    return ((char)0x2013).ToString();
                case "lquote":    return ((char)0x2018).ToString();
                case "rquote":    return ((char)0x2019).ToString();
                case "ldblquote": return ((char)0x201C).ToString();
                case "rdblquote": return ((char)0x201D).ToString();
                case "bullet":    return ((char)0x2022).ToString();
                case "emspace": case "enspace": case "qmspace": return " ";
            }
            return null;
        }

        // ================================================================ markdown out

        public static string ToMarkdown(List<cFmtPara> alst) {
            StringBuilder sb = new StringBuilder();
            int[] aintCount = new int[CNST_MAX_LEVEL + 2];
            for (int p = 0; p < alst.Count; p++) {
                cFmtPara para = alst[p];
                if (p > 0) sb.Append('\n');
                if (para.List == cFmtPara.LIST_NONE) {
                    Array.Clear(aintCount, 0, aintCount.Length);
                    sb.Append(InlineMarkdown(para.Runs));
                    continue;
                }
                int intLevel = Math.Max(0, Math.Min(CNST_MAX_LEVEL, para.Level));
                for (int k = intLevel + 1; k < aintCount.Length; k++) aintCount[k] = 0;
                sb.Append(' ', 4 * intLevel);
                if (para.List == cFmtPara.LIST_NUMBER) {
                    aintCount[intLevel]++;
                    sb.Append(aintCount[intLevel].ToString(CultureInfo.InvariantCulture)).Append(". ");
                } else {
                    aintCount[intLevel] = 0;
                    sb.Append("- ");
                }
                sb.Append(InlineMarkdown(para.Runs));
            }
            return sb.ToString();
        }

        private static string InlineMarkdown(List<cFmtRun> alst) {
            StringBuilder sb = new StringBuilder();
            foreach (cFmtRun r in alst) {
                string strMark = r.Bold && r.Italic ? "***" : r.Bold ? "**" : r.Italic ? "*" : "";
                if ((strMark.Length == 0 && !r.Underline) || r.Text.Trim().Length == 0) { sb.Append(r.Text); continue; }
                // Marks hug the words: "** bold **" would not read as bold.
                int a = 0, b = r.Text.Length;
                while (a < b && Char.IsWhiteSpace(r.Text[a])) a++;
                while (b > a && Char.IsWhiteSpace(r.Text[b - 1])) b--;
                string strCore = r.Text.Substring(a, b - a);
                if (r.Underline) strCore = "<u>" + strCore + "</u>";
                sb.Append(r.Text.Substring(0, a)).Append(strMark).Append(strCore)
                  .Append(strMark).Append(r.Text.Substring(b));
            }
            return sb.ToString();
        }

        // ================================================================ markdown in

        private static readonly Regex RX_LINE = new Regex(@"^( *)(- |\d+\. )(.*)$");
        private static readonly Regex RX_EMPH = new Regex(
            @"\*\*\*(?=\S)(.+?)(?<=\S)\*\*\*|\*\*(?=[^\s*])(.+?)(?<=[^\s*])\*\*|\*(?=[^\s*])(.+?)(?<=[^\s*])\*");

        // The paragraphs of a markdown prompt, or null when they would not give back exactly the same
        // text (a code block, "* " bullets, a list starting at 3, ...): such a prompt is shown plain.
        public static List<cFmtPara> FromMarkdown(string astrText) {
            string strText = Normalize(astrText);
            if (strText.Contains("```") || strText.Contains("~~~")) return null;
            List<cFmtPara> lst = new List<cFmtPara>();
            foreach (string strLine in strText.Split('\n')) {
                cFmtPara para = new cFmtPara();
                string strRest = strLine;
                Match m = RX_LINE.Match(strLine);
                if (m.Success && m.Groups[1].Length % 4 == 0 && m.Groups[1].Length / 4 <= CNST_MAX_LEVEL) {
                    para.List  = m.Groups[2].Value == "- " ? cFmtPara.LIST_BULLET : cFmtPara.LIST_NUMBER;
                    para.Level = m.Groups[1].Length / 4;
                    strRest = m.Groups[3].Value;
                }
                AddInline(para, strRest);
                lst.Add(para);
            }
            return ToMarkdown(lst) == strText ? lst : null;
        }

        // ================================================================ markdown to look at (Story 7106)

        private static readonly Regex RX_DISP_LIST    = new Regex(@"^( *)([-*+]|\d+[.)]) +(.*)$");
        private static readonly Regex RX_DISP_HEADING = new Regex(@"^ {0,3}#{1,6} +(.*?)( +#+)? *$");
        private static readonly Regex RX_DISP_RULE    = new Regex(@"^ {0,3}([-*_])( *\1){2,} *$");
        private static readonly Regex RX_DISP_TABLE_SEP = new Regex(@"^ *\|? *:?-{2,}:? *(\| *:?-{2,}:? *)*\|? *$");
        private static readonly Regex RX_DISP_LINK    = new Regex(@"\[([^\]]+)\]\(([^)\s]+)\)");

        // Any markdown, laid out the way the Popup draws it, for LOOKING at only (a bubble in the
        // conversation): headings in bold, bullets ("-", "*" or "+") and numbers ("1." or "1)") at any
        // indent, bold and italic, `code` without its backticks, [links](...) as their words, quotes
        // in italic, table rows as their cells, code blocks line for line with their indent. Never
        // used to load an editor: it does not give back the same text (FromMarkdown does that).
        public static List<cFmtPara> ForDisplay(string astrText) {
            List<cFmtPara> lst = new List<cFmtPara>();
            List<int> lstIndents = new List<int>();   // the indent of each open list level
            bool blnCode = false;
            foreach (string strRaw in Normalize(astrText).Split('\n')) {
                string strLine = strRaw.TrimEnd();
                string strTrim = strLine.TrimStart();
                if (strTrim.StartsWith("```", StringComparison.Ordinal) || strTrim.StartsWith("~~~", StringComparison.Ordinal)) {
                    blnCode = !blnCode;
                    continue;
                }
                cFmtPara para = new cFmtPara();
                if (blnCode) {
                    // A code line keeps its indent (no-break spaces, so the layout does not drop them).
                    int n = strLine.Length - strTrim.Length;
                    para.Add(new string((char)0xA0, n) + strTrim, false, false);
                    lst.Add(para);
                    continue;
                }
                if (strTrim.Length == 0) { lstIndents.Clear(); lst.Add(para); continue; }
                Match m;
                if ((m = RX_DISP_HEADING.Match(strLine)).Success) {
                    lstIndents.Clear();
                    AddDisplayInline(para, m.Groups[1].Value, true, false);
                } else if (RX_DISP_RULE.IsMatch(strLine)) {
                    lstIndents.Clear();
                    para.Add(new string((char)0x2500, 24), false, false);
                } else if ((m = RX_DISP_LIST.Match(strLine)).Success) {
                    int intIndent = m.Groups[1].Length;
                    while (lstIndents.Count > 0 && lstIndents[lstIndents.Count - 1] > intIndent) lstIndents.RemoveAt(lstIndents.Count - 1);
                    if (lstIndents.Count == 0 || lstIndents[lstIndents.Count - 1] < intIndent) lstIndents.Add(intIndent);
                    string strMark = m.Groups[2].Value;
                    bool blnNumber = Char.IsDigit(strMark[0]);
                    para.List  = blnNumber ? cFmtPara.LIST_NUMBER : cFmtPara.LIST_BULLET;
                    para.Level = Math.Min(CNST_MAX_LEVEL, lstIndents.Count - 1);
                    if (blnNumber) {
                        int intN;
                        if (Int32.TryParse(strMark.Substring(0, strMark.Length - 1), out intN)) para.Number = intN;
                    }
                    AddDisplayInline(para, m.Groups[3].Value, false, false);
                } else if (strTrim.StartsWith(">", StringComparison.Ordinal)) {
                    lstIndents.Clear();
                    AddDisplayInline(para, strTrim.TrimStart('>', ' '), false, true);
                } else if (strTrim.StartsWith("|", StringComparison.Ordinal)) {
                    lstIndents.Clear();
                    if (RX_DISP_TABLE_SEP.IsMatch(strTrim)) continue;
                    string[] astrCells = strTrim.Trim('|').Split('|');
                    for (int k = 0; k < astrCells.Length; k++) astrCells[k] = astrCells[k].Trim();
                    AddDisplayInline(para, String.Join("   " + (char)0x2502 + "   ", astrCells), false, false);
                } else {
                    // A line under a list item, indented, continues it; anything else ends the list.
                    if (strLine.Length - strTrim.Length == 0) lstIndents.Clear();
                    AddDisplayInline(para, strTrim, false, false);
                }
                lst.Add(para);
            }
            return lst;
        }

        private static void AddDisplayInline(cFmtPara apara, string astrText, bool ablnBold, bool ablnItalic) {
            string s = RX_DISP_LINK.Replace(astrText ?? "", "$1");
            if (!ablnBold && !ablnItalic) { AddInlineNoTicks(apara, s); return; }
            // A heading or a quote: the whole line bold (or italic), marks inside it taken off.
            cFmtPara tmp = new cFmtPara();
            AddInlineNoTicks(tmp, s);
            foreach (cFmtRun r in tmp.Runs) apara.Add(r.Text, r.Bold || ablnBold, r.Italic || ablnItalic, r.Underline);
        }

        // As AddInline, but the backticks around `code` are left out (the Popup shows code without them).
        private static void AddInlineNoTicks(cFmtPara apara, string astrText) {
            string[] astrParts = astrText.Split('`');
            if (astrParts.Length % 2 == 0) { AddInline(apara, astrText); return; }   // an odd tick: as written
            for (int k = 0; k < astrParts.Length; k++) {
                if (k % 2 == 1) { apara.Add(astrParts[k], false, false); continue; }
                AddInline(apara, astrParts[k]);
            }
        }

        // Every line as it is, no formatting: what a prompt that cannot be shown formatted becomes.
        public static List<cFmtPara> Plain(string astrText) {
            List<cFmtPara> lst = new List<cFmtPara>();
            foreach (string strLine in Normalize(astrText).Split('\n')) {
                cFmtPara para = new cFmtPara();
                para.Add(strLine, false, false);
                lst.Add(para);
            }
            return lst;
        }

        public static string Normalize(string astr) {
            return (astr ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n');
        }

        // Bold and italic marks, never inside `code`.
        private static void AddInline(cFmtPara apara, string astrText) {
            string[] astrParts = astrText.Split('`');
            for (int k = 0; k < astrParts.Length; k++) {
                if (k > 0) apara.Add("`", false, false);
                if (k % 2 == 1 && k < astrParts.Length - 1) { apara.Add(astrParts[k], false, false); continue; }
                string s = astrParts[k];
                int intAt = 0;
                foreach (Match m in RX_EMPH.Matches(s)) {
                    AddUnderlined(apara, s.Substring(intAt, m.Index - intAt), false, false);
                    if (m.Groups[1].Success)      AddUnderlined(apara, m.Groups[1].Value, true, true);
                    else if (m.Groups[2].Success) AddUnderlined(apara, m.Groups[2].Value, true, false);
                    else                          AddUnderlined(apara, m.Groups[3].Value, false, true);
                    intAt = m.Index + m.Length;
                }
                AddUnderlined(apara, s.Substring(intAt), false, false);
            }
        }

        private static readonly Regex RX_UNDERLINE = new Regex(@"<u>(.+?)</u>");

        private static void AddUnderlined(cFmtPara apara, string astrText, bool ablnBold, bool ablnItalic) {
            int intAt = 0;
            foreach (Match m in RX_UNDERLINE.Matches(astrText)) {
                apara.Add(astrText.Substring(intAt, m.Index - intAt), ablnBold, ablnItalic, false);
                apara.Add(m.Groups[1].Value, ablnBold, ablnItalic, true);
                intAt = m.Index + m.Length;
            }
            apara.Add(astrText.Substring(intAt), ablnBold, ablnItalic, false);
        }

        public static bool HasFormatting(List<cFmtPara> alst) {
            foreach (cFmtPara p in alst) {
                if (p.List != cFmtPara.LIST_NONE) return true;
                foreach (cFmtRun r in p.Runs) if (r.Bold || r.Italic || r.Underline) return true;
            }
            return false;
        }

        // ================================================================ RTF out

        // RTF for the box. The face and size are the box's own; the box sets its own colors after.
        // ablnInline: one plain paragraph put into a line, which keeps that line's own list.
        public static string ToRtf(List<cFmtPara> alst, string astrFace, float asngSizePt, bool ablnInline) {
            StringBuilder sb = new StringBuilder();
            sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fnil\fcharset0 ").Append(RtfEscape(astrFace ?? "Consolas"))
              .Append(@";}{\f1\fnil\fcharset2 Symbol;}}").Append("\r\n");
            int intHalfPoints = Math.Max(2, (int)Math.Round(asngSizePt * 2));
            sb.Append(ablnInline ? @"\uc1\f0\fs" : @"\uc1\pard\f0\fs").Append(intHalfPoints).Append(' ');
            int[] aintCount = new int[CNST_MAX_LEVEL + 2];
            int intPrevList = ablnInline ? cFmtPara.LIST_NONE : -1, intPrevLevel = -1;
            for (int p = 0; p < alst.Count; p++) {
                cFmtPara para = alst[p];
                int intLevel = Math.Max(0, Math.Min(CNST_MAX_LEVEL, para.Level));
                if (para.List == cFmtPara.LIST_NONE) {
                    Array.Clear(aintCount, 0, aintCount.Length);
                    if (intPrevList != cFmtPara.LIST_NONE) sb.Append(@"\pard ");
                } else {
                    for (int k = intLevel + 1; k < aintCount.Length; k++) aintCount[k] = 0;
                    if (para.List == cFmtPara.LIST_NUMBER) aintCount[intLevel]++;
                    else aintCount[intLevel] = 0;
                    int intLi = CNST_LEVEL_TWIPS * (intLevel + CNST_LIST_FIRST_STEPS);
                    if (para.List == cFmtPara.LIST_BULLET) {
                        sb.Append(@"\pard{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1\pnindent360{\pntxtb\'B7}}\fi-360\li").Append(intLi).Append(' ');
                    } else {
                        int intN = aintCount[intLevel];
                        sb.Append(@"\pard{\pntext\f0 ").Append(intN).Append(@".\tab}{\*\pn\pnlvlbody\pnf0\pnindent360\pnstart")
                          .Append(intN).Append(@"\pndec{\pntxta.}}\fi-360\li").Append(intLi).Append(' ');
                    }
                }
                intPrevList = para.List; intPrevLevel = intLevel;
                foreach (cFmtRun r in para.Runs) {
                    sb.Append(r.Bold ? @"\b " : @"\b0 ").Append(r.Italic ? @"\i " : @"\i0 ").Append(r.Underline ? @"\ul " : @"\ulnone ");
                    sb.Append(RtfEscape(r.Text));
                }
                sb.Append(@"\b0\i0\ulnone");
                if (p < alst.Count - 1) sb.Append(@"\par").Append("\r\n");
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static string RtfEscape(string astr) {
            StringBuilder sb = new StringBuilder();
            foreach (char c in astr ?? "") {
                if (c == '\\' || c == '{' || c == '}') sb.Append('\\').Append(c);
                else if (c == '\t') sb.Append(@"\tab ");
                else if (c == '\n') sb.Append(@"\line ");
                else if (c < 0x20) { /* control characters stay out */ }
                else if (c > 0x7E) sb.Append(@"\u").Append(((short)c).ToString(CultureInfo.InvariantCulture)).Append('?');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // ================================================================ HTML out

        // HTML for the clipboard: paragraphs, lists, bold and italic, links for bare web addresses.
        // No font or color, so it takes the look of wherever it is pasted.
        public static string ToHtml(List<cFmtPara> alst) {
            StringBuilder sb = new StringBuilder();
            Stack<string> stkOpen = new Stack<string>();    // "ul" / "ol", one per open level
            foreach (cFmtPara para in alst) {
                if (para.List == cFmtPara.LIST_NONE) {
                    while (stkOpen.Count > 0) sb.Append("</li></").Append(stkOpen.Pop()).Append('>');
                    string strBody = InlineHtml(para.Runs);
                    sb.Append("<div>").Append(strBody.Length == 0 ? "<br>" : strBody).Append("</div>");
                    continue;
                }
                string strTag = para.List == cFmtPara.LIST_NUMBER ? "ol" : "ul";
                int intDepth = Math.Max(0, Math.Min(CNST_MAX_LEVEL, para.Level)) + 1;
                while (stkOpen.Count > intDepth) sb.Append("</li></").Append(stkOpen.Pop()).Append('>');
                if (stkOpen.Count == intDepth && stkOpen.Peek() != strTag) sb.Append("</li></").Append(stkOpen.Pop()).Append('>');
                if (stkOpen.Count == intDepth) sb.Append("</li>");
                while (stkOpen.Count < intDepth) {
                    if (stkOpen.Count == intDepth - 1) { sb.Append('<').Append(strTag).Append('>'); stkOpen.Push(strTag); }
                    else { sb.Append("<ul style=\"list-style:none\"><li>"); stkOpen.Push("ul"); }
                }
                sb.Append("<li>").Append(InlineHtml(para.Runs));
            }
            while (stkOpen.Count > 0) sb.Append("</li></").Append(stkOpen.Pop()).Append('>');
            return sb.ToString();
        }

        private static readonly Regex RX_URL = new Regex(@"(https?://[^\s<>""]+[^\s<>"".,;:!?)\]])", RegexOptions.IgnoreCase);

        private static string InlineHtml(List<cFmtRun> alst) {
            StringBuilder sb = new StringBuilder();
            foreach (cFmtRun r in alst) {
                string strText = WebUtility.HtmlEncode(r.Text).Replace("\t", "&#9;").Replace("\n", "<br>");
                strText = RX_URL.Replace(strText, "<a href=\"$1\">$1</a>");
                // Runs of spaces stay as typed.
                strText = strText.Replace("  ", "&nbsp; ");
                if (r.Underline) strText = "<u>" + strText + "</u>";
                if (r.Italic) strText = "<i>" + strText + "</i>";
                if (r.Bold)   strText = "<b>" + strText + "</b>";
                sb.Append(strText);
            }
            return sb.ToString();
        }

        // The clipboard's "HTML Format": a header of byte offsets (in UTF-8) around the fragment.
        public static byte[] ClipboardHtml(string astrFragment) {
            const string HEADER = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            string strPre  = "<html><body>\r\n<!--StartFragment-->";
            string strPost = "<!--EndFragment-->\r\n</body></html>";
            Encoding utf8 = new UTF8Encoding(false);
            int intHeader = String.Format(CultureInfo.InvariantCulture, HEADER, 0, 0, 0, 0).Length;
            int intStartHtml = intHeader;
            int intStartFrag = intStartHtml + utf8.GetByteCount(strPre);
            int intEndFrag   = intStartFrag + utf8.GetByteCount(astrFragment);
            int intEndHtml   = intEndFrag + utf8.GetByteCount(strPost);
            string strAll = String.Format(CultureInfo.InvariantCulture, HEADER, intStartHtml, intEndHtml, intStartFrag, intEndFrag)
                          + strPre + astrFragment + strPost;
            byte[] ab = utf8.GetBytes(strAll);
            byte[] abZ = new byte[ab.Length + 1];          // the clipboard wants it null-terminated
            Array.Copy(ab, abZ, ab.Length);
            return abZ;
        }

        // ================================================================ HTML in

        // Whether a copy's HTML holds anything this box keeps (else the plain text is pasted).
        public static bool HtmlHasFormatting(string astrHtml) {
            if (String.IsNullOrEmpty(astrHtml)) return false;
            return Regex.IsMatch(astrHtml, @"<(b|strong|i|em|u|ins|ul|ol|li|h[1-6])[\s>]|font-weight:\s*(bold|[6-9]00)|font-style:\s*italic|text-decoration[^;""']*underline|mso-list:",
                RegexOptions.IgnoreCase);
        }

        // The fragment of the clipboard's "HTML Format" (between its StartFragment / EndFragment marks).
        public static string Fragment(string astrClip) {
            if (astrClip == null) return "";
            int a = astrClip.IndexOf("<!--StartFragment", StringComparison.OrdinalIgnoreCase);
            int b = astrClip.IndexOf("<!--EndFragment", StringComparison.OrdinalIgnoreCase);
            if (a >= 0 && b > a) {
                int intStart = astrClip.IndexOf("-->", a, StringComparison.Ordinal);
                if (intStart > 0 && intStart < b) return astrClip.Substring(intStart + 3, b - intStart - 3);
            }
            int intHtml = astrClip.IndexOf('<');
            return intHtml >= 0 ? astrClip.Substring(intHtml) : astrClip;
        }

        private static readonly Regex RX_TOKEN = new Regex(
            @"<!--\[if[\s\S]*?<!\[endif\]-->|<!--[\s\S]*?-->|<!\[if[^>]*>|<!\[endif\]>|<!\w[^>]*>|<(/?)([a-zA-Z][a-zA-Z0-9:]*)([^>]*)>|[^<]+|<",
            RegexOptions.Compiled);

        private sealed class HtmlTag {
            public string Name;
            public bool   Bold, Italic, Underline;
        }

        // Paragraphs from a copy's HTML: lists (real ones, and Word's own paragraph lists), bold,
        // italic, headings as bold lines, links as their words with the address after.
        public static List<cFmtPara> FromHtml(string astrHtml) {
            List<cFmtPara> lst = new List<cFmtPara>();
            string strHtml = Fragment(astrHtml);
            cFmtPara para = new cFmtPara();
            List<HtmlTag> stkTags = new List<HtmlTag>();
            List<string> stkLists = new List<string>();
            int intSkipDepth = 0;                 // inside script / style / head / title
            bool blnSupportLists = false;         // inside Word's <![if !supportLists]> ... <![endif]>
            StringBuilder sbMarker = new StringBuilder();
            bool blnPreviousBlankBlock = false;
            string strHref = null; StringBuilder sbLinkText = null;

            Func<bool> isBold   = delegate { foreach (HtmlTag t in stkTags) if (t.Bold) return true; return false; };
            Func<bool> isItalic = delegate { foreach (HtmlTag t in stkTags) if (t.Italic) return true; return false; };
            Func<bool> isUnder  = delegate { foreach (HtmlTag t in stkTags) if (t.Underline) return true; return false; };
            Action<bool> endBlock = delegate(bool ablnGap) {
                // Trim the paragraph's edges and collapse its spaces; empty paragraphs are not kept,
                // except one blank line between two prose paragraphs.
                string strPlain = para.PlainText;
                if (strPlain.Trim().Length > 0) {
                    TrimRuns(para);
                    lst.Add(para);
                    blnPreviousBlankBlock = false;
                } else if (ablnGap && lst.Count > 0 && !blnPreviousBlankBlock && lst[lst.Count - 1].List == cFmtPara.LIST_NONE) {
                    lst.Add(new cFmtPara());
                    blnPreviousBlankBlock = true;
                }
                para = new cFmtPara();
            };

            foreach (Match m in RX_TOKEN.Matches(strHtml)) {
                string tok = m.Value;
                if (tok.StartsWith("<!--")) continue;
                if (tok.StartsWith("<![if", StringComparison.OrdinalIgnoreCase)) {
                    if (tok.IndexOf("supportLists", StringComparison.OrdinalIgnoreCase) >= 0) { blnSupportLists = true; sbMarker.Length = 0; }
                    continue;
                }
                if (tok.StartsWith("<![endif", StringComparison.OrdinalIgnoreCase)) {
                    if (blnSupportLists) {
                        blnSupportLists = false;
                        // Word's list marker: a number means a numbered list.
                        string strMark = WebUtility.HtmlDecode(sbMarker.ToString()).Trim();
                        // ("o" and the Wingdings squares are bullets: a number has its dot or bracket.)
                        if (para.List != cFmtPara.LIST_NONE && Regex.IsMatch(strMark, @"^(\d+|[a-zA-Z]|[ivxlcdm]+|[IVXLCDM]+)[.)]$"))
                            para.List = cFmtPara.LIST_NUMBER;
                    }
                    continue;
                }
                if (tok.StartsWith("<!")) continue;
                if (m.Groups[2].Success) {
                    string strName = m.Groups[2].Value.ToLowerInvariant();
                    bool blnClose = m.Groups[1].Value == "/";
                    string strAttrs = m.Groups[3].Value;
                    if (strName == "script" || strName == "style" || strName == "head" || strName == "title") {
                        if (blnClose) intSkipDepth = Math.Max(0, intSkipDepth - 1);
                        else if (!strAttrs.TrimEnd().EndsWith("/")) intSkipDepth++;
                        continue;
                    }
                    if (intSkipDepth > 0 || blnSupportLists) continue;
                    switch (strName) {
                        case "br":
                            endBlock(false);
                            continue;
                        case "ul": case "ol":
                            endBlock(false);
                            if (blnClose) { if (stkLists.Count > 0) stkLists.RemoveAt(stkLists.Count - 1); }
                            else stkLists.Add(strName);
                            continue;
                        case "li":
                            endBlock(false);
                            if (!blnClose) {
                                para.List  = stkLists.Count > 0 && stkLists[stkLists.Count - 1] == "ol" ? cFmtPara.LIST_NUMBER : cFmtPara.LIST_BULLET;
                                para.Level = Math.Min(CNST_MAX_LEVEL, Math.Max(0, stkLists.Count - 1));
                            }
                            continue;
                        case "p": case "div": case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                        case "blockquote": case "tr": case "pre": case "section": case "article": case "header":
                        case "footer": case "table": case "dt": case "dd":
                            bool blnGap = strName == "p" || strName[0] == 'h' && strName.Length == 2;
                            if (para.List == cFmtPara.LIST_NONE || blnClose || strName != "p") endBlock(blnGap && stkLists.Count == 0);
                            if (!blnClose && strName == "p") {
                                // Word writes its lists as paragraphs: style="mso-list:l0 level2 lfo1".
                                Match ml = Regex.Match(strAttrs, @"mso-list:\s*l\d+\s+level(\d+)", RegexOptions.IgnoreCase);
                                if (ml.Success) {
                                    para.List  = cFmtPara.LIST_BULLET;
                                    para.Level = Math.Min(CNST_MAX_LEVEL, Math.Max(0, Int32.Parse(ml.Groups[1].Value, CultureInfo.InvariantCulture) - 1));
                                }
                            }
                            if (strName.Length == 2 && strName[0] == 'h' && Char.IsDigit(strName[1])) {
                                if (blnClose) PopTag(stkTags, strName);
                                else { HtmlTag t = new HtmlTag(); t.Name = strName; t.Bold = true; stkTags.Add(t); }
                            }
                            continue;
                        case "td": case "th":
                            if (!blnClose && para.Runs.Count > 0) para.Add(" | ", false, false);
                            continue;
                        case "a":
                            if (!blnClose) {
                                Match mh = Regex.Match(strAttrs, @"href\s*=\s*(""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
                                strHref = mh.Success ? WebUtility.HtmlDecode(mh.Groups[2].Success ? mh.Groups[2].Value : mh.Groups[3].Value) : null;
                                sbLinkText = new StringBuilder();
                            } else if (strHref != null && sbLinkText != null) {
                                string strWords = sbLinkText.ToString().Trim();
                                if (Regex.IsMatch(strHref, "^(https?:|mailto:)", RegexOptions.IgnoreCase) && strWords != strHref
                                    && strWords != strHref.Replace("mailto:", ""))
                                    para.Add(" (" + strHref + ")", isBold(), isItalic());
                                strHref = null; sbLinkText = null;
                            }
                            continue;
                        case "img":
                            continue;
                    }
                    // An inline tag: bold / italic by name or by style.
                    if (blnClose) { PopTag(stkTags, strName); continue; }
                    if (strAttrs.TrimEnd().EndsWith("/")) continue;
                    HtmlTag tag = new HtmlTag();
                    tag.Name = strName;
                    string strStyle = StyleOf(strAttrs);
                    tag.Bold   = strName == "b" || strName == "strong";
                    tag.Italic = strName == "i" || strName == "em";
                    if (Regex.IsMatch(strStyle, @"font-weight:\s*(bold|[6-9]00)")) tag.Bold = true;
                    if (Regex.IsMatch(strStyle, @"font-weight:\s*(normal|[1-4]00)")) tag.Bold = false;
                    if (Regex.IsMatch(strStyle, @"font-style:\s*italic")) tag.Italic = true;
                    tag.Underline = strName == "u" || strName == "ins" || Regex.IsMatch(strStyle, @"text-decoration[^;]*underline");
                    stkTags.Add(tag);
                    continue;
                }
                if (intSkipDepth > 0) continue;
                if (blnSupportLists) { sbMarker.Append(tok); continue; }
                if (tok == "<") continue;
                string strText = WebUtility.HtmlDecode(Regex.Replace(tok, @"[ \t\r\n]+", " "));
                strText = strText.Replace((char)0xA0, ' ');
                if (para.Runs.Count == 0 || para.PlainText.EndsWith(" ")) strText = strText.TrimStart(' ');
                if (strText.Length == 0) continue;
                para.Add(strText, isBold(), isItalic(), isUnder() && strHref == null);
                if (sbLinkText != null) sbLinkText.Append(strText);
            }
            endBlock(false);
            while (lst.Count > 0 && lst[lst.Count - 1].PlainText.Trim().Length == 0) lst.RemoveAt(lst.Count - 1);
            return lst;
        }

        private static string StyleOf(string astrAttrs) {
            Match m = Regex.Match(astrAttrs, @"style\s*=\s*(""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            return (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).ToLowerInvariant();
        }

        private static void PopTag(List<HtmlTag> alst, string astrName) {
            for (int k = alst.Count - 1; k >= 0; k--) {
                if (alst[k].Name == astrName) { alst.RemoveRange(k, alst.Count - k); return; }
            }
        }

        // Spaces at a paragraph's edges go; the formatting of what is left stays.
        private static void TrimRuns(cFmtPara apara) {
            while (apara.Runs.Count > 0) {
                cFmtRun r = apara.Runs[0];
                r.Text = r.Text.TrimStart(' ', '\t');
                if (r.Text.Length > 0) break;
                apara.Runs.RemoveAt(0);
            }
            while (apara.Runs.Count > 0) {
                cFmtRun r = apara.Runs[apara.Runs.Count - 1];
                r.Text = r.Text.TrimEnd(' ', '\t');
                if (r.Text.Length > 0) break;
                apara.Runs.RemoveAt(apara.Runs.Count - 1);
            }
        }
    }
}

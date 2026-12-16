using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // The compose box's text box with spell checking (Story 6911). The checking is laid on top of
    // the box (a RichTextBox since Story 7096, below):
    //   - a short pause after typing, the text goes to Windows' spell checker (cSpellChecker),
    //   - each problem gets a red wavy underline, drawn after the box paints itself,
    //   - right-click on an underlined word: Windows' suggestions, Add to dictionary, Ignore,
    //     then the usual Undo / Cut / Copy / Paste / Delete / Select All.
    //   - Story 7074: the right-click menu is the dock's own fancy one (cFancyMenu) EVERYWHERE in the
    //     box, not only on a marked word, in the compose box theme's colors (MenuTheme).
    // The word under the caret is not marked while you are still typing it. Things that are not
    // prose are skipped: a slash command, and any word inside a token holding a path, a URL, code
    // punctuation, a digit, ALL CAPS or camelCase.
    //
    // Story 7096: now a RichTextBox, so the compose box can hold formatting like Echo's notes: bold,
    // italic, bulleted and numbered lists with levels (see cRichFormat). What you see is formatted;
    // Markdown is what the agent is sent. A paste keeps only those kinds of formatting (from a copy's
    // HTML: a web page, Outlook, Teams, Word), never fonts or colors. Underline too (round two, Ctrl+U), sent as <u>. A copy carries HTML and RTF
    // besides the markdown text, so Outlook, Teams, Gmail or Word paste it formatted. RichEdit's own
    // formatting shortcuts (alignment, underline, sizes) are switched off: only the kinds kept work.
    internal sealed class cSpellTextBox : RichTextBox {

        private const int WM_PAINT       = 0x000F;
        private const int WM_CONTEXTMENU = 0x007B;
        private const int WM_VSCROLL     = 0x0115;
        private const int WM_HSCROLL     = 0x0114;
        private const int WM_MOUSEWHEEL  = 0x020A;
        private const int CNST_CHECK_DELAY_MS = 350;
        private const int CNST_SUGGESTIONS    = 6;

        private readonly Timer tmrCheck = new Timer();
        private List<cSpellIssue> mlstIssues = new List<cSpellIssue>();
        private string mstrChecked = "";
        private bool mblnEnabled = true;

        // Story 7074: the theme the right-click menu draws in (set by the compose box with its own).
        public cComposeTheme MenuTheme { get; set; }

        public cSpellTextBox() {
            this.DetectUrls         = false;   // as the plain box was: no blue links
            this.EnableAutoDragDrop = false;
            tmrCheck.Interval = CNST_CHECK_DELAY_MS;
            tmrCheck.Tick += delegate { tmrCheck.Stop(); CheckNow(); };
            mblnEnabled = SettingOn();
            cSpellChecker.Changed += Recheck;
        }

        private static bool SettingOn() {
            try { return cDockSettings.SpellCheck; } catch (Exception) { return true; }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                cSpellChecker.Changed -= Recheck;
                tmrCheck.Dispose();
            }
            base.Dispose(disposing);
        }

        // Settings -> Check Spelling turns it on and off for every box at once.
        public bool SpellCheckEnabled {
            get { return mblnEnabled; }
            set {
                if (mblnEnabled == value) return;
                mblnEnabled = value;
                Recheck();
            }
        }

        private void Recheck() {
            if (this.IsDisposed) return;
            mblnEnabled = SettingOn();
            mstrChecked = null;
            if (!mblnEnabled) {
                mlstIssues = new List<cSpellIssue>();
                this.Invalidate();
                return;
            }
            CheckNow();
        }

        protected override void OnTextChanged(EventArgs e) {
            base.OnTextChanged(e);
            if (!mblnEnabled) return;
            // The underlines would sit on the wrong letters until the next check: drop them now.
            if (mlstIssues.Count > 0) { mlstIssues = new List<cSpellIssue>(); this.Invalidate(); }
            tmrCheck.Stop();
            tmrCheck.Start();
        }

        // Moving the caret off a word just typed marks it, if it is wrong.
        protected override void OnKeyUp(KeyEventArgs e) {
            base.OnKeyUp(e);
            if (mlstIssues.Count > 0) this.Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (mlstIssues.Count > 0) this.Invalidate();
        }

        private void CheckNow() {
            if (!mblnEnabled || this.IsDisposed) return;
            string strText = this.Text;
            if (strText == mstrChecked) return;
            mstrChecked = strText;
            List<cSpellIssue> lst = new List<cSpellIssue>();
            if (!IsSlashCommand(strText)) {
                foreach (cSpellIssue issue in cSpellChecker.Check(strText)) {
                    if (!IsProse(strText, issue)) continue;
                    lst.Add(issue);
                }
            }
            mlstIssues = lst;
            this.Invalidate();
        }

        private static bool IsSlashCommand(string astr) {
            return astr.StartsWith("/") && astr.IndexOf('\n') < 0;
        }

        // The whitespace-bounded token around the word: a word inside a path, URL, code or a name
        // like fAgentDockMain is not the reader's English, so it is never marked.
        private static bool IsProse(string astrText, cSpellIssue aissue) {
            if (aissue.Action == cSpellChecker.CNST_ACTION_DELETE) return true;   // "the the"
            int intStart = aissue.Start;
            int intEnd   = aissue.Start + aissue.Length;
            while (intStart > 0 && !Char.IsWhiteSpace(astrText[intStart - 1])) intStart--;
            while (intEnd < astrText.Length && !Char.IsWhiteSpace(astrText[intEnd])) intEnd++;
            string strToken = astrText.Substring(intStart, intEnd - intStart).Trim('"', '\'', '(', ')', ',', '.', '!', '?', ';', ':');
            string strWord  = astrText.Substring(aissue.Start, aissue.Length);
            foreach (char c in strToken) {
                if (Char.IsDigit(c)) return false;
                if ("/\\_@=<>{}[]`#$%^&*|~+".IndexOf(c) >= 0) return false;
            }
            // A dot or colon inside the token (file.cs, http://, a::b) is code, not a sentence end.
            string strInner = strToken.TrimEnd('.', ':');
            if (strInner.IndexOf('.') >= 0 || strInner.IndexOf(':') >= 0) return false;
            if (strWord.Length > 1 && strWord.ToUpperInvariant() == strWord) return false;   // ALL CAPS
            for (int i = 1; i < strWord.Length; i++) {
                if (Char.IsUpper(strWord[i]) && Char.IsLower(strWord[i - 1])) return false;   // camelCase
            }
            return true;
        }

        // The word the caret is touching while nothing is selected: still being typed.
        private bool UnderCaret(cSpellIssue aissue) {
            if (this.SelectionLength != 0 || !this.Focused) return false;
            int intCaret = this.SelectionStart;
            return intCaret >= aissue.Start && intCaret <= aissue.Start + aissue.Length;
        }

        // Ctrl + mouse wheel (Story 7035, Tony: "could the compose font grow as it does in chrome,
        // if I press CTRL + scroll and shrink if I scroll backwards?"): raised with the wheel's
        // delta (positive = away from you = larger) instead of scrolling. With no handler, the
        // box scrolls as before.
        public event Action<int> CtrlWheel;

        protected override void WndProc(ref Message m) {
            if (m.Msg == WM_MOUSEWHEEL && CtrlWheel != null && (Control.ModifierKeys & Keys.Control) == Keys.Control) {
                CtrlWheel((short)(((long)m.WParam >> 16) & 0xFFFF));
                return;
            }
            if (m.Msg == WM_CONTEXTMENU) { ShowMenu(m.LParam); return; }   // Story 7074: always ours
            // Story 7096: every way in and out of the clipboard goes through the clean versions.
            if (m.Msg == WM_PASTE) { PasteClean(); return; }
            if (m.Msg == WM_COPY)  { CopyRich(false); return; }
            if (m.Msg == WM_CUT)   { CutRich(); return; }
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT) {
                DrawIssues();
            } else if (m.Msg == WM_VSCROLL || m.Msg == WM_HSCROLL || m.Msg == WM_MOUSEWHEEL) {
                if (mlstIssues.Count > 0) this.Invalidate();
            }
        }

        private void DrawIssues() {
            if (!mblnEnabled || mlstIssues.Count == 0 || !this.IsHandleCreated) return;
            string strText = this.Text;
            if (strText != mstrChecked) return;   // a check is on its way
            using (Graphics g = Graphics.FromHwnd(this.Handle))
            using (Pen pen = new Pen(Color.FromArgb(230, 40, 40), 1F)) {
                g.SetClip(this.ClientRectangle);
                int intLine = this.Font.Height;
                foreach (cSpellIssue issue in mlstIssues) {
                    if (UnderCaret(issue)) continue;
                    // A word can wrap only at its own edges, but draw per screen row to be safe.
                    int i = issue.Start;
                    int intEnd = issue.Start + issue.Length;
                    while (i < intEnd) {
                        Point ptStart = this.GetPositionFromCharIndex(i);
                        int j = i;
                        while (j + 1 < intEnd && this.GetPositionFromCharIndex(j + 1).Y == ptStart.Y) j++;
                        Point ptLast = this.GetPositionFromCharIndex(j);
                        int intLastWidth = TextRenderer.MeasureText(g, strText[j].ToString(), this.Font,
                            new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width;
                        int x1 = ptStart.X;
                        int x2 = ptLast.X + Math.Max(intLastWidth, 3);
                        int y  = ptStart.Y + intLine - 2;
                        if (y > -4 && y < this.ClientSize.Height + 4) DrawWave(g, pen, x1, x2, y);
                        i = j + 1;
                    }
                }
            }
        }

        private static void DrawWave(Graphics g, Pen pen, int x1, int x2, int y) {
            if (x2 - x1 < 2) return;
            List<Point> pts = new List<Point>();
            bool blnUp = true;
            for (int x = x1; x <= x2; x += 2) {
                pts.Add(new Point(x, blnUp ? y : y + 2));
                blnUp = !blnUp;
            }
            if (pts.Count >= 2) g.DrawLines(pen, pts.ToArray());
        }

        // The problem at a character index, or null.
        private cSpellIssue IssueAt(int aintIndex) {
            if (this.Text != mstrChecked) return null;
            foreach (cSpellIssue issue in mlstIssues) {
                if (aintIndex >= issue.Start && aintIndex < issue.Start + issue.Length) return issue;
            }
            return null;
        }

        // Right-click (or the menu key): on a marked word the spelling choices come first, then the
        // edit items; anywhere else just the edit items. Story 7074: always the fancy menu.
        private void ShowMenu(IntPtr alParam) {
            Point ptClient;
            int intIndex;
            long lng = alParam.ToInt64();
            if (lng == -1 || lng == 0xFFFFFFFFL) {
                intIndex = this.SelectionStart;
                ptClient = this.GetPositionFromCharIndex(Math.Min(intIndex, Math.Max(0, this.TextLength - 1)));
                ptClient.Y += this.Font.Height;
            } else {
                int x = (short) (lng & 0xFFFF);
                int y = (short) ((lng >> 16) & 0xFFFF);
                ptClient = this.PointToClient(new Point(x, y));
                intIndex = this.GetCharIndexFromPosition(ptClient);
            }
            cSpellIssue issue = mblnEnabled ? IssueAt(intIndex) : null;
            if (issue == null && mblnEnabled && intIndex > 0) issue = IssueAt(intIndex - 1);

            ContextMenuStrip menu = cFancyMenu.Create(MenuTheme);
            Font fntBold = new Font(menu.Font, FontStyle.Bold);
            menu.Closed += delegate { menu.BeginInvoke(new MethodInvoker(delegate { menu.Dispose(); fntBold.Dispose(); })); };

            if (issue == null) {
                AddEditItems(menu);
                menu.Show(this, ptClient);
                return;
            }
            string strWord = this.Text.Substring(issue.Start, issue.Length);

            if (issue.Action == cSpellChecker.CNST_ACTION_DELETE) {
                cFancyMenu.Header(menu, "\"" + strWord + "\" twice in a row");
                cSpellIssue i0 = issue;
                ToolStripMenuItem mnu = cFancyMenu.Item(menu, "Delete the repeated word", cFancyMenu.GLYPH_DELETE, cFancyMenu.TINT_DELETE,
                    null, true, delegate { DeleteRepeat(i0); });
                mnu.Font = fntBold;
            } else {
                cFancyMenu.Header(menu, "\"" + strWord + "\" is not in the dictionary");
                List<string> lstWords = new List<string>();
                if (issue.Action == cSpellChecker.CNST_ACTION_REPLACE && !String.IsNullOrEmpty(issue.Replacement))
                    lstWords.Add(issue.Replacement);
                foreach (string s in cSpellChecker.Suggest(strWord, CNST_SUGGESTIONS)) {
                    if (!lstWords.Contains(s)) lstWords.Add(s);
                }
                if (lstWords.Count == 0) {
                    cFancyMenu.Item(menu, "No suggestions", cFancyMenu.GLYPH_INFO, cFancyMenu.TINT_IGNORE, null, false, null);
                }
                foreach (string s in lstWords) {
                    string strNew = s;
                    cSpellIssue i1 = issue;
                    ToolStripMenuItem mnu = cFancyMenu.Item(menu, s.Replace("&", "&&"), cFancyMenu.GLYPH_CHECK, cFancyMenu.TINT_WORD,
                        null, true, delegate { Replace(i1, strNew); });
                    mnu.Font = fntBold;
                    mnu.ToolTipText = "Put \"" + s + "\" in place of \"" + strWord + "\".";
                }
                cFancyMenu.Separator(menu);
                ToolStripMenuItem mnuAdd = cFancyMenu.Item(menu, "&Add to dictionary", cFancyMenu.GLYPH_ADD, cFancyMenu.TINT_ADD,
                    null, true, delegate { cSpellChecker.Add(strWord); });
                mnuAdd.ToolTipText = "Windows' own dictionary, shared with every app that uses it.";
                ToolStripMenuItem mnuIgnore = cFancyMenu.Item(menu, "&Ignore", cFancyMenu.GLYPH_HIDE, cFancyMenu.TINT_IGNORE,
                    null, true, delegate { cSpellChecker.Ignore(strWord); });
                mnuIgnore.ToolTipText = "Stop marking this word until the dock closes.";
            }
            cFancyMenu.Separator(menu);
            AddEditItems(menu);
            menu.Show(this, ptClient);
        }

        private void AddEditItems(ContextMenuStrip amenu) {
            bool blnSel = this.SelectionLength > 0;
            cFancyMenu.Item(amenu, "&Undo", cFancyMenu.GLYPH_UNDO, cFancyMenu.TINT_UNDO, "Ctrl+Z",
                this.CanUndo && !this.ReadOnly, delegate { this.Undo(); });
            cFancyMenu.Separator(amenu);
            cFancyMenu.Item(amenu, "Cu&t", cFancyMenu.GLYPH_CUT, cFancyMenu.TINT_CUT, "Ctrl+X",
                blnSel && !this.ReadOnly, delegate { CutRich(); });
            cFancyMenu.Item(amenu, "&Copy", cFancyMenu.GLYPH_COPY, cFancyMenu.TINT_COPY, "Ctrl+C",
                blnSel, delegate { CopyRich(false); });
            cFancyMenu.Item(amenu, "&Paste", cFancyMenu.GLYPH_PASTE, cFancyMenu.TINT_PASTE, "Ctrl+V",
                !this.ReadOnly && (Clipboard.ContainsText() || Clipboard.ContainsData(CNST_HTML_FORMAT)), delegate { PasteClean(); });
            cFancyMenu.Item(amenu, "&Delete", cFancyMenu.GLYPH_DELETE, cFancyMenu.TINT_DELETE, "Del",
                blnSel && !this.ReadOnly, delegate { ReplaceSelection(""); });
            cFancyMenu.Separator(amenu);
            cFancyMenu.Item(amenu, "Select &All", cFancyMenu.GLYPH_SELECT_ALL, cFancyMenu.TINT_SELECT, "Ctrl+A",
                this.TextLength > 0, delegate { this.SelectAll(); });
        }

        // WinForms' SelectedText setter clears the undo buffer; EM_REPLACESEL with wParam 1 keeps it,
        // so Ctrl+Z undoes a picked suggestion like any typing.
        private const int EM_REPLACESEL = 0x00C2;

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private void ReplaceSelection(string astrNew) {
            SendMessage(this.Handle, EM_REPLACESEL, new IntPtr(1), astrNew);
        }

        // Replaces through the selection so Ctrl+Z undoes it like any other edit.
        private void Replace(cSpellIssue aissue, string astrNew) {
            if (this.ReadOnly || aissue.Start + aissue.Length > this.TextLength) return;
            this.Select(aissue.Start, aissue.Length);
            ReplaceSelection(astrNew);
            this.Focus();
        }

        // "the the": remove the second one and the space before it.
        private void DeleteRepeat(cSpellIssue aissue) {
            if (this.ReadOnly || aissue.Start + aissue.Length > this.TextLength) return;
            int intStart = aissue.Start;
            int intLength = aissue.Length;
            string strText = this.Text;
            while (intStart > 0 && strText[intStart - 1] == ' ') { intStart--; intLength++; }
            this.Select(intStart, intLength);
            ReplaceSelection("");
            this.Focus();
        }

        // ================================================================ formatting (Story 7096)

        private const int WM_SETREDRAW     = 0x000B;
        private const int WM_CUT           = 0x0300;
        private const int WM_COPY          = 0x0301;
        private const int WM_PASTE         = 0x0302;
        private const int EM_GETCHARFORMAT = 0x043A;
        private const int EM_GETPARAFORMAT = 0x043D;
        private const int EM_SETCHARFORMAT = 0x0444;
        private const int EM_SETPARAFORMAT = 0x0447;
        private const int EM_GETSCROLLPOS  = 0x04DD;
        private const int EM_SETSCROLLPOS  = 0x04DE;
        private const int SCF_SELECTION    = 0x0001;
        private const int SCF_ALL          = 0x0004;
        private const uint CFM_BOLD        = 0x00000001;
        private const uint CFM_ITALIC      = 0x00000002;
        private const uint CFM_UNDERLINE   = 0x00000004;
        private const uint CFM_STRIKEOUT   = 0x00000008;
        private const uint CFM_FACE        = 0x20000000;
        private const uint CFM_COLOR       = 0x40000000;
        private const uint CFM_SIZE        = 0x80000000;
        private const uint CFE_BOLD        = 0x00000001;
        private const uint CFE_ITALIC      = 0x00000002;
        private const uint CFE_UNDERLINE   = 0x00000004;
        private const uint PFM_STARTINDENT = 0x00000001;
        private const uint PFM_OFFSET      = 0x00000004;
        private const uint PFM_NUMBERING   = 0x00000020;
        private const uint PFM_NUMBERINGSTYLE = 0x00002000;
        private const uint PFM_NUMBERINGTAB   = 0x00004000;
        private const uint PFM_NUMBERINGSTART = 0x00008000;
        private const short PFN_BULLET     = 1;
        private const short PFN_ARABIC     = 2;
        private const short PFNS_PERIOD    = 0x0200;
        public  const string CNST_HTML_FORMAT = "HTML Format";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CHARFORMAT2 {
            public int    cbSize;
            public uint   dwMask;
            public uint   dwEffects;
            public int    yHeight;
            public int    yOffset;
            public int    crTextColor;
            public byte   bCharSet;
            public byte   bPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szFaceName;
            public short  wWeight;
            public short  sSpacing;
            public int    crBackColor;
            public int    lcid;
            public int    dwReserved;
            public short  sStyle;
            public short  wKerning;
            public byte   bUnderlineType;
            public byte   bAnimation;
            public byte   bRevAuthor;
            public byte   bReserved1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PARAFORMAT2 {
            public int    cbSize;
            public uint   dwMask;
            public short  wNumbering;
            public short  wReserved;
            public int    dxStartIndent;
            public int    dxRightIndent;
            public int    dxOffset;
            public short  wAlignment;
            public short  cTabCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public int[] rgxTabs;
            public int    dySpaceBefore;
            public int    dySpaceAfter;
            public int    dyLineSpacing;
            public short  sStyle;
            public byte   bLineSpacingRule;
            public byte   bOutlineLevel;
            public short  wShadingWeight;
            public short  wShadingStyle;
            public short  wNumberingStart;
            public short  wNumberingStyle;
            public short  wNumberingTab;
            public short  wBorderSpace;
            public short  wBorderWidth;
            public short  wBorders;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        private static extern IntPtr SendCharFormat(IntPtr hWnd, int msg, IntPtr wParam, ref CHARFORMAT2 lParam);
        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        private static extern IntPtr SendParaFormat(IntPtr hWnd, int msg, IntPtr wParam, ref PARAFORMAT2 lParam);
        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        private static extern IntPtr SendPoint(IntPtr hWnd, int msg, IntPtr wParam, ref POINT lParam);
        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        private static extern IntPtr SendInt(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private bool mblnRaw;        // showing the marks (the text exactly as it is sent)
        private bool mblnInternal;   // this code is setting the text or the look itself
        private int  mintQuiet;      // this code is moving the selection itself: no FormatChanged

        // Raised when the selection's formatting may have changed, for the toolbar's pressed look.
        public event Action FormatChanged;

        private void RaiseFormatChanged() { if (FormatChanged != null) FormatChanged(); }

        protected override void OnSelectionChanged(EventArgs e) {
            base.OnSelectionChanged(e);
            if (mintQuiet == 0) RaiseFormatChanged();
        }

        // ---------------------------------------------------------------- what is sent

        // The box as markdown: what the agent is sent, what history and drafts keep.
        public string Markdown {
            get {
                if (mblnRaw || !this.IsHandleCreated) return cRichFormat.Normalize(this.Text);
                return cRichFormat.ToMarkdown(cRichFormat.FromRtf(this.Rtf));
            }
        }

        // Puts markdown in the box, formatted. A text that would not come back exactly the same
        // (a code block, "* " bullets ...) goes in as plain text, so showing a prompt never changes it.
        public void SetMarkdown(string astrText) {
            string strText = cRichFormat.Normalize(astrText);
            if (mblnRaw || !this.IsHandleCreated) { this.Text = strText; return; }
            List<cFmtPara> lst = cRichFormat.FromMarkdown(strText);
            if (lst == null || !cRichFormat.HasFormatting(lst)) { this.Text = strText; return; }
            LoadAll(lst);
        }

        // Plain text set from outside (a cleared box, a slash command, a draft) starts with no
        // formatting: RichEdit would otherwise carry the old bold or bullet into it.
        public override string Text {
            get { return base.Text; }
            set {
                base.Text = value;
                if (!mblnInternal && this.IsHandleCreated) ClearFormats();
            }
        }

        private void LoadAll(List<cFmtPara> alst) {
            mblnInternal = true;
            try {
                this.Rtf = cRichFormat.ToRtf(alst, this.Font.Name, this.Font.SizeInPoints, false);
                // The last paragraph has no paragraph mark of its own, so RichEdit drew a numbered one
                // as "3) three", out of the list: give it its own format, as InsertParas does.
                cFmtPara last = alst.Count > 0 ? alst[alst.Count - 1] : null;
                if (last != null && last.List != cFmtPara.LIST_NONE) {
                    mintQuiet++;
                    try {
                        base.Select(this.TextLength, 0);
                        SetParaFormatHere(last.List, last.Level, NumberOfLast(alst));
                        base.Select(0, 0);
                    } finally { mintQuiet--; }
                }
                NormalizeLook();
            } finally { mblnInternal = false; }
            RaiseFormatChanged();
        }

        // Bold, italic and lists off everywhere, and the box's own font and color.
        private void ClearFormats() {
            int intStart = this.SelectionStart, intLen = this.SelectionLength;
            Redraw(false);
            mintQuiet++;
            try {
                CHARFORMAT2 cf = NewCharFormat();
                cf.dwMask = CFM_BOLD | CFM_ITALIC | CFM_UNDERLINE | CFM_STRIKEOUT;
                SendCharFormat(this.Handle, EM_SETCHARFORMAT, new IntPtr(SCF_ALL), ref cf);
                NormalizeLook();
                base.SelectAll();
                SetParaFormatHere(cFmtPara.LIST_NONE, 0);
                base.Select(intStart, intLen);
            } finally {
                mintQuiet--;
                Redraw(true);
            }
            RaiseFormatChanged();
        }

        // The box's own face, size and color on every character (a paste or a load brings its own).
        private void NormalizeLook() {
            if (!this.IsHandleCreated) return;
            CHARFORMAT2 cf = NewCharFormat();
            cf.dwMask      = CFM_FACE | CFM_SIZE | CFM_COLOR;
            cf.szFaceName  = this.Font.Name;
            cf.yHeight     = (int)Math.Round(this.Font.SizeInPoints * 20);
            cf.crTextColor = ColorTranslator.ToWin32(this.ForeColor);
            SendCharFormat(this.Handle, EM_SETCHARFORMAT, new IntPtr(SCF_ALL), ref cf);
        }

        private static CHARFORMAT2 NewCharFormat() {
            CHARFORMAT2 cf = new CHARFORMAT2();
            cf.cbSize = Marshal.SizeOf(typeof(CHARFORMAT2));
            cf.szFaceName = "";
            return cf;
        }

        private static PARAFORMAT2 NewParaFormat() {
            PARAFORMAT2 pf = new PARAFORMAT2();
            pf.cbSize = Marshal.SizeOf(typeof(PARAFORMAT2));
            pf.rgxTabs = new int[32];
            return pf;
        }

        // A new font (the zoom, a theme) must not wipe the formatting: RichTextBox sets bold and italic
        // with the font on every character, so the text is kept as RTF and put back under the new font.
        public override Font Font {
            get { return base.Font; }
            set {
                if (!this.IsHandleCreated || mblnRaw) { base.Font = value; return; }
                List<cFmtPara> lst = cRichFormat.FromRtf(this.Rtf);
                if (!cRichFormat.HasFormatting(lst)) { base.Font = value; return; }
                int intStart = this.SelectionStart, intLen = this.SelectionLength;
                POINT pt = ScrollPos();
                Redraw(false);
                mintQuiet++;
                try {
                    base.Font = value;
                    LoadAll(lst);
                    base.Select(intStart, intLen);
                    SetScrollPos(pt);
                } finally { mintQuiet--; Redraw(true); }
            }
        }

        protected override void OnForeColorChanged(EventArgs e) {
            base.OnForeColorChanged(e);
            NormalizeLook();
        }

        // ---------------------------------------------------------------- show the marks

        // The </> button (as in Echo): the text exactly as it is sent, marks and all, to fix by hand.
        // Off again, the marks become formatting.
        public bool ShowMarks {
            get { return mblnRaw; }
            set {
                if (value == mblnRaw) return;
                if (value) {
                    string strMd = this.Markdown;
                    mblnRaw = true;
                    this.Text = strMd;
                } else {
                    string strMd = cRichFormat.Normalize(this.Text);
                    mblnRaw = false;
                    SetMarkdown(strMd);
                }
                this.SelectionStart = this.TextLength;
                RaiseFormatChanged();
            }
        }

        // ---------------------------------------------------------------- the commands

        public bool SelectionIsBold   { get { return HasEffect(CFM_BOLD, CFE_BOLD); } }
        public bool SelectionIsItalic { get { return HasEffect(CFM_ITALIC, CFE_ITALIC); } }
        public bool SelectionIsUnderline { get { return HasEffect(CFM_UNDERLINE, CFE_UNDERLINE); } }

        private bool HasEffect(uint acfm, uint acfe) {
            if (!this.IsHandleCreated || mblnRaw) return false;
            CHARFORMAT2 cf = NewCharFormat();
            SendCharFormat(this.Handle, EM_GETCHARFORMAT, new IntPtr(SCF_SELECTION), ref cf);
            return (cf.dwMask & acfm) != 0 && (cf.dwEffects & acfe) != 0;
        }

        public void ToggleBold()   { ToggleEffect(CFM_BOLD, CFE_BOLD); }
        public void ToggleItalic() { ToggleEffect(CFM_ITALIC, CFE_ITALIC); }
        public void ToggleUnderline() { ToggleEffect(CFM_UNDERLINE, CFE_UNDERLINE); }

        private void ToggleEffect(uint acfm, uint acfe) {
            if (mblnRaw || this.ReadOnly || !this.IsHandleCreated) return;
            bool blnOn = !HasEffect(acfm, acfe);
            CHARFORMAT2 cf = NewCharFormat();
            cf.dwMask    = acfm;
            cf.dwEffects = blnOn ? acfe : 0;
            SendCharFormat(this.Handle, EM_SETCHARFORMAT, new IntPtr(SCF_SELECTION), ref cf);
            RaiseFormatChanged();
        }

        // The list kind (cFmtPara.LIST_*) and level of the paragraph the caret is in.
        // Read where the selection is, so the selection never moves for it.
        public int CaretList {
            get {
                if (!this.IsHandleCreated || mblnRaw) return cFmtPara.LIST_NONE;
                PARAFORMAT2 pf = NewParaFormat();
                SendParaFormat(this.Handle, EM_GETPARAFORMAT, IntPtr.Zero, ref pf);
                if (pf.wNumbering == 0) return cFmtPara.LIST_NONE;
                return pf.wNumbering == PFN_BULLET ? cFmtPara.LIST_BULLET : cFmtPara.LIST_NUMBER;
            }
        }

        private int ParaAt(int aintPos, out int aintLevel) {
            aintLevel = 0;
            if (!this.IsHandleCreated || mblnRaw) return cFmtPara.LIST_NONE;
            int intStart = this.SelectionStart, intLen = this.SelectionLength;
            bool blnMove = aintPos != intStart || intLen != 0;
            mintQuiet++;
            try {
                if (blnMove) base.Select(aintPos, 0);
                PARAFORMAT2 pf = NewParaFormat();
                SendParaFormat(this.Handle, EM_GETPARAFORMAT, IntPtr.Zero, ref pf);
                if (blnMove) base.Select(intStart, intLen);
                return ListOf(pf, out aintLevel);
            } finally { mintQuiet--; }
        }

        private static int ListOf(PARAFORMAT2 pf, out int aintLevel) {
            aintLevel = 0;
            if (pf.wNumbering == 0) return cFmtPara.LIST_NONE;
            // A list's top level sits one step in (see cRichFormat.CNST_LIST_FIRST_STEPS).
            aintLevel = Math.Max(0, Math.Min(cRichFormat.CNST_MAX_LEVEL, pf.dxStartIndent / cRichFormat.CNST_LEVEL_TWIPS - (cRichFormat.CNST_LIST_FIRST_STEPS - 1)));
            return pf.wNumbering == PFN_BULLET ? cFmtPara.LIST_BULLET : cFmtPara.LIST_NUMBER;
        }

        // Sets the list kind and level of the paragraph(s) the selection is in now.
        private void SetParaFormatHere(int aintList, int aintLevel) { SetParaFormatHere(aintList, aintLevel, 1); }

        // The number the last paragraph of a list shows, counted as cRichFormat.ToRtf counts.
        private static int NumberOfLast(List<cFmtPara> alst) {
            int[] aintCount = new int[cRichFormat.CNST_MAX_LEVEL + 2];
            int intN = 1;
            foreach (cFmtPara para in alst) {
                if (para.List == cFmtPara.LIST_NONE) { Array.Clear(aintCount, 0, aintCount.Length); continue; }
                int intLevel = Math.Max(0, Math.Min(cRichFormat.CNST_MAX_LEVEL, para.Level));
                for (int k = intLevel + 1; k < aintCount.Length; k++) aintCount[k] = 0;
                if (para.List == cFmtPara.LIST_NUMBER) aintCount[intLevel]++; else aintCount[intLevel] = 0;
                intN = Math.Max(1, aintCount[intLevel]);
            }
            return intN;
        }

        private void SetParaFormatHere(int aintList, int aintLevel, int aintStart) {
            PARAFORMAT2 pf = NewParaFormat();
            pf.dwMask = PFM_NUMBERING | PFM_STARTINDENT | PFM_OFFSET | PFM_NUMBERINGSTYLE | PFM_NUMBERINGTAB | PFM_NUMBERINGSTART;
            if (aintList != cFmtPara.LIST_NONE) {
                pf.wNumbering      = aintList == cFmtPara.LIST_BULLET ? PFN_BULLET : PFN_ARABIC;
                pf.dxStartIndent   = cRichFormat.CNST_LEVEL_TWIPS * (aintLevel + cRichFormat.CNST_LIST_FIRST_STEPS - 1);
                pf.dxOffset        = cRichFormat.CNST_LEVEL_TWIPS;
                pf.wNumberingStyle = aintList == cFmtPara.LIST_NUMBER ? PFNS_PERIOD : (short)0;
                pf.wNumberingTab   = (short)cRichFormat.CNST_LEVEL_TWIPS;
                pf.wNumberingStart = (short)Math.Max(1, aintStart);
            }
            SendParaFormat(this.Handle, EM_SETPARAFORMAT, IntPtr.Zero, ref pf);
        }

        // The start of each paragraph the selection touches.
        private List<int> SelectedParas() {
            List<int> lst = new List<int>();
            string strText = this.Text;
            int intStart = this.SelectionStart;
            int intEnd   = intStart + this.SelectionLength;
            if (intEnd > intStart && intEnd <= strText.Length && strText[intEnd - 1] == '\n') intEnd--;
            int p = intStart > 0 ? strText.LastIndexOf('\n', intStart - 1) + 1 : 0;
            while (true) {
                lst.Add(p);
                int intNext = strText.IndexOf('\n', p);
                if (intNext < 0 || intNext + 1 > intEnd) break;
                p = intNext + 1;
            }
            return lst;
        }

        // Each selected paragraph in turn: afnc gets its list kind and level and gives back the new ones.
        private delegate void ParaChange(ref int aintList, ref int aintLevel);

        private void ChangeParas(ParaChange afnc) {
            if (mblnRaw || this.ReadOnly || !this.IsHandleCreated) return;
            int intStart = this.SelectionStart, intLen = this.SelectionLength;
            POINT pt = ScrollPos();
            List<int> lst = SelectedParas();
            Redraw(false);
            mintQuiet++;
            try {
                foreach (int p in lst) {
                    int intLevel;
                    int intList = ParaAt(p, out intLevel);
                    int intNewList = intList, intNewLevel = intLevel;
                    afnc(ref intNewList, ref intNewLevel);
                    if (intNewList == intList && intNewLevel == intLevel) continue;
                    base.Select(p, 0);
                    SetParaFormatHere(intNewList, intNewList == cFmtPara.LIST_NONE ? 0 : intNewLevel);
                }
                base.Select(intStart, intLen);
                SetScrollPos(pt);
            } finally {
                mintQuiet--;
                Redraw(true);
            }
            RaiseFormatChanged();
        }

        // Bullets / Numbers: on for every selected paragraph, or off when they all have it already.
        public void ToggleList(int aintKind) {
            bool blnAll = true;
            int intLevel;
            foreach (int p in SelectedParas()) if (ParaAt(p, out intLevel) != aintKind) { blnAll = false; break; }
            ChangeParas(delegate(ref int l, ref int v) {
                if (blnAll) { l = cFmtPara.LIST_NONE; v = 0; }
                else { if (l == cFmtPara.LIST_NONE) v = 0; l = aintKind; }
            });
        }

        // Indent: a list line moves in a level; a plain line becomes a bullet (as in Echo).
        public void IndentLines() {
            ChangeParas(delegate(ref int l, ref int v) {
                if (l == cFmtPara.LIST_NONE) { l = cFmtPara.LIST_BULLET; v = 0; }
                else v = Math.Min(cRichFormat.CNST_MAX_LEVEL, v + 1);
            });
        }

        // Outdent: a list line moves out a level; at the top it stops being a list.
        public void OutdentLines() {
            ChangeParas(delegate(ref int l, ref int v) {
                if (l == cFmtPara.LIST_NONE) return;
                if (v > 0) v--; else l = cFmtPara.LIST_NONE;
            });
        }

        private POINT ScrollPos() {
            POINT pt = new POINT();
            if (this.IsHandleCreated) SendPoint(this.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref pt);
            return pt;
        }

        private void SetScrollPos(POINT apt) {
            if (this.IsHandleCreated) SendPoint(this.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref apt);
        }

        private void Redraw(bool ablnOn) {
            if (!this.IsHandleCreated) return;
            SendInt(this.Handle, WM_SETREDRAW, new IntPtr(ablnOn ? 1 : 0), IntPtr.Zero);
            if (ablnOn) this.Invalidate();
        }

        // ---------------------------------------------------------------- keys

        // Tab belongs to the box on a list line (indent / outdent); elsewhere it moves on, as before.
        protected override bool IsInputKey(Keys keyData) {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Tab && (keyData & (Keys.Control | Keys.Alt)) == 0 && !mblnRaw
                && this.IsHandleCreated && CaretList != cFmtPara.LIST_NONE) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);                      // the compose box's own keys first (Enter sends ...)
            if (e.Handled || e.SuppressKeyPress) return;
            if (FormatKey(e)) { e.Handled = true; e.SuppressKeyPress = true; }
        }

        private bool FormatKey(KeyEventArgs e) {
            Keys k = e.KeyCode;
            if (e.Alt) return false;                // AltGr characters and the menus
            if (e.Control && !e.Shift) {
                switch (k) {
                    case Keys.C: case Keys.Insert: CopyRich(false); return true;
                    case Keys.X: CutRich(); return true;
                    case Keys.V: PasteClean(); return true;
                    case Keys.B: ToggleBold(); return true;
                    case Keys.I: ToggleItalic(); return true;
                    case Keys.U: ToggleUnderline(); return true;   // Story 7096, round two
                }
            }
            if (e.Control && e.Shift) {
                if (k == Keys.D8) { ToggleList(cFmtPara.LIST_BULLET); return true; }
                if (k == Keys.D7) { ToggleList(cFmtPara.LIST_NUMBER); return true; }
            }
            if (e.Shift && !e.Control) {
                if (k == Keys.Insert) { PasteClean(); return true; }
                if (k == Keys.Delete && this.SelectionLength > 0) { CutRich(); return true; }
            }
            if (e.Control && !AllowedControlKey(k, e.Shift)) return true;   // RichEdit's other formatting keys: off
            if (k == Keys.Enter && e.Shift && !e.Control) {
                if (this.ReadOnly) return true;
                // An empty list line ends the list; anywhere else a new paragraph (never RichEdit's soft
                // line break, which the agent would not see as a line).
                if (!mblnRaw && CaretList != cFmtPara.LIST_NONE && CurrentLineText().Trim().Length == 0) {
                    ChangeParas(delegate(ref int l, ref int v) { l = cFmtPara.LIST_NONE; v = 0; });
                    return true;
                }
                ReplaceSelection("\r");
                return true;
            }
            if (k == Keys.Tab && !e.Control && !mblnRaw && CaretList != cFmtPara.LIST_NONE) {
                if (e.Shift) OutdentLines(); else IndentLines();
                return true;
            }
            return false;
        }

        // Ctrl keys that stay: editing and moving, never a look the agent cannot be sent.
        private static bool AllowedControlKey(Keys ak, bool ablnShift) {
            switch (ak) {
                case Keys.A: case Keys.Z: case Keys.Y: case Keys.Back: case Keys.Delete:
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End:
                case Keys.PageUp: case Keys.PageDown: case Keys.Enter: case Keys.ControlKey: case Keys.ShiftKey:
                case Keys.Menu: case Keys.Tab:
                    return true;
            }
            return false;
        }

        private string CurrentLineText() {
            string strText = this.Text;
            int intAt = Math.Min(this.SelectionStart, strText.Length);
            int a = intAt > 0 ? strText.LastIndexOf('\n', intAt - 1) + 1 : 0;
            int b = strText.IndexOf('\n', intAt);
            if (b < 0) b = strText.Length;
            return strText.Substring(a, b - a);
        }

        // ---------------------------------------------------------------- clipboard

        // Copy: the selection (or, with ablnAllIfNone, everything when nothing is selected) as HTML,
        // RTF and markdown text, so a paste anywhere keeps the look and the agent reads the marks.
        public string CopyRich(bool ablnAllIfNone) {
            bool blnSel = this.SelectionLength > 0;
            if (!blnSel && !ablnAllIfNone) return null;
            List<cFmtPara> lst;
            if (mblnRaw) {
                string strMd = blnSel ? this.SelectedText : this.Text;
                lst = cRichFormat.FromMarkdown(strMd) ?? cRichFormat.Plain(strMd);
            } else {
                lst = cRichFormat.FromRtf(blnSel ? this.SelectedRtf : this.Rtf);
            }
            string strText = cRichFormat.ToMarkdown(lst);
            if (strText.Length == 0) return null;
            try {
                DataObject d = new DataObject();
                d.SetData(DataFormats.UnicodeText, strText.Replace("\n", "\r\n"));
                if (cRichFormat.HasFormatting(lst)) {
                    d.SetData(DataFormats.Rtf, cRichFormat.ToRtf(lst, "Calibri", 11F, false));
                    d.SetData(CNST_HTML_FORMAT, new MemoryStream(cRichFormat.ClipboardHtml(cRichFormat.ToHtml(lst))));
                }
                Clipboard.SetDataObject(d, true);
                return strText;
            } catch (Exception) {
                return null;
            }
        }

        public void CutRich() {
            if (this.ReadOnly || this.SelectionLength == 0) return;
            if (CopyRich(false) != null) ReplaceSelection("");
        }

        // Paste: a copy whose HTML holds bold, italic or lists comes in with those (and nothing else:
        // no fonts, colors or pictures); anything else comes in as plain text.
        public void PasteClean() {
            if (this.ReadOnly) return;
            IDataObject d;
            try { d = Clipboard.GetDataObject(); } catch (Exception) { return; }
            if (d == null) return;
            if (!mblnRaw) {
                string strHtml = ReadHtml(d);
                if (strHtml != null && cRichFormat.HtmlHasFormatting(strHtml)) {
                    List<cFmtPara> lst = cRichFormat.FromHtml(strHtml);
                    if (lst.Count > 0 && cRichFormat.HasFormatting(lst)) { InsertParas(lst); return; }
                }
            }
            string strText = null;
            try { strText = d.GetData(DataFormats.UnicodeText) as string ?? d.GetData(DataFormats.Text) as string; } catch (Exception) { }
            if (String.IsNullOrEmpty(strText)) return;
            ReplaceSelection(cRichFormat.Normalize(strText).Replace("\n", "\r"));
            this.ScrollToCaret();
        }

        // Puts paragraphs in at the caret, in the box's own face, size and color. One plain
        // paragraph goes in inline and leaves the line's list as it was.
        public void InsertParas(List<cFmtPara> alst) {
            if (this.ReadOnly || alst == null || alst.Count == 0) return;
            bool blnInline = alst.Count == 1 && alst[0].List == cFmtPara.LIST_NONE;
            int intStart = this.SelectionStart;
            mblnInternal = true;
            try {
                this.SelectedRtf = cRichFormat.ToRtf(alst, this.Font.Name, this.Font.SizeInPoints, blnInline);
                // The last paragraph has no paragraph mark of its own, so it took the format of the line it
                // landed in: give it its own.
                if (!blnInline) {
                    cFmtPara last = alst[alst.Count - 1];
                    mintQuiet++;
                    try { SetParaFormatHere(last.List, last.Level); } finally { mintQuiet--; }
                }
                NormalizeLook();
            } finally { mblnInternal = false; }
            this.ScrollToCaret();
            RaiseFormatChanged();
        }

        // The clipboard's HTML as text. Chrome, Edge and Office put UTF-8 bytes there; .NET can hand
        // them back as a stream or as a string.
        private static string ReadHtml(IDataObject ad) {
            object o;
            try { o = ad.GetData(CNST_HTML_FORMAT); } catch (Exception) { return null; }
            MemoryStream ms = o as MemoryStream;
            if (ms != null) {
                byte[] ab = ms.ToArray();
                int n = ab.Length;
                while (n > 0 && ab[n - 1] == 0) n--;
                return Encoding.UTF8.GetString(ab, 0, n);
            }
            return o as string;
        }
    }
}

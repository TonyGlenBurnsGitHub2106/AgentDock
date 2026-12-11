using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // The compose box's text box with spell checking (Story 6911). Still a plain Windows TextBox,
    // so typing, selecting, pasting, Ctrl+Z and line breaks behave exactly as before; the checking
    // is laid on top:
    //   - a short pause after typing, the text goes to Windows' spell checker (cSpellChecker),
    //   - each problem gets a red wavy underline, drawn after the box paints itself,
    //   - right-click on an underlined word: Windows' suggestions, Add to dictionary, Ignore,
    //     then the usual Undo / Cut / Copy / Paste / Delete / Select All.
    //   - Story 7074: the right-click menu is the dock's own fancy one (cFancyMenu) EVERYWHERE in the
    //     box, not only on a marked word, in the compose box theme's colors (MenuTheme).
    // The word under the caret is not marked while you are still typing it. Things that are not
    // prose are skipped: a slash command, and any word inside a token holding a path, a URL, code
    // punctuation, a digit, ALL CAPS or camelCase.
    internal sealed class cSpellTextBox : TextBox {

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
                blnSel && !this.ReadOnly, delegate { this.Cut(); });
            cFancyMenu.Item(amenu, "&Copy", cFancyMenu.GLYPH_COPY, cFancyMenu.TINT_COPY, "Ctrl+C",
                blnSel, delegate { this.Copy(); });
            cFancyMenu.Item(amenu, "&Paste", cFancyMenu.GLYPH_PASTE, cFancyMenu.TINT_PASTE, "Ctrl+V",
                !this.ReadOnly && Clipboard.ContainsText(), delegate { this.Paste(); });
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
    }
}

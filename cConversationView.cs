using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // Run conversation (Story 6845): the pane's conversation as chat bubbles, newest at the
    // bottom. Your prompts sit at the right in rounder bubbles, the agent's answers at the left in
    // squarer ones, each in its own theme colors and outlined. Only what was said is shown: no
    // thinking, no tool calls. A long one is cut short in its bubble. Right-clicking a bubble
    // offers Reply (the text quoted into the box, ReplyClicked, Story 6854), Popup (the whole
    // text in the answer window, BubbleClicked) and Copy (Tony, 2026-11-25: "don't do the popup
    // on click ... right click a message, then popup from a context menu, or copy"). A left
    // click does nothing.
    internal sealed class cConversationView : Panel {

        private const int CNST_MARGIN        = 10;   // from the sides of the view
        private const int CNST_SHOW_LINES    = 14;   // a longer one is cut short in its bubble
        private const int CNST_SHOW_CHARS    = 1500;
        private const string CNST_MORE       = "\r\n... right-click, Popup, to read all of it";

        private sealed class Bubble {
            public cHistoryEntry Entry;
            public string        Shown;
            public Rectangle     Box;       // in content coordinates, the bubble itself
            public Point         CaptionAt;
            public bool          ShowCaption;   // only the first of a run from the same speaker
            // Story 7075: a reply's quote, drawn as a small offset bubble tucked behind its top.
            public string        Quote;         // the snippet shown, or null
            public bool          QuoteFromAnswer;
            public Rectangle     QuoteBox;      // in content coordinates
            // Story 7096, round two: a prompt with formatting, laid out to draw formatted (null = plain text).
            public cRichLayout.Laid Rich;
        }

        private readonly Font mfntQuote     = new Font("Segoe UI", 8.5F);
        private readonly Font mfntQuoteHead = new Font("Segoe UI", 7.75F, FontStyle.Bold);
        private const int CNST_QUOTE_INSET   = 26;   // how far the quote sits in from the reply's edge
        private const int CNST_QUOTE_TUCK    = 0;    // Story 7075 follow-up: nothing covers the quote (Tony: "The reply overlaps the quote bubble")
        private const int CNST_QUOTE_GAP     = 12;   // the room between the quote and its reply (Tony: 6 sat the reply "slightly too high")
        private const int CNST_QUOTE_PAD     = 7;

        private readonly List<Bubble> mlstBubbles = new List<Bubble>();
        private List<cHistoryEntry> mlstEntries = new List<cHistoryEntry>();

        // A question read off a Claude pane's screen (Story 6886): Claude Code sometimes never
        // writes a question into its record, so the dock shows the one on screen instead. It
        // comes after the record's messages while it waits, and goes when the screen moves on.
        private cHistoryEntry mentScreenQ;

        private List<cHistoryEntry> mlstAll;
        private List<cHistoryEntry> mlstAllFrom;

        private List<cHistoryEntry> AllEntries {
            get {
                if (mentScreenQ == null) return mlstEntries;
                if (mlstAll == null || mlstAllFrom != mlstEntries || mlstAll[mlstAll.Count - 1] != mentScreenQ) {
                    mlstAll = new List<cHistoryEntry>(mlstEntries);
                    mlstAll.Add(mentScreenQ);
                    mlstAllFrom = mlstEntries;
                }
                return mlstAll;
            }
        }

        public void SetScreenQuestion(cHistoryEntry aent) {
            string strOld = mentScreenQ == null ? null : mentScreenQ.Text;
            string strNew = aent == null ? null : aent.Text;
            if (strOld == strNew) return;
            mentScreenQ = aent;
            mblnPinned = true;
            Relayout();
        }
        private readonly Font mfntCaption = new Font("Segoe UI", 8F);
        private readonly Font mfntNote    = new Font("Segoe UI", 8.5F, FontStyle.Bold);
        private static readonly string CNST_NOTE_MARK = ((char)0x25A0).ToString() + "  ";   // a stop square
        private cComposeTheme mTheme = cComposeTheme.Named(cComposeTheme.CNST_DEFAULT);
        private Bubble mHover;
        private string mstrMessage = "";
        private int    mintLaidOutWidth = -1;

        public event Action<cHistoryEntry> BubbleClicked;
        public event Action<cHistoryEntry> ReplyClicked;   // Reply on the right-click menu (Story 6854)

        public cConversationView() {
            this.SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.AutoScroll = true;
            this.Font       = new Font("Segoe UI", 9.75F);
            ApplyTheme(mTheme);
        }

        public void ApplyTheme(cComposeTheme aTheme) {
            ApplyTheme(aTheme, mStyle);
        }

        // The colors and the bubble style (Story 6846). A new style can change every bubble's
        // size (Plain is full width, a tail takes room), so the view is laid out again.
        public void ApplyTheme(cComposeTheme aTheme, cBubbleStyle aStyle) {
            ApplyTheme(aTheme, aStyle, mFont);
        }

        // The colors, the bubble style and the font (Story 6846). A new style or font can change
        // every bubble's size, so the view is laid out again.
        public void ApplyTheme(cComposeTheme aTheme, cBubbleStyle aStyle, cConversationFont aFont) {
            mTheme = aTheme;
            bool blnNewLayout = aStyle != mStyle || (aFont != null && aFont != mFont);
            mStyle = aStyle ?? cBubbleStyle.Named(cBubbleStyle.CNST_DEFAULT);
            if (aFont != null && aFont != mFont) {
                mFont = aFont;
                Font fntOld = this.Font;
                this.Font = aFont.Create();
                if (fntOld != null && fntOld != this.Font) fntOld.Dispose();
            }
            this.BackColor = aTheme.IsSystem ? SystemColors.Window : aTheme.InputBack;
            cComposeTheme.ThemeScrollBars(this, aTheme);
            if (blnNewLayout) Relayout();
            Invalidate();
        }

        private cConversationFont mFont = cConversationFont.Named(cConversationFont.CNST_DEFAULT);

        // How questions are drawn (Story 6874). Text draws them as any answer is drawn.
        private cQuestionStyle mQStyle = cQuestionStyle.Named(cQuestionStyle.CNST_DEFAULT);

        public void SetQuestionStyle(cQuestionStyle aStyle) {
            cQuestionStyle s = aStyle ?? cQuestionStyle.Named(cQuestionStyle.CNST_DEFAULT);
            if (s == mQStyle) return;
            mQStyle = s;
            Relayout();
        }

        private bool Drawn(cHistoryEntry aEntry) {
            return aEntry.Questions != null && mQStyle.Kind != eQuestionKind.Text;
        }

        // Your answer to a question, with a check mark, in every style but Text.
        private string ShownText(cHistoryEntry aEntry) {
            if (aEntry.Answer != null && mQStyle.Kind != eQuestionKind.Text) return CNST_CHECK + "  " + aEntry.Answer;
            return Shorten(aEntry.Text);
        }

        private const string CNST_CHECK = "\u2713";
        private const int CNST_BAND   = 4;     // Card: room under the band's text
        private const int CNST_ACCENT = 6;     // Accent: the bar's width

        private cBubbleStyle mStyle = cBubbleStyle.Named(cBubbleStyle.CNST_DEFAULT);
        private const int CNST_TAIL   = 8;     // how far a tail sticks out from its bubble
        private const int CNST_BAR    = 4;     // Plain: the bar at the left of each row
        private const int CNST_SHADOW = 3;     // how far a shadow falls

        // Working (Story 6846): while the agent has not finished its answer, a marker sits at the
        // bottom of the conversation, "Agent is working...", with dots that move.
        private bool  mblnWorking;
        private int   mintDots;
        private readonly Timer mtmrDots = new Timer();
        private const int CNST_WORKING_H = 30;

        public void SetWorking(bool ablnWorking) {
            if (ablnWorking == mblnWorking) return;
            mblnWorking = ablnWorking;
            if (mtmrDots.Interval != 450) {
                mtmrDots.Interval = 450;
                mtmrDots.Tick += delegate { mintDots = (mintDots + 1) % 4; Invalidate(); };
            }
            if (ablnWorking) mtmrDots.Start(); else mtmrDots.Stop();
            Relayout();
        }

        // A line shown in the middle when there is nothing to show ("Pick a pane ...").
        public void SetMessage(string astrMessage) {
            DropScreenMenu();
            mastrScreen = null;
            mstrMessage = astrMessage ?? "";
            if (mlstEntries.Count > 0) { mlstEntries = new List<cHistoryEntry>(); mblnPinned = true; Relayout(); }
            Invalidate();
        }

        // The pane's own screen under a caption, while it has no conversation to show (Story 6852:
        // a new pane's card said only "No conversation yet" while the terminal behind it, hidden
        // in conversation mode, was starting or asking a question). Blank lines at the end are
        // dropped. Redrawn only when the text changes.
        private string[] mastrScreen;
        private readonly Font mfntScreen = new Font("Consolas", 9F);

        public void SetScreen(string astrCaption, string[] aastrLines) {
            DropScreenMenu();
            List<string> lst = new List<string>(aastrLines ?? new string[0]);
            while (lst.Count > 0 && lst[lst.Count - 1].Trim().Length == 0) lst.RemoveAt(lst.Count - 1);
            while (lst.Count > 0 && lst[0].Trim().Length == 0) lst.RemoveAt(0);
            string[] a = lst.ToArray();
            if (mlstEntries.Count > 0) { mlstEntries = new List<cHistoryEntry>(); mblnPinned = true; Relayout(); }
            if (mastrScreen != null && mstrMessage == (astrCaption ?? "") && String.Join("|", mastrScreen) == String.Join("|", a)) return;
            mstrMessage = astrCaption ?? "";
            mastrScreen = a;
            Invalidate();
        }

        // A menu a slash command shows, read off the pane's screen and drawn as a card (Story 7111,
        // asked: "when I say /resume and other slash commands, the options are presented in a non
        // cosmetic way"). It takes the place of the screen's raw lines. A row clicked raises
        // MenuRowClicked with its index in the menu's Rows; a key cap clicked raises MenuKeyClicked
        // with what to type. Redrawn only when what it shows changes.
        private cScreenMenu mScreenMenu;
        private readonly List<cScreenMenuCard.Hit> mlstMenuHits = new List<cScreenMenuCard.Hit>();
        private int mintMenuCard;
        private int mintMenuHover = -1;
        private cScreenMenuHint mHintHover;

        public event Action<int>    MenuRowClicked;
        public event Action<string> MenuKeyClicked;

        public cScreenMenu ScreenMenu { get { return mScreenMenu; } }

        public void SetScreenMenu(cScreenMenu aMenu) {
            if (aMenu == null) { DropScreenMenu(); Invalidate(); return; }
            bool blnNew = mScreenMenu == null || mScreenMenu.Command != aMenu.Command || mScreenMenu.Title != aMenu.Title;
            if (!blnNew && mScreenMenu.Signature == aMenu.Signature) return;
            if (mlstEntries.Count > 0) mlstEntries = new List<cHistoryEntry>();
            mlstBubbles.Clear();
            mastrScreen = null;
            mstrMessage = "";
            mScreenMenu = aMenu;
            mblnPinned  = false;
            mintMenuHover = -1;
            mHintHover  = null;
            if (blnNew) this.AutoScrollPosition = Point.Empty;
            LayoutMenu();
            Invalidate();
        }

        private void DropScreenMenu() {
            if (mScreenMenu == null) return;
            mScreenMenu = null;
            mlstMenuHits.Clear();
            this.AutoScrollMinSize = Size.Empty;
        }

        // Measures the card for the current width, and keeps the cursor's row in sight.
        private void LayoutMenu() {
            if (mScreenMenu == null || !this.IsHandleCreated) return;
            int intWidth = Math.Max(160, this.ClientSize.Width - 2 * CNST_MARGIN);
            Rectangle rcCursor;
            int intPacked;
            using (Graphics g = this.CreateGraphics())
                intPacked = cScreenMenuCard.Layout(g, false, mScreenMenu, new Rectangle(CNST_MARGIN, CNST_MARGIN, intWidth, 0), 0,
                    this.Font, mTheme, -1, null, mlstMenuHits, 0, out rcCursor);
            mintMenuCard = cScreenMenuCard.CardHeight(intPacked);
            this.AutoScrollMinSize = new Size(0, cScreenMenuCard.TotalHeight(intPacked) + 2 * CNST_MARGIN);
            if (!rcCursor.IsEmpty) {
                int intTop = -this.AutoScrollPosition.Y, intView = this.ClientSize.Height;
                if (rcCursor.Top - 30 < intTop) this.AutoScrollPosition = new Point(0, Math.Max(0, rcCursor.Top - 30));
                else if (rcCursor.Bottom + 30 > intTop + intView) this.AutoScrollPosition = new Point(0, rcCursor.Bottom + 30 - intView);
            }
            RememberSpot();
        }

        private cScreenMenuCard.Hit MenuHitAt(Point aptClient) {
            Point pt = new Point(aptClient.X - this.AutoScrollPosition.X, aptClient.Y - this.AutoScrollPosition.Y);
            foreach (cScreenMenuCard.Hit h in mlstMenuHits) {
                if (!h.Box.Contains(pt)) continue;
                if (h.Row >= 0 && mScreenMenu != null && h.Row < mScreenMenu.Rows.Count && mScreenMenu.Rows[h.Row].IsHeader) continue;
                return h;
            }
            return null;
        }

        // The conversation, oldest first, read from the bottom up (Tony, 2026-11-25: "It should
        // be ascending"): the view opens at the newest message, at the bottom, and older ones are
        // above it. It stays pinned to the newest while new messages come in, until you scroll up
        // to read; scrolling back to the bottom pins it again. ablnToBottom (a new pane) pins it.
        public void SetEntries(List<cHistoryEntry> alstEntries, bool ablnToBottom) {
            List<cHistoryEntry> lst = alstEntries ?? new List<cHistoryEntry>();
            if (ablnToBottom) mblnPinned = true;
            if (!ablnToBottom && SameAs(lst)) return;
            // Anything new brings the view to the bottom, even when you had scrolled up to read
            // (Story 6886, Tony: "In run conversation, everything is supposed to go to the bottom").
            mblnPinned = true;
            mlstEntries = lst;
            mastrScreen = null;
            mScreenMenu = null;
            mstrMessage = lst.Count == 0 ? "No conversation yet." : "";
            Relayout();
        }

        // True while the view follows the newest message (see SetEntries).
        private bool mblnPinned = true;

        private bool SameAs(List<cHistoryEntry> alst) {
            if (alst.Count != mlstEntries.Count) return false;
            for (int i = 0; i < alst.Count; i++)
                if (alst[i].IsAnswer != mlstEntries[i].IsAnswer || alst[i].Text != mlstEntries[i].Text) return false;
            return true;
        }

        private bool IsAtBottom() {
            int intMax = this.AutoScrollMinSize.Height - this.ClientSize.Height;
            return intMax <= 0 || -this.AutoScrollPosition.Y >= intMax - 6;
        }

        // To the newest message. Done again once the window has laid itself out, because a
        // scroll set while the view is still being sized (the dock starting, the box growing)
        // is lost: that left the view sitting on the oldest messages (1.0.35).
        public void ScrollToBottom() {
            mblnPinned = true;
            ScrollNow();
            if (this.IsHandleCreated) this.BeginInvoke(new MethodInvoker(delegate { if (mblnPinned) ScrollNow(); }));
        }

        private void ScrollNow() {
            int intMax = Math.Max(0, this.AutoScrollMinSize.Height - this.ClientSize.Height);
            this.AutoScrollPosition = new Point(0, intMax);
            RememberSpot();
            Invalidate();
        }

        // Scrolling by hand decides whether the view keeps following the newest message.
        protected override void OnScroll(ScrollEventArgs se) {
            base.OnScroll(se);
            mblnPinned = IsAtBottom();
            RememberSpot();
        }

        // Ctrl + mouse wheel grows or shrinks the conversation's text, like Chrome (Story 7035),
        // instead of scrolling.
        public event Action<int> CtrlWheel;

        protected override void OnMouseWheel(MouseEventArgs e) {
            if (CtrlWheel != null && (Control.ModifierKeys & Keys.Control) == Keys.Control) {
                HandledMouseEventArgs hme = e as HandledMouseEventArgs;
                if (hme != null) hme.Handled = true;
                CtrlWheel(e.Delta);
                return;
            }
            base.OnMouseWheel(e);
            mblnPinned = IsAtBottom();
            RememberSpot();
        }

        // Story 7075 (Tony: "when I reply, the reply still overlaps the visible bubble until I say send"):
        // the view gets shorter from the BOTTOM when the box under it grows (the reply strip, or the bar
        // dragged up). Scrolled back to an older message, that slid what you were looking at under the box.
        // Now the bottom edge stays put: the view scrolls by however much its height changed, as a chat
        // app does. At the newest message it still follows the newest.
        private int mintLastHeight = -1;
        private int mintLastTop;

        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            int intOldHeight = mintLastHeight, intOldTop = mintLastTop;
            if (this.ClientSize.Width != mintLaidOutWidth) Relayout();
            else if (mblnPinned) ScrollNow();
            else if (intOldHeight > 0 && this.ClientSize.Height != intOldHeight) {
                int intMax = Math.Max(0, this.AutoScrollMinSize.Height - this.ClientSize.Height);
                int intTop = Math.Max(0, Math.Min(intMax, intOldTop + (intOldHeight - this.ClientSize.Height)));
                this.AutoScrollPosition = new Point(0, intTop);
                Invalidate();
            }
            RememberSpot();
        }

        // Where the view is, for the next resize. Kept on every scroll and every layout.
        private void RememberSpot() {
            mintLastHeight = this.ClientSize.Height;
            mintLastTop    = -this.AutoScrollPosition.Y;
        }

        protected override void OnVisibleChanged(EventArgs e) {
            base.OnVisibleChanged(e);
            if (this.Visible && mblnPinned) ScrollToBottom();
        }

        // Places every bubble for the current width.
        private void Relayout() {
            mlstBubbles.Clear();
            mHover = null;
            if (mScreenMenu != null) { mintLaidOutWidth = this.ClientSize.Width; LayoutMenu(); Invalidate(); return; }
            int intWidth = Math.Max(120, this.ClientSize.Width);
            mintLaidOutWidth = this.ClientSize.Width;
            // Plain and Notebook rows run the full width. A tail takes room at the speaker's side.
            bool blnFull = mStyle.Flat || mStyle.Underline;
            int intSide  = CNST_MARGIN + (mStyle.Tail ? CNST_TAIL : 0) + (mStyle.Glow ? 3 : 0);
            int intMaxBubble = blnFull ? Math.Max(80, intWidth - 2 * CNST_MARGIN)
                                       : Math.Max(80, (int)(intWidth * 0.82) - intSide);
            int intGap = mStyle.Gap + (mStyle.Shadow ? CNST_SHADOW : 0) + (mStyle.HardShadow ? 4 : 0);
            int intCaptionH  = mfntCaption.Height;
            int y = CNST_MARGIN;
            TextFormatFlags flags = TextFlags();
            cHistoryEntry prev = null;
            foreach (cHistoryEntry entry in AllEntries) {
                Bubble b = new Bubble();
                b.Entry = entry;
                b.ShowCaption = prev == null || prev.IsAnswer != entry.IsAnswer;
                prev = entry;
                b.Shown = ShownText(entry);
                if (entry.IsNote) {
                    // Story 7111: an event (Interrupted), a centered pill, never a speaker's bubble.
                    Size szNote = TextRenderer.MeasureText(CNST_NOTE_MARK + entry.Text, mfntNote);
                    int wn = Math.Min(Math.Max(80, intWidth - 2 * CNST_MARGIN), szNote.Width + 28);
                    int hn = mfntNote.Height + 12;
                    b.ShowCaption = false;
                    b.Box = new Rectangle((intWidth - wn) / 2, y, wn, hn);
                    y += hn + intGap;
                    mlstBubbles.Add(b);
                    continue;
                }
                if (Drawn(entry)) {
                    // A question in its own style (Story 6874): a fixed width, its height from
                    // laying it out. Banner runs the full width.
                    bool blnBanner = mQStyle.Kind == eQuestionKind.Banner;
                    int wq = blnBanner ? Math.Max(80, intWidth - 2 * CNST_MARGIN) : Math.Min(intMaxBubble, 620);
                    int xq = blnBanner ? CNST_MARGIN : intSide;
                    b.CaptionAt = new Point(xq + 4, y);
                    if (b.ShowCaption && !blnBanner) y += intCaptionH + 2;
                    else if (!b.ShowCaption) y -= intGap / 2;
                    int hq = QuestionLayout(null, new Rectangle(xq, y, wq, 0), entry);
                    b.Box = new Rectangle(xq, y, wq, hq);
                    y += hq + intGap;
                    mlstBubbles.Add(b);
                    continue;
                }
                string strQ, strR; bool blnQA;
                if (!entry.IsAnswer && cReplyQuote.TrySplit(entry.Text, out strQ, out blnQA, out strR)) {
                    b.Shown = Shorten(strR);
                    b.Quote = cReplyQuote.Snippet(strQ, 3, 320);
                    b.QuoteFromAnswer = blnQA;
                }
                Padding pad = Insets(entry.IsAnswer);
                // Story 7096, round two: your prompt shows its bold, italic, underline and lists, as you wrote them.
                // Story 7106: and the agent's answers too, drawn as the Popup draws them (bullets, not "- ").
                // A question's answer line (the check mark) stays as it is.
                if (entry.Answer == null || !b.Shown.StartsWith(CNST_CHECK, StringComparison.Ordinal)) {
                    List<cFmtPara> lstRich = cRichLayout.DisplayParasFor(b.Shown);
                    if (lstRich != null) {
                        using (Graphics gMeasure = this.CreateGraphics())
                            b.Rich = cRichLayout.Layout(gMeasure, lstRich, this.Font, Math.Max(20, intMaxBubble - pad.Horizontal));
                    }
                }
                Size szText = b.Rich != null ? b.Rich.Size : TextRenderer.MeasureText(b.Shown, this.Font,
                    new Size(Math.Max(20, intMaxBubble - pad.Horizontal), Int32.MaxValue), flags);
                int w = blnFull ? intMaxBubble : Math.Max(60, Math.Min(intMaxBubble, szText.Width + pad.Horizontal));
                if (mStyle.HeaderBand) w = Math.Max(w, TextRenderer.MeasureText("Agent", mfntCaption).Width + 2 * mStyle.Pad + 8);
                int h = szText.Height + pad.Vertical;
                int x = blnFull ? CNST_MARGIN : (entry.IsAnswer ? intSide : intWidth - intSide - w);
                b.CaptionAt = new Point(blnFull ? x + (mStyle.Flat ? mStyle.Pad + CNST_BAR : 0) : (entry.IsAnswer ? x + 4 : x + w - 4), y);
                // Card puts the speaker in its band, so nothing goes above the bubble.
                if (b.ShowCaption && !mStyle.HeaderBand) y += intCaptionH + 2;
                else if (!mStyle.HeaderBand) y -= intGap / 2;       // the same speaker again: closer together
                if (b.Quote != null) {
                    // Story 7075: the quote above, offset in from the reply's outer edge, its foot under the reply.
                    int wqMax = Math.Max(80, (int)(intMaxBubble * 0.78));
                    Size szQ = TextRenderer.MeasureText(b.Quote, mfntQuote, new Size(wqMax - 2 * CNST_QUOTE_PAD - 6, Int32.MaxValue), TextFlags());
                    int wq = Math.Max(TextRenderer.MeasureText("Replying to the agent", mfntQuoteHead).Width + 2 * CNST_QUOTE_PAD + 6,
                                      Math.Min(wqMax, szQ.Width + 2 * CNST_QUOTE_PAD + 6));
                    int hq = CNST_QUOTE_PAD + mfntQuoteHead.Height + 1 + szQ.Height + CNST_QUOTE_PAD + CNST_QUOTE_TUCK;
                    int xq = blnFull ? x + CNST_QUOTE_INSET : x + w - CNST_QUOTE_INSET - wq;
                    if (!blnFull && xq < CNST_MARGIN) xq = CNST_MARGIN;
                    b.QuoteBox = new Rectangle(xq, y, wq, hq);
                    y += hq + CNST_QUOTE_GAP;
                }
                b.Box = new Rectangle(x, y, w, h);
                y += h + intGap;
                mlstBubbles.Add(b);
            }
            mintContentEnd = y;
            this.AutoScrollMinSize = new Size(0, mlstBubbles.Count == 0 ? 0
                : y + (mblnWorking ? CNST_WORKING_H : 0) + (mstrAsking != null ? CNST_ASKING_H + 10 : 0));
            if (mblnPinned) ScrollToBottom();
            Invalidate();
        }

        // The room between a bubble's edge and its text, for the current style.
        private Padding Insets(bool ablnAnswer) {
            int p = mStyle.Pad;
            Padding pad = new Padding(p, p, p, p);
            if (mStyle.Flat) pad.Left += CNST_BAR;
            if (mStyle.Accent) { if (ablnAnswer) pad.Left += CNST_ACCENT; else pad.Right += CNST_ACCENT; }
            if (mStyle.HeaderBand) pad.Top += mfntCaption.Height + CNST_BAND;
            if (mStyle.Underline) { pad.Left = 2; pad.Right = 2; }
            // A pill's round ends would cut into the text.
            if (mStyle.PromptRadius >= 99) { pad.Left += 6; pad.Right += 6; }
            return pad;
        }

        private static TextFormatFlags TextFlags() {
            return TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix
                | TextFormatFlags.Left | TextFormatFlags.Top;
        }

        // The text as shown in its bubble: Windows line breaks, and cut short when long.
        private static string Shorten(string astrText) {
            string s = (astrText ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' ');
            bool blnCut = false;
            if (s.Length > CNST_SHOW_CHARS) { s = s.Substring(0, CNST_SHOW_CHARS); blnCut = true; }
            int intLines = 0;
            for (int i = 0; i < s.Length; i++) {
                if (s[i] != '\n') continue;
                if (++intLines >= CNST_SHOW_LINES) { s = s.Substring(0, i); blnCut = true; break; }
            }
            s = s.TrimEnd().Replace("\n", "\r\n");
            return blnCut ? s + CNST_MORE : s;
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (mScreenMenu != null) {
                Rectangle rcCursor;
                cScreenMenuCard.Layout(g, true, mScreenMenu,
                    new Rectangle(CNST_MARGIN, CNST_MARGIN, Math.Max(160, this.ClientSize.Width - 2 * CNST_MARGIN), 0),
                    this.AutoScrollPosition.Y, this.Font, mTheme, mintMenuHover, mHintHover, null, mintMenuCard, out rcCursor);
                return;
            }
            if (mlstBubbles.Count == 0 && mastrScreen != null) {
                int intCapWidth = Math.Max(10, this.ClientSize.Width - 24);
                TextFormatFlags tff = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                int intCapHeight = TextRenderer.MeasureText(g, mstrMessage, this.Font, new Size(intCapWidth, 0), tff).Height;
                Rectangle rcCap = new Rectangle(12, 10, intCapWidth, Math.Max(this.Font.Height, intCapHeight) + 4);
                TextRenderer.DrawText(g, mstrMessage, this.Font, rcCap, mTheme.Caption, tff);
                int y = rcCap.Bottom + 6;
                Color clrText = Color.FromArgb(mTheme.Caption.A, mTheme.Caption);
                // A menu or a list a command shows is at the bottom of the screen: when it all
                // does not fit, the last lines are shown.
                int intFit = Math.Max(1, (this.ClientSize.Height - y - 4) / mfntScreen.Height);
                int intFirst = Math.Max(0, mastrScreen.Length - intFit);
                for (int i = intFirst; i < mastrScreen.Length; i++) {
                    TextRenderer.DrawText(g, mastrScreen[i], mfntScreen, new Point(12, y), clrText, TextFormatFlags.NoPrefix);
                    y += mfntScreen.Height;
                }
                return;
            }
            if (mlstBubbles.Count == 0) {
                TextRenderer.DrawText(g, mstrMessage, this.Font, this.ClientRectangle, mTheme.Caption,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }
            int intDy = this.AutoScrollPosition.Y;
            Rectangle rcClip = e.ClipRectangle;
            if (rcClip.Contains(this.ClientRectangle)) mlstChoiceHits.Clear();
            foreach (Bubble b in mlstBubbles) {
                Rectangle rc = b.Box;
                rc.Offset(0, intDy);
                if (rc.Bottom < rcClip.Top - 30 || rc.Top - 30 > rcClip.Bottom) continue;
                bool blnAnswer = b.Entry.IsAnswer;
                Color clrFill = blnAnswer ? mTheme.AnswerFill : mTheme.PromptFill;
                Color clrEdge = blnAnswer ? mTheme.AnswerEdge : mTheme.PromptEdge;
                Color clrText = blnAnswer ? mTheme.AnswerText : mTheme.PromptText;
                int intRadius = blnAnswer ? mStyle.AnswerRadius : mStyle.PromptRadius;
                bool blnHover = b == mHover;
                string strCaption = blnAnswer ? "Agent" : "You";

                if (b.Entry.IsNote) {
                    Color clrNote = mTheme.IsDark ? Color.FromArgb(255, 196, 120) : Color.FromArgb(180, 83, 9);
                    using (GraphicsPath pathNote = Rounded(rc, rc.Height / 2))
                    using (SolidBrush brNote = new SolidBrush(Color.FromArgb(40, clrNote)))
                    using (Pen penNote = new Pen(clrNote, 1F)) { g.FillPath(brNote, pathNote); g.DrawPath(penNote, pathNote); }
                    TextRenderer.DrawText(g, CNST_NOTE_MARK + b.Entry.Text, mfntNote, rc, clrNote,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    continue;
                }

                if (Drawn(b.Entry)) {
                    if (b.ShowCaption && mQStyle.Kind != eQuestionKind.Banner)
                        TextRenderer.DrawText(g, strCaption, mfntCaption, new Point(b.CaptionAt.X, b.CaptionAt.Y + intDy), mTheme.Caption);
                    QuestionLayout(g, rc, b.Entry);
                    if (blnHover) using (GraphicsPath pathHover = Rounded(Rectangle.Inflate(rc, 2, 2), 10))
                                  using (Pen penHover = new Pen(QuestionColor(), 2F)) g.DrawPath(penHover, pathHover);
                    continue;
                }

                // Story 7075: the quote above the reply, no line between (Tony: the line "makes something look broken").
                if (b.Quote != null) PaintQuote(g, b, intDy);
                if (b.ShowCaption && !mStyle.HeaderBand) {
                    Size szCap = TextRenderer.MeasureText(strCaption, mfntCaption);
                    bool blnLeft = blnAnswer || mStyle.Flat || mStyle.Underline;
                    int xCap = blnLeft ? b.CaptionAt.X : b.CaptionAt.X - szCap.Width;
                    TextRenderer.DrawText(g, strCaption, mfntCaption, new Point(xCap, b.CaptionAt.Y + intDy), mTheme.Caption);
                }

                if (mStyle.Flat) {
                    // Plain: no bubble. A bar in the speaker's color at the left, and a faint
                    // band behind the row only while the mouse is over it.
                    if (blnHover) using (SolidBrush brHover = new SolidBrush(Color.FromArgb(28, clrEdge))) g.FillRectangle(brHover, rc);
                    using (SolidBrush brBar = new SolidBrush(clrEdge)) g.FillRectangle(brBar, rc.X, rc.Y, CNST_BAR, rc.Height);
                    clrText = ForeColorFor();
                } else if (mStyle.Underline) {
                    // Notebook: a rule under each message in the speaker's color.
                    if (blnHover) using (SolidBrush brHover = new SolidBrush(Color.FromArgb(24, clrEdge))) g.FillRectangle(brHover, rc);
                    using (Pen pen = new Pen(clrEdge, blnHover ? 2.5F : 1.25F)) g.DrawLine(pen, rc.X, rc.Bottom - 1, rc.Right, rc.Bottom - 1);
                    clrText = ForeColorFor();
                } else {
                    PaintBubble(g, rc, intRadius, blnAnswer, clrFill, clrEdge, blnHover, strCaption);
                    if (mStyle.Solid) clrText = Contrast(clrEdge);
                    else if (!mStyle.Fill) clrText = ForeColorFor();
                }
                Padding pad = Insets(blnAnswer);
                Rectangle rcText = new Rectangle(rc.X + pad.Left, rc.Y + pad.Top,
                    Math.Max(1, rc.Width - pad.Horizontal), Math.Max(1, rc.Height - pad.Vertical));
                if (b.Rich != null) cRichLayout.Draw(g, b.Rich, this.Font, rcText.Location, clrText);   // Story 7096
                else TextRenderer.DrawText(g, b.Shown, this.Font, rcText, clrText, TextFlags());
            }
            if (mblnWorking) PaintWorking(g, mintContentEnd + intDy);
            else if (mstrAsking != null) PaintAsking(g, mintContentEnd + intDy);
        }

        private int mintContentEnd;

        // Story 7075: the quote of a reply. A small, quieter bubble in the colors of the one it quotes,
        // a bar in that speaker's color, "Replying to the agent", and a few lines of the message. Its
        // foot runs under the reply bubble (drawn after it), so the two read as one message, while the
        // reply's own bubble holds only the reply.
        private void PaintQuote(Graphics g, Bubble b, int aintDy) {
            Rectangle rq = b.QuoteBox;
            rq.Offset(0, aintDy);
            Color clrBack = mTheme.IsSystem ? SystemColors.Window : mTheme.InputBack;
            Color clrEdge = b.QuoteFromAnswer ? mTheme.AnswerEdge : mTheme.PromptEdge;
            Color clrFill = Blend(b.QuoteFromAnswer ? mTheme.AnswerFill : mTheme.PromptFill, clrBack, 0.25);
            Color clrText = Blend(b.QuoteFromAnswer ? mTheme.AnswerText : mTheme.PromptText, clrFill, 0.30);
            Color clrHead = Blend(clrEdge, clrText, 0.45);
            using (GraphicsPath gp = Rounded(rq, 8))
            using (SolidBrush br = new SolidBrush(clrFill))
            using (Pen pen = new Pen(Blend(clrEdge, clrBack, b == mHover ? 0.15 : 0.55))) {
                g.FillPath(br, gp);
                g.DrawPath(pen, gp);
            }
            using (SolidBrush brBar = new SolidBrush(clrEdge))
                g.FillRectangle(brBar, rq.X + 1, rq.Y + 5, 3, Math.Max(4, rq.Height - CNST_QUOTE_TUCK - 9));
            int xText = rq.X + CNST_QUOTE_PAD + 5;
            int wText = Math.Max(10, rq.Right - CNST_QUOTE_PAD - xText);
            TextRenderer.DrawText(g, b.QuoteFromAnswer ? "Replying to the agent" : "Coming back to my prompt", mfntQuoteHead,
                new Point(xText, rq.Y + CNST_QUOTE_PAD - 1), clrHead, TextFormatFlags.NoPrefix);
            Rectangle rcText = new Rectangle(xText, rq.Y + CNST_QUOTE_PAD + mfntQuoteHead.Height + 1, wText,
                Math.Max(1, rq.Height - CNST_QUOTE_PAD - mfntQuoteHead.Height - 1 - CNST_QUOTE_PAD - CNST_QUOTE_TUCK));
            TextRenderer.DrawText(g, b.Quote, mfntQuote, rcText, clrText, TextFlags());
        }

        // ------------------------------------------------------------ questions (Story 6874)

        // Lays out a question in the current question style inside arc (its width; its height is
        // what this returns) and, when ag is not null, paints it there. One routine for both, so
        // the size laid out is always the size painted. Once you have answered, your pick is
        // marked among the choices.
        private const int CNST_Q_PAD  = 12;    // inside the card, around everything
        private const int CNST_Q_GAP  = 6;     // between the question and its choices, and between choices
        private const int CNST_Q_DOT  = 20;    // a choice's number circle

        private int QuestionLayout(Graphics ag, Rectangle arc, cHistoryEntry aEntry) {
            eQuestionKind k = mQStyle.Kind;
            bool blnPaint = ag != null;
            Color clrEdge = QuestionColor();
            string strPicked = PickedFor(aEntry);
            // The terminal's cursor counts only on the newest question, while it waits.
            string strCursor = strPicked == null && mstrAsking != null && IsNewestQuestion(aEntry) ? mstrQCursor : null;
            mblnHitsOn = blnPaint && strPicked == null && mstrAsking != null && IsNewestQuestion(aEntry);
            if (mblnHitsOn) mlstChoiceHits.Clear();
            Color clrViewBack = mTheme.IsSystem ? SystemColors.Window : mTheme.InputBack;
            Color clrFill, clrText;
            switch (k) {
                case eQuestionKind.Buttons: clrFill = clrViewBack; clrText = ForeColorFor(); break;
                case eQuestionKind.Banner:  clrFill = Blend(clrViewBack, clrEdge, mTheme.IsDark ? 0.22 : 0.12); clrText = ForeColorFor(); break;
                default:                    clrFill = mTheme.AnswerFill; clrText = mTheme.AnswerText; break;
            }
            Color clrSoft = Blend(clrText, clrFill, 0.38);      // descriptions and small print

            // The box, painted first, under everything else (its height is already laid out).
            if (blnPaint) PaintQuestionBox(ag, arc, k, clrFill, clrEdge);

            int intLeft = arc.X + CNST_Q_PAD + (k == eQuestionKind.Callout ? 6 : 0);
            if (k == eQuestionKind.Buttons) intLeft = arc.X + 2;
            int intInner = Math.Max(40, arc.Right - CNST_Q_PAD - intLeft);
            if (k == eQuestionKind.Buttons) intInner = Math.Max(40, arc.Width - 4);
            int y = arc.Y + (k == eQuestionKind.Buttons ? 2 : CNST_Q_PAD);
            bool blnCenter = k == eQuestionKind.Banner;

            using (Font fntBold = new Font(this.Font, FontStyle.Bold))
            using (Font fntSmallBold = new Font(mfntCaption, FontStyle.Bold)) {
                for (int q = 0; q < aEntry.Questions.Count; q++) {
                    cQuestionItem it = WithScreenChoices(aEntry.Questions[q], aEntry);
                    if (q > 0) {
                        // A thin rule between two questions.
                        if (blnPaint) using (Pen pen = new Pen(Color.FromArgb(90, clrEdge))) ag.DrawLine(pen, intLeft, y + 4, intLeft + intInner, y + 4);
                        y += 12;
                    }
                    // The title: "QUESTION" (and its header), in a band on a Card, beside a "?"
                    // badge otherwise.
                    string strTitle = it.Header.Length > 0 ? it.Badge + "  \u00B7  " + it.Header.ToUpperInvariant() : it.Badge;
                    if (k == eQuestionKind.Card) {
                        int intBand = fntSmallBold.Height + 10;
                        if (q == 0) {
                            if (blnPaint) {
                                Region rgnOld = ag.Clip;
                                using (GraphicsPath pathCard = Rounded(arc, 10)) {
                                    ag.SetClip(pathCard, CombineMode.Intersect);
                                    using (SolidBrush br = new SolidBrush(clrEdge)) ag.FillRectangle(br, arc.X, arc.Y, arc.Width, intBand);
                                }
                                ag.Clip = rgnOld;
                                TextRenderer.DrawText(ag, it.Mark + "  " + strTitle, fntSmallBold, new Rectangle(arc.X + CNST_Q_PAD, arc.Y, arc.Width - 2 * CNST_Q_PAD, intBand),
                                    Contrast(clrEdge), TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                            }
                            y = arc.Y + intBand + 10;
                        } else {
                            if (blnPaint) TextRenderer.DrawText(ag, strTitle, fntSmallBold, new Point(intLeft, y), clrEdge, TextFormatFlags.NoPrefix);
                            y += fntSmallBold.Height + 4;
                        }
                    } else {
                        int intBadge = fntSmallBold.Height + 6;
                        Size szTitle = TextRenderer.MeasureText(strTitle, fntSmallBold);
                        int xBadge = blnCenter ? arc.X + (arc.Width - intBadge - 6 - szTitle.Width) / 2 : intLeft;
                        if (blnPaint) {
                            Rectangle rcBadge = new Rectangle(xBadge, y, intBadge, intBadge);
                            using (SolidBrush br = new SolidBrush(clrEdge)) ag.FillEllipse(br, rcBadge);
                            TextRenderer.DrawText(ag, it.Mark, fntSmallBold, rcBadge, Contrast(clrEdge),
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                            TextRenderer.DrawText(ag, strTitle, fntSmallBold, new Rectangle(xBadge + intBadge + 6, y, szTitle.Width + 4, intBadge),
                                k == eQuestionKind.Buttons || k == eQuestionKind.Banner ? clrEdge : clrSoft,
                                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                        }
                        y += intBadge + 6;
                    }

                    // The question itself, in bold.
                    TextFormatFlags tffQ = TextFlags();
                    if (blnCenter) tffQ = (tffQ & ~TextFormatFlags.Left) | TextFormatFlags.HorizontalCenter;
                    Size szQ = TextRenderer.MeasureText(it.Text, fntBold, new Size(intInner, Int32.MaxValue), tffQ);
                    if (blnPaint) TextRenderer.DrawText(ag, it.Text, fntBold, new Rectangle(intLeft, y, intInner, szQ.Height), clrText, tffQ);
                    y += szQ.Height + CNST_Q_GAP + 2;

                    if (it.Choices.Count == 0) continue;
                    // While it waits, what you have picked so far shows as picked (Story 6886).
                    string strItemPicked = strPicked ?? (mstrAsking != null && IsNewestQuestion(aEntry) ? LivePicked(it) : null);
                    if (k == eQuestionKind.Banner) y = BannerChips(ag, it, arc, y, clrEdge, clrFill, strItemPicked, strCursor);
                    else y = ChoiceRows(ag, it, k, intLeft, intInner, y, clrFill, clrEdge, clrText, clrSoft, fntBold, strItemPicked, strCursor);
                }
            }
            return y - arc.Y + (k == eQuestionKind.Buttons ? 2 : CNST_Q_PAD - CNST_Q_GAP);
        }

        // The box behind a question: a card with an outline, a callout with its bar, a form's
        // frame, the banner's band with rules above and below. Buttons has none.
        private void PaintQuestionBox(Graphics ag, Rectangle arc, eQuestionKind ak, Color aclrFill, Color aclrEdge) {
            switch (ak) {
                case eQuestionKind.Card:
                case eQuestionKind.Form:
                    using (GraphicsPath path = Rounded(arc, ak == eQuestionKind.Card ? 10 : 6)) {
                        if (ak == eQuestionKind.Card)
                            for (int i = 2; i >= 1; i--)
                                using (GraphicsPath shadow = (GraphicsPath)path.Clone())
                                using (Matrix m = new Matrix()) {
                                    m.Translate(i * 1.5F, i * 2F);
                                    shadow.Transform(m);
                                    using (SolidBrush brShadow = new SolidBrush(Color.FromArgb(mTheme.IsDark ? 70 : 30, Color.Black))) ag.FillPath(brShadow, shadow);
                                }
                        using (SolidBrush br = new SolidBrush(aclrFill)) ag.FillPath(br, path);
                        using (Pen pen = new Pen(aclrEdge, ak == eQuestionKind.Card ? 1.5F : 1F)) ag.DrawPath(pen, path);
                    }
                    break;
                case eQuestionKind.Callout:
                    using (GraphicsPath path = Rounded(arc, 6)) {
                        using (SolidBrush br = new SolidBrush(aclrFill)) ag.FillPath(br, path);
                        Region rgnOld = ag.Clip;
                        ag.SetClip(path, CombineMode.Intersect);
                        using (SolidBrush brBar = new SolidBrush(aclrEdge)) ag.FillRectangle(brBar, arc.X, arc.Y, 6, arc.Height);
                        ag.Clip = rgnOld;
                    }
                    break;
                case eQuestionKind.Banner:
                    using (SolidBrush br = new SolidBrush(aclrFill)) ag.FillRectangle(br, arc);
                    using (Pen pen = new Pen(aclrEdge, 2F)) {
                        ag.DrawLine(pen, arc.X, arc.Y, arc.Right, arc.Y);
                        ag.DrawLine(pen, arc.X, arc.Bottom - 1, arc.Right, arc.Bottom - 1);
                    }
                    break;
            }
        }

        // The question's color: the livelier of the theme's two outline colors, so a question
        // stands out even where the answers' color is a quiet gray.
        private Color QuestionColor() {
            Color a = mTheme.AnswerEdge, p = mTheme.PromptEdge;
            return Saturation(p) > Saturation(a) + 0.08 ? p : a;
        }

        private static double Saturation(Color c) {
            int intMax = Math.Max(c.R, Math.Max(c.G, c.B)), intMin = Math.Min(c.R, Math.Min(c.G, c.B));
            return intMax == 0 ? 0 : (intMax - intMin) / (double)intMax;
        }

        // Your answer to this question: the next entry's, when the next entry is your answer.
        private string PickedFor(cHistoryEntry aEntry) {
            int i = AllEntries.IndexOf(aEntry);
            if (i < 0 || i + 1 >= AllEntries.Count) return null;
            return AllEntries[i + 1].Answer;
        }

        // While a question waits (Story 6875): the note under it saying how to answer, and the
        // line the terminal's cursor is on, which marks a choice. Both null when none waits.
        private string mstrAsking;
        private string mstrQCursor;
        private const int CNST_ASKING_H = 34;

        public void SetAsking(string astrNote) {
            if (astrNote == mstrAsking) return;
            mstrAsking = astrNote;
            if (astrNote == null) { mdicLivePicks.Clear(); mastrTicks = null; }
            Relayout();
        }

        public void SetQuestionCursor(string astrLine) {
            if (astrLine == mstrQCursor) return;
            mstrQCursor = astrLine;
            Invalidate();
        }

        // What you have picked while the newest question waits (Story 6886, Tony: "I could not
        // see what was selected"). Two sources: the choice the cursor was on when you pressed
        // Enter or Space here, and lines of the terminal's screen that carry a check mark (a
        // multiple-pick list, the review before Submit). Keyed by the question's words, because
        // the entries are read afresh every few seconds.
        private readonly Dictionary<string, List<string>> mdicLivePicks = new Dictionary<string, List<string>>();
        private string[] mastrTicks;

        private static string QuestionKey(cQuestionItem ait) { return ait.Header + "\u0001" + ait.Text; }

        // Enter or Space went to the terminal: the choice under the cursor is picked (in a
        // multiple-pick list, picked or unpicked).
        public void NoteQuestionKey() {
            if (mstrAsking == null || String.IsNullOrEmpty(mstrQCursor)) return;
            cHistoryEntry e = null;
            for (int i = AllEntries.Count - 1; i >= 0 && e == null; i--) if (AllEntries[i].Questions != null) e = AllEntries[i];
            if (e == null) return;
            foreach (cQuestionItem it in e.Questions) {
                cQuestionChoice c = CursorChoice(it, mstrQCursor);
                if (c == null) continue;
                List<string> lst;
                if (!mdicLivePicks.TryGetValue(QuestionKey(it), out lst)) { lst = new List<string>(); mdicLivePicks[QuestionKey(it)] = lst; }
                if (!it.Multi) { lst.Clear(); lst.Add(c.Label); }
                else if (lst.Contains(c.Label)) lst.Remove(c.Label);
                else lst.Add(c.Label);
                break;
            }
            Invalidate();
        }

        // Choices read off the terminal's screen, for a waiting question whose record gave none
        // (Story 6886: Copilot at work showed the question but not its choices).
        private List<cQuestionChoice> mlstScreenChoices;

        public void SetScreenChoices(List<string> alstLabels) {
            string strNew = alstLabels == null ? null : String.Join("\n", alstLabels.ToArray());
            string strOld = mlstScreenChoices == null ? null : String.Join("\n", mlstScreenChoices.ConvertAll(c => c.Label).ToArray());
            if (strNew == strOld) return;
            mlstScreenChoices = alstLabels == null ? null : alstLabels.ConvertAll(s => new cQuestionChoice(s, null));
            Relayout();
        }

        // Whether the newest waiting question has a part with no choices of its own.
        public bool NeedsScreenChoices() {
            if (mstrAsking == null) return false;
            for (int i = AllEntries.Count - 1; i >= 0; i--) {
                if (AllEntries[i].Questions == null) continue;
                foreach (cQuestionItem it in AllEntries[i].Questions) if (it.Choices.Count == 0) return true;
                return false;
            }
            return false;
        }

        // A part to draw: itself, or (no choices, waiting) a copy with the screen's choices.
        private cQuestionItem WithScreenChoices(cQuestionItem ait, cHistoryEntry aEntry) {
            if (ait.Choices.Count > 0 || mlstScreenChoices == null || mstrAsking == null || !IsNewestQuestion(aEntry)) return ait;
            cQuestionItem it = new cQuestionItem();
            it.Header = ait.Header;
            it.Text   = ait.Text;
            it.Multi  = ait.Multi;
            it.Badge  = ait.Badge;
            it.Mark   = ait.Mark;
            it.Choices.AddRange(mlstScreenChoices);
            return it;
        }

        // Clicking a choice of the waiting question (Story 6886, Tony: "Would be nice if the mouse
        // would also work"): each choice's place as last painted, and the event the compose box
        // turns into keys for the terminal.
        private sealed class ChoiceHit { public Rectangle Box; public cQuestionItem Item; public int Index; }
        private readonly List<ChoiceHit> mlstChoiceHits = new List<ChoiceHit>();
        private bool mblnHitsOn;
        public event Action<cQuestionItem, int> QuestionChoiceClicked;
        public event Action AskingNoteClicked;   // the note under a waiting question (Submit)
        private Rectangle mrcAsking;

        public string QuestionCursor { get { return mstrQCursor; } }

        // A pick made by clicking: shown as picked at once.
        public void NotePick(cQuestionItem ait, string astrLabel) {
            List<string> lst;
            if (!mdicLivePicks.TryGetValue(QuestionKey(ait), out lst)) { lst = new List<string>(); mdicLivePicks[QuestionKey(ait)] = lst; }
            if (!ait.Multi) { lst.Clear(); lst.Add(astrLabel); }
            else if (lst.Contains(astrLabel)) lst.Remove(astrLabel);
            else lst.Add(astrLabel);
            Invalidate();
        }

        private ChoiceHit ChoiceAt(Point apt) {
            foreach (ChoiceHit h in mlstChoiceHits) if (h.Box.Contains(apt)) return h;
            return null;
        }

        // The terminal's lines that carry a check mark, or null.
        public void SetQuestionTicks(string[] aastrLines) {
            mastrTicks = aastrLines;
            Invalidate();
        }

        // This question's picks so far, one per line, or null.
        private string LivePicked(cQuestionItem ait) {
            List<string> lst = new List<string>();
            if (mastrTicks != null)
                foreach (string s in mastrTicks) {
                    cQuestionChoice c = CursorChoice(ait, s);
                    if (c != null && !lst.Contains(c.Label)) lst.Add(c.Label);
                }
            List<string> lstKeys;
            if (lst.Count == 0 && mdicLivePicks.TryGetValue(QuestionKey(ait), out lstKeys)) lst.AddRange(lstKeys);
            return lst.Count == 0 ? null : String.Join("\n", lst.ToArray());
        }

        private bool IsNewestQuestion(cHistoryEntry aEntry) {
            for (int i = AllEntries.Count - 1; i >= 0; i--)
                if (AllEntries[i].Questions != null) return AllEntries[i] == aEntry;
            return false;
        }

        // The choice whose label the cursor's line holds (the longest such label, so "Yes, add the
        // check" wins over "Yes"), or null.
        internal static cQuestionChoice CursorChoice(cQuestionItem ait, string astrLine) {
            if (String.IsNullOrEmpty(astrLine)) return null;
            cQuestionChoice best = null;
            int intBest = -1;
            foreach (cQuestionChoice c in ait.Choices) {
                if (c.Label.Length == 0 || astrLine.IndexOf(c.Label, StringComparison.OrdinalIgnoreCase) < 0) continue;
                // Story 7111: menus repeat names (/resume lists four sessions called "misc"), so a
                // choice whose details are on the line too wins.
                int intScore = c.Label.Length
                    + (c.Description.Length > 0 && astrLine.IndexOf(c.Description, StringComparison.OrdinalIgnoreCase) >= 0 ? 100000 : 0);
                if (intScore > intBest) { best = c; intBest = intScore; }
            }
            return best;
        }

        // The note under a waiting question, in a pill of the question's color.
        private void PaintAsking(Graphics g, int y) {
            Size sz = TextRenderer.MeasureText(mstrAsking, mfntCaption, new Size(Math.Max(60, this.ClientSize.Width - 2 * CNST_MARGIN - 24), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            Rectangle rc = new Rectangle(CNST_MARGIN, y - 4, Math.Min(this.ClientSize.Width - 2 * CNST_MARGIN, sz.Width + 24), sz.Height + 10);
            mrcAsking = rc;
            Color clr = QuestionColor();
            using (GraphicsPath path = Rounded(rc, Math.Min(rc.Height / 2, 12)))
            using (SolidBrush br = new SolidBrush(Color.FromArgb(46, clr)))
            using (Pen pen = new Pen(clr, 1F)) {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, mstrAsking, mfntCaption, new Rectangle(rc.X + 12, rc.Y + 5, rc.Width - 24, rc.Height - 10),
                ForeColorFor(), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left);
        }

        // Whether a choice is the one you picked (a line of the answer is its label).
        private static bool IsPicked(cQuestionChoice ac, string astrPicked) {
            if (String.IsNullOrEmpty(astrPicked) || ac.Label.Length == 0) return false;
            foreach (string strLine in astrPicked.Split('\n')) {
                if (String.Equals(strLine.Trim(), ac.Label, StringComparison.OrdinalIgnoreCase)) return true;
                // Several picks from one list come back as "Apples, Cherries".
                foreach (string strPart in strLine.Split(','))
                    if (String.Equals(strPart.Trim(), ac.Label, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // The choices one under another: a marker (a numbered circle, a number, an option
        // button) then the label in bold with its description under it. Card puts each choice in
        // its own box, Buttons makes each a rounded button. Your pick is filled in and checked.
        private int ChoiceRows(Graphics ag, cQuestionItem ait, eQuestionKind ak, int aintLeft, int aintInner, int y,
                               Color aclrFill, Color aclrEdge, Color aclrText, Color aclrSoft, Font afntBold, string astrPicked, string astrCursor) {
            bool blnPaint = ag != null;
            bool blnBoxed = ak == eQuestionKind.Card || ak == eQuestionKind.Buttons;
            int intRowPad = blnBoxed ? 7 : 2;
            int intMark = ak == eQuestionKind.Form ? 16 : CNST_Q_DOT;
            for (int i = 0; i < ait.Choices.Count; i++) {
                cQuestionChoice c = ait.Choices[i];
                bool blnPicked = IsPicked(c, astrPicked);
                bool blnCursor = c == CursorChoice(ait, astrCursor);
                int intTextX = aintLeft + intRowPad + intMark + 10;
                int intTextW = Math.Max(20, aintLeft + aintInner - intRowPad - intTextX);
                Size szLabel = TextRenderer.MeasureText(c.Label, afntBold, new Size(intTextW, Int32.MaxValue), TextFlags());
                Size szDesc = c.Description.Length == 0 ? Size.Empty
                    : TextRenderer.MeasureText(c.Description, this.Font, new Size(intTextW, Int32.MaxValue), TextFlags());
                int intTextH = szLabel.Height + (szDesc.Height > 0 ? szDesc.Height + 1 : 0);
                int intRowH = Math.Max(intMark, intTextH) + 2 * intRowPad;
                if (blnPaint) {
                    Rectangle rcRow = new Rectangle(aintLeft, y, aintInner, intRowH);
                    if (mblnHitsOn) mlstChoiceHits.Add(new ChoiceHit { Box = rcRow, Item = ait, Index = i });
                    double dblTint = blnPicked ? (mTheme.IsDark ? 0.40 : 0.28)
                                   : blnCursor ? (mTheme.IsDark ? 0.30 : 0.20) : (mTheme.IsDark ? 0.17 : 0.09);
                    if (blnCursor) {
                        // The choice the terminal's cursor is on (Story 6875): a ring around it,
                        // and a tint behind it where the style has no box of its own.
                        Rectangle rcRing = Rectangle.Inflate(rcRow, 3, 2);
                        using (GraphicsPath pRing = Rounded(rcRing, ak == eQuestionKind.Buttons ? Math.Min(rcRing.Height / 2, 16) : 8)) {
                            if (!blnBoxed) using (SolidBrush brTint = new SolidBrush(Blend(aclrFill, aclrEdge, dblTint))) ag.FillPath(brTint, pRing);
                            using (Pen penRing = new Pen(aclrEdge, 2.5F)) ag.DrawPath(penRing, pRing);
                        }
                    }
                    if (ak == eQuestionKind.Card) {
                        using (GraphicsPath p = Rounded(rcRow, 6))
                        using (SolidBrush br = new SolidBrush(Blend(aclrFill, aclrEdge, dblTint)))
                        using (Pen pen = new Pen(blnPicked ? aclrEdge : Color.FromArgb(110, aclrEdge), blnPicked ? 2F : 1F)) { ag.FillPath(br, p); ag.DrawPath(pen, p); }
                    } else if (ak == eQuestionKind.Buttons) {
                        using (GraphicsPath p = Rounded(rcRow, Math.Min(intRowH / 2, 14)))
                        using (SolidBrush br = new SolidBrush(Blend(aclrFill, aclrEdge, dblTint)))
                        using (Pen pen = new Pen(aclrEdge, blnPicked ? 2.5F : 1.5F)) { ag.FillPath(br, p); ag.DrawPath(pen, p); }
                    }
                    int yMark = y + intRowPad + Math.Max(0, (Math.Min(intTextH, szLabel.Height + 4) - intMark) / 2);
                    Rectangle rcMark = new Rectangle(aintLeft + intRowPad + 2, yMark, intMark, intMark);
                    string strNum = blnPicked ? CNST_CHECK : (i + 1).ToString();
                    TextFormatFlags tffMark = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
                    switch (ak) {
                        case eQuestionKind.Card:
                            using (SolidBrush br = new SolidBrush(aclrEdge)) ag.FillEllipse(br, rcMark);
                            TextRenderer.DrawText(ag, strNum, mfntCaption, rcMark, Contrast(aclrEdge), tffMark);
                            break;
                        case eQuestionKind.Buttons:
                            if (blnPicked) using (SolidBrush br = new SolidBrush(aclrEdge)) ag.FillEllipse(br, rcMark);
                            using (Pen pen = new Pen(aclrEdge, 1.5F)) ag.DrawEllipse(pen, rcMark);
                            TextRenderer.DrawText(ag, strNum, mfntCaption, rcMark, blnPicked ? Contrast(aclrEdge) : aclrEdge, tffMark);
                            break;
                        case eQuestionKind.Callout:
                            TextRenderer.DrawText(ag, blnPicked ? CNST_CHECK : strNum + ".", afntBold, new Rectangle(rcMark.X, y + intRowPad, intMark + 6, szLabel.Height),
                                aclrEdge, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
                            break;
                        case eQuestionKind.Form:
                            using (SolidBrush br = new SolidBrush(Blend(aclrFill, Color.White, mTheme.IsDark ? 0.08 : 0.6))) ag.FillEllipse(br, rcMark);
                            using (Pen pen = new Pen(aclrEdge, 1.5F)) ag.DrawEllipse(pen, rcMark);
                            if (blnPicked) using (SolidBrush brDot = new SolidBrush(aclrEdge)) ag.FillEllipse(brDot, Rectangle.Inflate(rcMark, -4, -4));
                            break;
                    }
                    TextRenderer.DrawText(ag, c.Label, afntBold, new Rectangle(intTextX, y + intRowPad, intTextW, szLabel.Height), aclrText, TextFlags());
                    if (szDesc.Height > 0)
                        TextRenderer.DrawText(ag, c.Description, this.Font,
                            new Rectangle(intTextX, y + intRowPad + szLabel.Height + 1, intTextW, szDesc.Height), aclrSoft, TextFlags());
                }
                y += intRowH + (blnBoxed ? CNST_Q_GAP : 3);
            }
            return y;
        }

        // Banner: the choices as numbered chips in rows, centered, wrapping when they do not fit.
        // Descriptions are left out (the Text style or a Popup shows them). Once answered, your
        // pick is solid and checked and the others step back.
        private int BannerChips(Graphics ag, cQuestionItem ait, Rectangle arc, int y, Color aclrEdge, Color aclrFill, string astrPicked, string astrCursor) {
            cQuestionChoice choCursor = CursorChoice(ait, astrCursor);
            int intMaxW = Math.Max(40, arc.Width - 2 * CNST_Q_PAD);
            List<Size> lstSizes = new List<Size>();
            List<string> lstText = new List<string>();
            for (int i = 0; i < ait.Choices.Count; i++) {
                string s = (IsPicked(ait.Choices[i], astrPicked) ? CNST_CHECK : (i + 1).ToString()) + "  " + ait.Choices[i].Label;
                lstText.Add(s);
                Size sz = TextRenderer.MeasureText(s, this.Font);
                lstSizes.Add(new Size(Math.Min(intMaxW, sz.Width + 24), sz.Height + 10));
            }
            int intAt = 0;
            while (intAt < lstSizes.Count) {
                int intRowW = 0, intEnd = intAt, intRowH = 0;
                while (intEnd < lstSizes.Count && (intEnd == intAt || intRowW + 8 + lstSizes[intEnd].Width <= intMaxW)) {
                    intRowW += (intEnd == intAt ? 0 : 8) + lstSizes[intEnd].Width;
                    intRowH = Math.Max(intRowH, lstSizes[intEnd].Height);
                    intEnd++;
                }
                if (ag != null) {
                    int x = arc.X + (arc.Width - intRowW) / 2;
                    for (int i = intAt; i < intEnd; i++) {
                        Rectangle rcChip = new Rectangle(x, y, lstSizes[i].Width, intRowH);
                        if (mblnHitsOn) mlstChoiceHits.Add(new ChoiceHit { Box = rcChip, Item = ait, Index = i });
                        bool blnSolid = astrPicked == null || IsPicked(ait.Choices[i], astrPicked);
                        Color clrChip = blnSolid ? aclrEdge : Blend(aclrFill, aclrEdge, 0.30);
                        using (GraphicsPath p = Rounded(rcChip, intRowH / 2))
                        using (SolidBrush br = new SolidBrush(clrChip)) ag.FillPath(br, p);
                        if (ait.Choices[i] == choCursor)
                            using (GraphicsPath pRing = Rounded(Rectangle.Inflate(rcChip, 3, 3), intRowH / 2 + 3))
                            using (Pen penRing = new Pen(ForeColorFor(), 2F)) ag.DrawPath(penRing, pRing);
                        TextRenderer.DrawText(ag, lstText[i], this.Font, rcChip, Contrast(clrChip),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                        x += lstSizes[i].Width + 8;
                    }
                }
                y += intRowH + 8;
                intAt = intEnd;
            }
            return y;
        }

        // "Agent is working" in a small pill at the left, under the last message.
        private void PaintWorking(Graphics g, int y) {
            string strText = "Agent is working" + new string('.', mintDots);
            Size sz = TextRenderer.MeasureText("Agent is working...", mfntCaption);
            Rectangle rc = new Rectangle(CNST_MARGIN, y - 4, sz.Width + 18, sz.Height + 8);
            Color clrEdge = mTheme.AnswerEdge;
            using (GraphicsPath path = Rounded(rc, rc.Height / 2))
            using (SolidBrush br = new SolidBrush(Color.FromArgb(40, clrEdge)))
            using (Pen pen = new Pen(clrEdge, 1F)) {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, strText, mfntCaption, new Rectangle(rc.X + 9, rc.Y, rc.Width - 9, rc.Height),
                ForeColorFor(), TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }

        // Black or white, whichever reads better on aclr.
        private static Color Contrast(Color aclr) {
            return 0.299 * aclr.R + 0.587 * aclr.G + 0.114 * aclr.B > 150 ? Color.Black : Color.White;
        }

        // Text with no bubble color behind it (Plain, Outline) reads in the view's own text color.
        private Color ForeColorFor() {
            return mTheme.IsSystem ? SystemColors.WindowText : mTheme.InputFore;
        }

        // One bubble in the current style: glow and shadows, fill (plain, shaded or solid), the
        // accent bar or header band, then the outline (dashed, ink or double).
        private void PaintBubble(Graphics g, Rectangle rc, int aintRadius, bool ablnAnswer,
                                 Color aclrFill, Color aclrEdge, bool ablnHover, string astrCaption) {
            using (GraphicsPath path = BubblePath(rc, aintRadius, ablnAnswer)) {
                if (mStyle.Glow) {
                    // Wide, faint strokes of the outline color, widest first.
                    for (int i = 4; i >= 1; i--)
                        using (Pen penGlow = new Pen(Color.FromArgb(mTheme.IsDark ? 34 : 24, aclrEdge), i * 3F))
                        { penGlow.LineJoin = LineJoin.Round; g.DrawPath(penGlow, path); }
                }
                if (mStyle.HardShadow) {
                    using (GraphicsPath hard = (GraphicsPath)path.Clone())
                    using (Matrix m = new Matrix()) {
                        m.Translate(4F, 4F);
                        hard.Transform(m);
                        using (SolidBrush brHard = new SolidBrush(mTheme.IsDark ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(200, 40, 40, 40)))
                            g.FillPath(brHard, hard);
                    }
                }
                if (mStyle.Shadow) {
                    using (Matrix m = new Matrix()) {
                        // Two soft layers, the farther one fainter.
                        for (int i = 2; i >= 1; i--) {
                            using (GraphicsPath shadow = (GraphicsPath)path.Clone()) {
                                m.Reset();
                                m.Translate(i * CNST_SHADOW / 2F, i * CNST_SHADOW / 1.5F);
                                shadow.Transform(m);
                                using (SolidBrush brShadow = new SolidBrush(Color.FromArgb(mTheme.IsDark ? 70 : 34, Color.Black)))
                                    g.FillPath(brShadow, shadow);
                            }
                        }
                    }
                }
                if (mStyle.Solid) {
                    using (SolidBrush br = new SolidBrush(aclrEdge)) g.FillPath(br, path);
                } else if (mStyle.Fill) {
                    if (mStyle.Gradient) {
                        Rectangle rcGrad = new Rectangle(rc.X, rc.Y - 1, rc.Width, rc.Height + 2);
                        using (LinearGradientBrush brGrad = new LinearGradientBrush(rcGrad,
                            Blend(aclrFill, Color.White, mTheme.IsDark ? 0.10 : 0.55), aclrFill, LinearGradientMode.Vertical))
                            g.FillPath(brGrad, path);
                    } else {
                        using (SolidBrush br = new SolidBrush(aclrFill)) g.FillPath(br, path);
                    }
                }
                if (mStyle.Accent || mStyle.HeaderBand) {
                    Region rgnOld = g.Clip;
                    g.SetClip(path, CombineMode.Intersect);
                    using (SolidBrush brEdge = new SolidBrush(aclrEdge)) {
                        if (mStyle.Accent)
                            g.FillRectangle(brEdge, ablnAnswer ? rc.X : rc.Right - CNST_ACCENT, rc.Y, CNST_ACCENT, rc.Height);
                        if (mStyle.HeaderBand) {
                            int intBand = mfntCaption.Height + CNST_BAND;
                            g.FillRectangle(brEdge, rc.X, rc.Y, rc.Width, intBand);
                            TextRenderer.DrawText(g, astrCaption, mfntCaption,
                                new Rectangle(rc.X + mStyle.Pad, rc.Y, rc.Width - 2 * mStyle.Pad, intBand), Contrast(aclrEdge),
                                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                        }
                    }
                    g.Clip = rgnOld;
                }
                float fltEdge = mStyle.EdgeWidth;
                if (ablnHover) fltEdge = Math.Max(2.5F, fltEdge + 1F);   // the bubble under the mouse stands out
                if (fltEdge > 0) {
                    Color clrPen = mStyle.InkEdge ? (mTheme.IsDark ? Color.FromArgb(235, 235, 235) : Color.FromArgb(25, 25, 25)) : aclrEdge;
                    using (Pen pen = new Pen(clrPen, fltEdge)) {
                        if (mStyle.Dashed) pen.DashStyle = DashStyle.Dash;
                        g.DrawPath(pen, path);
                    }
                    if (mStyle.DoubleEdge) {
                        Rectangle rcIn = Rectangle.Inflate(rc, -4, -4);
                        using (GraphicsPath inner = Rounded(rcIn, Math.Max(1, aintRadius - 3)))
                        using (Pen pen2 = new Pen(clrPen, Math.Max(1F, fltEdge - 0.5F)))
                            g.DrawPath(pen2, inner);
                    }
                } else if (ablnHover) {
                    using (Pen pen = new Pen(aclrEdge, 2F)) g.DrawPath(pen, path);
                }
            }
        }

        private static Color Blend(Color a, Color b, double adblB) {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * adblB), (int)(a.G + (b.G - a.G) * adblB), (int)(a.B + (b.B - a.B) * adblB));
        }

        // The bubble's outline: a rounded (or square) box, with a tail at the bottom corner on the
        // speaker's side when the style has one (answers at the left, your prompts at the right).
        private GraphicsPath BubblePath(Rectangle arc, int aintRadius, bool ablnAnswer) {
            if (!mStyle.Tail) return aintRadius > 0 ? Rounded(arc, aintRadius) : Square(arc);
            int d = Math.Max(2, Math.Min(aintRadius * 2, Math.Min(arc.Width, arc.Height)));
            int t = CNST_TAIL;
            GraphicsPath p = new GraphicsPath();
            if (ablnAnswer) {
                // Clockwise from the top left. The bottom left corner is the tail.
                p.AddArc(arc.X, arc.Y, d, d, 180, 90);
                p.AddArc(arc.Right - d, arc.Y, d, d, 270, 90);
                p.AddArc(arc.Right - d, arc.Bottom - d, d, d, 0, 90);
                p.AddLine(arc.Right - d / 2, arc.Bottom, arc.X - t, arc.Bottom);
                p.AddLine(arc.X - t, arc.Bottom, arc.X, arc.Bottom - t);
                p.AddLine(arc.X, arc.Bottom - t, arc.X, arc.Y + d / 2);
            } else {
                // Clockwise from the top left. The bottom right corner is the tail.
                p.AddArc(arc.X, arc.Y, d, d, 180, 90);
                p.AddArc(arc.Right - d, arc.Y, d, d, 270, 90);
                p.AddLine(arc.Right, arc.Y + d / 2, arc.Right, arc.Bottom - t);
                p.AddLine(arc.Right, arc.Bottom - t, arc.Right + t, arc.Bottom);
                p.AddLine(arc.Right + t, arc.Bottom, arc.X + d / 2, arc.Bottom);
                p.AddArc(arc.X, arc.Bottom - d, d, d, 90, 90);
            }
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath Square(Rectangle arc) {
            GraphicsPath p = new GraphicsPath();
            p.AddRectangle(arc);
            return p;
        }

        private static GraphicsPath Rounded(Rectangle arc, int aintRadius) {
            int d = Math.Min(aintRadius * 2, Math.Min(arc.Width, arc.Height));
            GraphicsPath p = new GraphicsPath();
            p.AddArc(arc.X, arc.Y, d, d, 180, 90);
            p.AddArc(arc.Right - d, arc.Y, d, d, 270, 90);
            p.AddArc(arc.Right - d, arc.Bottom - d, d, d, 0, 90);
            p.AddArc(arc.X, arc.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private Bubble HitTest(Point aptClient) {
            Point pt = new Point(aptClient.X - this.AutoScrollPosition.X, aptClient.Y - this.AutoScrollPosition.Y);
            foreach (Bubble b in mlstBubbles) if (b.Box.Contains(pt) || (b.Quote != null && b.QuoteBox.Contains(pt))) return b;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (mScreenMenu != null) {
                cScreenMenuCard.Hit hm = MenuHitAt(e.Location);
                int intRow = hm == null ? -1 : hm.Row;
                cScreenMenuHint hint = hm == null ? null : hm.Hint;
                this.Cursor = hm != null ? Cursors.Hand : Cursors.Default;
                if (intRow != mintMenuHover || hint != mHintHover) { mintMenuHover = intRow; mHintHover = hint; Invalidate(); }
                return;
            }
            if (mMenu != null && mMenu.Visible) return;     // keep the bubble the menu is for outlined
            this.Cursor = ChoiceAt(e.Location) != null || (mstrAsking != null && mrcAsking.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            Bubble b = HitTest(e.Location);
            if (b == mHover) return;
            mHover = b;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) {
            base.OnMouseLeave(e);
            if (mintMenuHover >= 0 || mHintHover != null) { mintMenuHover = -1; mHintHover = null; Invalidate(); }
            if (mMenu != null && mMenu.Visible) return;
            if (mHover != null) { mHover = null; Invalidate(); }
        }

        // Right-click on a bubble: Reply, Popup or Copy.
        private ContextMenuStrip mMenu;
        private cComposeTheme mMenuTheme;   // Story 7074: the theme mMenu was built in
        private cHistoryEntry    mMenuEntry;

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (mstrAsking != null) {
                ChoiceHit hLog = e.Button == MouseButtons.Left ? ChoiceAt(e.Location) : null;
                cMenuLog.Write("MOUSE " + e.Button + " up at " + e.X + "," + e.Y + " in the conversation: "
                    + (hLog != null ? "on choice " + hLog.Index : mrcAsking.Contains(e.Location) ? "on the note" : "on no choice")
                    + " (" + mlstChoiceHits.Count + " choices known)");
            }
            if (mScreenMenu != null) {
                cScreenMenuCard.Hit hm = e.Button == MouseButtons.Left ? MenuHitAt(e.Location) : null;
                if (hm != null && hm.Row >= 0 && MenuRowClicked != null) MenuRowClicked(hm.Row);
                else if (hm != null && hm.Hint != null && MenuKeyClicked != null) MenuKeyClicked(hm.Hint.Send);
                return;
            }
            if (e.Button == MouseButtons.Left) {
                ChoiceHit h = ChoiceAt(e.Location);
                if (h != null && QuestionChoiceClicked != null) QuestionChoiceClicked(h.Item, h.Index);
                else if (h == null && mstrAsking != null && mrcAsking.Contains(e.Location) && AskingNoteClicked != null) AskingNoteClicked();
                return;
            }
            if (e.Button != MouseButtons.Right) return;
            Bubble b = HitTest(e.Location);
            if (b == null) return;
            mHover = b;
            Invalidate();
            mMenuEntry = b.Entry;
            // Story 7074: the dock's fancy menu, built fresh in the current theme's colors.
            if (mMenu != null && mMenuTheme != mTheme) { mMenu.Dispose(); mMenu = null; }
            if (mMenu == null) {
                mMenuTheme = mTheme;
                mMenu = cFancyMenu.Create(mTheme);
                // Reply (Story 6854): the message quoted into the box, ready for an answer to it.
                ToolStripMenuItem miReply = cFancyMenu.Item(mMenu, "&Reply", cFancyMenu.GLYPH_REPLY, cFancyMenu.TINT_REPLY, null, true,
                    delegate { if (mMenuEntry != null && ReplyClicked != null) ReplyClicked(mMenuEntry); });
                miReply.ToolTipText = "Quote the whole message in the box below, then type your reply under it.";
                ToolStripMenuItem miPopup = cFancyMenu.Item(mMenu, "&Popup", cFancyMenu.GLYPH_POPUP, cFancyMenu.TINT_POPUP, null, true,
                    delegate { if (mMenuEntry != null && BubbleClicked != null) BubbleClicked(mMenuEntry); });
                miPopup.ToolTipText = "Open the whole message in a window you can select, edit and copy in.";
                ToolStripMenuItem miCopy = cFancyMenu.Item(mMenu, "&Copy", cFancyMenu.GLYPH_COPY, cFancyMenu.TINT_COPY, null, true,
                    delegate { CopyEntry(mMenuEntry); });
                miCopy.ToolTipText = "Copy the whole message.";
                mMenu.Closed += delegate { mHover = null; Invalidate(); };
            }
            mMenu.Show(this, e.Location);
        }

        // Raised with a short line for the status bar after Copy.
        public event Action<string> Status;

        private void CopyEntry(cHistoryEntry aEntry) {
            if (aEntry == null) return;
            string strText = (aEntry.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
            if (strText.Length == 0) return;
            try {
                Clipboard.SetText(strText);
                if (Status != null) Status(aEntry.IsAnswer ? "Copied the answer." : "Copied your prompt.");
            } catch (Exception ex) {
                if (Status != null) Status("Not copied: " + ex.Message);
            }
        }

        protected override void Dispose(bool ablnDisposing) {
            if (ablnDisposing) { mfntCaption.Dispose(); if (mMenu != null) mMenu.Dispose(); }
            base.Dispose(ablnDisposing);
        }
    }
}

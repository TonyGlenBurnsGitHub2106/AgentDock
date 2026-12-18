using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // The compose box (Story 6826, from Spike 6823): a plain Windows text box across the bottom of
    // the dock for writing prompts the way you write in any Windows app -- click anywhere in the
    // text, select with the mouse, Ctrl+A / X / C / V / Z. Enter types the text into the agent of
    // the pane you last clicked and presses Enter there. Shift+Enter starts a new line. Up on the
    // first line brings back earlier prompts, Down goes forward again.
    //
    // Off by default and hidden entirely until switched on (Settings -> Agent Dock Settings,
    // "Show the compose box"). The terminals are untouched: you can still type in them directly.
    internal sealed class cComposeBox : Panel {

        private const int CNST_HEIGHT        = 92;
        private const int CNST_HISTORY_MAX   = 50;
        // The pause between typing the text and pressing Enter (see cConsoleInput).
        private const int CNST_ENTER_DELAY_MS = 150;

        private readonly cSpellTextBox txtPrompt = new cSpellTextBox();   // spell checked (Story 6911)
        private readonly Button  btnSend   = new Button();
        private readonly Button  btnAnswer = new Button();
        private readonly Button  btnCopy   = new Button();
        // Full Screen (Story 6845): pressed, the panes hide and the compose box fills the dock.
        private readonly CheckBox chkFull  = new CheckBox();
        private readonly Button  btnClear  = new Button();
        private readonly Button  btnKeys   = new Button();
        private readonly ToolTip mtipButtons = new ToolTip();
        private TableLayoutPanel mpnlFull;
        private readonly ComboBox cboUpMode = new ComboBox();
        private readonly Label    lblTarget = new Label();
        private readonly ListBox cboTarget = new cTargetList();   // Story 7111: a list always open, not a dropdown
        private readonly Timer   tmrTarget = new Timer();

        // Run conversation (Story 6845): the conversation as bubbles above the text box, kept
        // current by tmrLive. The text box then sits under it, with a bar between to resize.
        private readonly Panel             pnlLeft   = new Panel();
        private readonly cConversationView vwLive    = new cConversationView();
        private readonly Splitter          splPrompt = new Splitter();
        // Story 7075: the text box and, over it while you reply, what you are replying to.
        private readonly Panel             pnlInput  = new Panel();
        private cFormatBar                 barFormat;   // Story 7096
        private readonly cFormatToggle     togFormat = new cFormatToggle();
        private bool                       mblnFormatOpen;
        private readonly cReplyChip        chpReply  = new cReplyChip();
        private readonly Splitter          splSend   = new Splitter();
        private readonly Panel             pnlRight  = new Panel();
        private readonly Panel             pnlLabelRow = new Panel();
        private readonly Timer             tmrLive   = new Timer();
        private const int CNST_LIVE_PROMPT_HEIGHT = 70;
        private const int CNST_LIVE_MIN_HEIGHT    = 320;   // the box grows to this for Run conversation
        private cComposeTheme mTheme = cComposeTheme.Named(cComposeTheme.CNST_DEFAULT);

        private readonly Func<fAgentAbsorbedTerminal> mfncTarget;
        private readonly Func<List<Form>>             mfncPanes;
        private readonly Action<Form>                 mactSetTarget;
        private readonly Action<string>               mactStatus;

        private readonly List<string> mlstHistory = new List<string>();
        private int    mintHistoryAt = -1;     // -1: not browsing history
        private string mstrDraft     = "";
        private bool   mblnSending;

        // afncTarget: the pane a prompt goes to (the one last clicked), or null when there is none.
        // afncPanes: the panes in order, for the Send to list. aactSetTarget: makes a pane the
        // target, the same as clicking inside it.
        public cComposeBox(Func<fAgentAbsorbedTerminal> afncTarget, Func<List<Form>> afncPanes,
                           Action<Form> aactSetTarget, Action<string> aactStatus)
            : this(afncTarget, afncPanes, aactSetTarget, aactStatus, null) { }

        // A conversation pane (Story 6846, Settings -> Conversation Panes): a box that belongs to
        // one pane for good, standing in for its terminal. It always shows Run conversation, has
        // its pane's name and state in a header instead of the Send to list, and no Full Screen.
        public cComposeBox(Func<fAgentAbsorbedTerminal> afncTarget, Func<List<Form>> afncPanes,
                           Action<Form> aactSetTarget, Action<string> aactStatus, fAgentAbsorbedTerminal afrmPane) {
            mfrmPane      = afrmPane;
            mfncTarget    = afrmPane == null ? afncTarget : (Func<fAgentAbsorbedTerminal>)delegate { return afrmPane; };
            mfncPanes     = afncPanes;
            mactSetTarget = aactSetTarget;
            mactStatus    = aactStatus;
            BuildLayout();
            if (afrmPane != null) BuildCard();
            cPaneThemes.Changed += new Action(RefreshTheme);
            RefreshTheme();
        }

        // The pane a conversation pane belongs to, or null for the dock's own compose box.
        private readonly fAgentAbsorbedTerminal mfrmPane;
        public fAgentAbsorbedTerminal Pane { get { return mfrmPane; } }
        private bool IsCard { get { return mfrmPane != null; } }

        private void BuildLayout() {
            this.Dock    = DockStyle.Bottom;
            this.Height  = CNST_HEIGHT;
            this.Padding = new Padding(4);
            this.Visible = false;

            pnlRight.Dock    = DockStyle.Right;
            pnlRight.Width   = cDockSettings.ComposeSendWidth;
            pnlRight.Padding = new Padding(6, 2, 4, 0);

            btnSend.Text   = "Send";
            btnSend.Dock   = DockStyle.Fill;
            btnSend.Click += delegate { Send(); txtPrompt.Focus(); };

            // Popup Answer (Story 6828), beside Send: the target pane's latest answer in a window
            // you can select, edit and copy in.
            btnAnswer.Text   = "Popup Answer";
            btnAnswer.Dock   = DockStyle.Fill;
            btnAnswer.Click += delegate { PopupAnswer(); };

            // Copy (Story 6828): what is selected in the box, or all of it when nothing is.
            btnCopy.Text   = "Copy";
            btnCopy.Dock   = DockStyle.Fill;
            btnCopy.Click += delegate { CopySelection(); };

            // Full Screen (Story 6845): a toggle that stays pressed while the panes are hidden.
            chkFull.Text       = "Full Screen";
            chkFull.Appearance = Appearance.Button;
            chkFull.TextAlign  = ContentAlignment.MiddleCenter;
            chkFull.Dock       = DockStyle.Fill;
            chkFull.Margin     = new Padding(0);
            chkFull.CheckedChanged += delegate {
                // Pressed, it offers the way back (Tony: "the button toggle should change to say
                // 'Dock' and when 'Dock' is clicked, the caption should return to full screen").
                chkFull.Text = chkFull.Checked ? "Dock" : "Full Screen";
                if (FullScreenChanged != null) FullScreenChanged(chkFull.Checked);
                mactStatus(chkFull.Checked
                    ? "Full screen: the panes are hidden and keep running. Press Full Screen again to bring them back."
                    : "The panes are back.");
                txtPrompt.Focus();
            };

            // Clear Screen (Story 6846, Tony: "a clear button that just clears the terminal, that I
            // can run anytime"): wipes the pane's screen and scrollback, as cls does. The agent keeps the
            // conversation, so it is safe at any moment, even while the agent works.
            btnClear.Text   = "Clear Screen";
            btnClear.Dock   = DockStyle.Fill;
            btnClear.Margin = new Padding(0);
            btnClear.Click += delegate { ClearScreen(); };
            mtipButtons.SetToolTip(btnClear, "Wipe the screen and scrollback of the pane in Send to, as cls does. The agent keeps its conversation.");

            // Keys (Story 6847): the pane's screen in a window whose keys go to the pane, for
            // picking from a menu (/resume, /skills, a question with choices). It also opens by
            // itself when a menu shows (CheckMenu).
            btnKeys.Text   = "Keys";
            btnKeys.Dock   = DockStyle.Fill;
            btnKeys.Margin = new Padding(0);
            btnKeys.Click += delegate { OpenKeys(false, true); };
            mtipButtons.SetToolTip(btnKeys, "Show the pane's screen in a window whose arrow keys, Enter and Esc go to the pane: pick from a menu or answer a question.");

            // Their own row under the buttons, so the row stays readable when the Send area is
            // narrow: Full Screen and Clear Screen side by side.
            TableLayoutPanel pnlFull = new TableLayoutPanel();
            pnlFull.Dock        = DockStyle.Top;
            pnlFull.Height      = RowHeight() + 3;
            pnlFull.Padding     = new Padding(0, 3, 0, 0);
            pnlFull.ColumnCount = 3;
            pnlFull.RowCount    = 1;
            pnlFull.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37F));
            pnlFull.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37F));
            pnlFull.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26F));
            pnlFull.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            chkFull.Margin = new Padding(0, 0, 3, 0);
            pnlFull.Controls.Add(chkFull, 0, 0);
            btnClear.Margin = new Padding(0, 0, 3, 0);
            pnlFull.Controls.Add(btnClear, 1, 0);
            pnlFull.Controls.Add(btnKeys, 2, 0);
            mpnlFull = pnlFull;

            // Send, Popup Answer and Copy share the top row, whatever the width.
            TableLayoutPanel tblButtons = new TableLayoutPanel();
            mtblButtons = tblButtons;
            tblButtons.Dock        = DockStyle.Top;
            tblButtons.Height      = RowHeight();
            tblButtons.ColumnCount = 3;
            tblButtons.RowCount    = 1;
            tblButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30F));
            tblButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
            tblButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
            tblButtons.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            foreach (Button b in new Button[] { btnSend, btnAnswer, btnCopy }) b.Margin = new Padding(0, 0, 3, 0);
            btnCopy.Margin = new Padding(0);
            tblButtons.Controls.Add(btnSend, 0, 0);
            tblButtons.Controls.Add(btnAnswer, 1, 0);
            tblButtons.Controls.Add(btnCopy, 2, 0);

            // Send to: the pane a prompt goes to. It follows the pane you click in, and picking
            // one here does the same as clicking in it.
            lblTarget.Text      = "Send to:";
            lblTarget.AutoSize  = true;
            lblTarget.Dock      = DockStyle.Left;
            lblTarget.ForeColor = SystemColors.GrayText;
            lblTarget.TextAlign = ContentAlignment.BottomLeft;
            lblTarget.Padding   = new Padding(0, 6, 0, 0);

            // What Up steps through (Story 6828), small, at the right of the Send to label.
            cboUpMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cboUpMode.Dock          = DockStyle.Right;
            cboUpMode.Width         = 130;
            cboUpMode.DropDownWidth = 170;
            cboUpMode.Items.AddRange(new object[] { "Up: my prompts", "Up: conversation", "Up: answers", "Run conversation" });
            cboUpMode.SelectedIndex = (int)cDockSettings.ComposeUpMode;
            cboUpMode.SelectedIndexChanged += delegate {
                eUpMode eMode = (eUpMode)Math.Max(0, cboUpMode.SelectedIndex);
                try { cDockSettings.SaveComposeUpMode(eMode); } catch { /* not remembered, no harm */ }
                // Stepping starts over in the new list. What you were writing comes back.
                if (mintHistoryAt >= 0) { mintHistoryAt = -1; SetPrompt(mstrDraft); }
                ApplyLive();
                mactStatus(eMode == eUpMode.Live
                    ? "Run conversation: the conversation shows above the text and stays current. Right-click a bubble to open or copy it. Up steps through your prompts."
                    : "Up now steps through " + UpModeWords(eMode) + ".");
            };
            cboUpMode.DropDownClosed += delegate { txtPrompt.Focus(); };

            pnlLabelRow.Dock    = DockStyle.Top;
            pnlLabelRow.Height  = RowHeight() - 2;
            pnlLabelRow.Padding = new Padding(0, 2, 0, 4);
            pnlLabelRow.Controls.Add(lblTarget);
            pnlLabelRow.Controls.Add(cboUpMode);

            // Story 7111 (asked: "can we change the send to list ... to be a list instead of a drop
            // down? Clicking the dropdown is an extra click."): every pane shows at once, one click
            // picks it, and the list takes the room left under the buttons.
            cboTarget.Dock           = DockStyle.Fill;
            cboTarget.IntegralHeight = false;
            cboTarget.BorderStyle    = BorderStyle.FixedSingle;
            // Any change the box did not make itself is the user's pick (mouse or keyboard).
            cboTarget.SelectedIndexChanged += delegate {
                if (mblnSyncing) return;
                TargetItem item = cboTarget.SelectedItem as TargetItem;
                if (item != null) { mactSetTarget(item.Pane); FollowTarget(); }
            };
            cboTarget.MouseUp += new MouseEventHandler(Target_MouseUp);
            // Each pane is shown in its own tab's color (Story 6828).
            cboTarget.DrawMode   = DrawMode.OwnerDrawFixed;
            cboTarget.ItemHeight = cboTarget.Font.Height + 8;
            cboTarget.DrawItem  += new DrawItemEventHandler(Target_DrawItem);

            pnlRight.Controls.Add(cboTarget);
            pnlRight.Controls.Add(pnlLabelRow);
            pnlRight.Controls.Add(pnlFull);
            pnlRight.Controls.Add(tblButtons);

            txtPrompt.Multiline     = true;
            txtPrompt.AcceptsTab    = false;
            txtPrompt.WordWrap      = true;
            txtPrompt.ScrollBars    = RichTextBoxScrollBars.Vertical;
            txtPrompt.Dock          = DockStyle.Fill;
            txtPrompt.Font          = new Font("Consolas", 10F);
            txtPrompt.KeyDown      += new KeyEventHandler(Prompt_KeyDown);
            WireSlash();

            // The bar between the text and the Send area: drag it left for a wider Send to list,
            // right for more text. The width is remembered (ComposeSendWidth, Story 6828).
            splSend.Dock      = DockStyle.Right;
            splSend.Width     = 6;
            splSend.MinSize   = cDockSettings.CNST_COMPOSE_SEND_MIN_WIDTH;
            splSend.MinExtra  = 120;               // always leave the text this much
            splSend.BackColor = SystemColors.ControlDark;
            splSend.Cursor    = Cursors.VSplit;
            splSend.SplitterMoved += SendWidthMoved;

            // The left side: the text alone, or (Run conversation) the conversation over the
            // text with a bar between them. Docked from the back: the text, its bar, the view.
            vwLive.Dock    = DockStyle.Fill;
            vwLive.Visible = false;
            vwLive.BubbleClicked += new Action<cHistoryEntry>(OpenBubble);
            vwLive.ReplyClicked  += new Action<cHistoryEntry>(ReplyToBubble);
            vwLive.QuestionChoiceClicked += new Action<cQuestionItem, int>(PickByClick);   // Story 6886
            vwLive.AskingNoteClicked += new Action(SubmitByClick);
            vwLive.MenuRowClicked    += new Action<int>(PickMenuRow);      // Story 7111
            vwLive.MenuKeyClicked    += new Action<string>(PressMenuKey);
            vwLive.Status        += delegate(string astr) { mactStatus(astr); };
            // Ctrl + wheel grows or shrinks the text, like Chrome (Story 7035).
            txtPrompt.CtrlWheel  += delegate(int aintDelta) { ZoomFont(true, aintDelta); };
            vwLive.CtrlWheel     += delegate(int aintDelta) { ZoomFont(false, aintDelta); };
            splPrompt.Dock      = DockStyle.Bottom;
            splPrompt.Height    = 5;
            splPrompt.MinSize   = 34;
            splPrompt.MinExtra  = 60;
            splPrompt.BackColor = SystemColors.ControlDark;
            splPrompt.Cursor    = Cursors.HSplit;
            splPrompt.Visible   = false;
            pnlLeft.Dock = DockStyle.Fill;
            pnlLeft.Controls.Add(vwLive);
            pnlLeft.Controls.Add(splPrompt);
            // Story 7075: the text sits in pnlInput with the reply strip docked over it, so the bar
            // and the heights below size the two together.
            chpReply.Dock = DockStyle.Top;
            chpReply.Dropped += delegate { DropReply(); };
            pnlInput.Dock = DockStyle.Fill;
            pnlInput.Controls.Add(txtPrompt);
            // Story 7096: the formatting bar (Bold, Italic, Underline, lists) under the text. Round two: hidden
            // until the small "A" in the text's lower right corner shows it (as LeonardoWeb's notes do).
            barFormat = new cFormatBar(txtPrompt);
            pnlInput.Controls.Add(barFormat);
            togFormat.Toggled += delegate { ShowFormatBar(!mblnFormatOpen); };
            pnlInput.Controls.Add(togFormat);
            pnlInput.Resize += delegate { PlaceFormatToggle(); };
            pnlInput.Controls.Add(chpReply);
            pnlLeft.Controls.Add(pnlInput);
            // Story 7111 (asked: "Did you fix such that I know which pane is active in single
            // conversation mode?"): over the conversation, a bar naming the pane it is, in that
            // pane's tab color. The dock's own box only, in Run conversation (a conversation pane has
            // its own header). Added last, so it docks first, across the top.
            lblTalking.Dock      = DockStyle.Top;
            lblTalking.AutoSize  = false;
            lblTalking.Height    = lblTalking.Font.Height + 14;
            lblTalking.Font      = new Font("Segoe UI", 10F, FontStyle.Bold);
            lblTalking.Height    = lblTalking.Font.Height + 12;
            lblTalking.TextAlign = ContentAlignment.MiddleLeft;
            lblTalking.Padding   = new Padding(8, 0, 8, 0);
            lblTalking.AutoEllipsis = true;
            lblTalking.Visible   = false;
            pnlLeft.Controls.Add(lblTalking);

            // Docked from the back of the z-order: the Send area, then its bar, then the text fills.
            this.Controls.Add(pnlLeft);
            this.Controls.Add(splSend);
            this.Controls.Add(pnlRight);
            BuildFoldStrip();

            tmrLive.Interval = CNST_LIVE_TICK_MS;
            tmrLive.Tick    += delegate { RefreshLive(false); };

            tmrTarget.Interval = 400;
            tmrTarget.Tick    += delegate {
                ShowTarget();
                FollowTarget();
                RefreshTheme();            // another pane may have its own theme
                if (++mintTicks % CNST_SAMPLE_EVERY_TICKS == 0) SampleTabColors();
                if (mintTicks % CNST_STATE_EVERY_TICKS == 0) CheckAgentState();
                if (mintTicks % CNST_MENU_EVERY_TICKS == 1) { CheckScreenQuestion(); CheckMenu(); }
                // Story 7111: a menu open on the screen of the pane in view (typed in the terminal,
                // left open, queued) shows as the question card.
                if (mintTicks % CNST_MENU_EVERY_TICKS == 2 && mblnLive && !mblnCmdScreen && !mblnCmdWatch && !mblnMenuPicking
                    && !txtPrompt.ReadOnly && txtPrompt.TextLength == 0 && !SlashOpen()) {
                    fAgentAbsorbedTerminal paneOpen = mfncTarget();
                    if (paneOpen != null && !IsBusyOrAsking(paneOpen)) ShowOpenMenu(paneOpen);
                }
                // Story 7111: a command's menu can change by itself (a list still loading).
                if ((mblnCmdScreen || mblnCmdWatch) && mintTicks % 2 == 0 && !tmrCmdRead.Enabled && !mblnMenuPicking) {
                    fAgentAbsorbedTerminal paneCmd = mfncTarget();
                    if (mblnCmdScreen && paneCmd != null && !paneCmd.IsDisposed && paneCmd.AbsorbedHwnd == mhwndCmdScreen) ShowCmdScreen(paneCmd);
                    else if (mblnCmdWatch) WatchCmd(paneCmd);
                }
            };
            cboTarget.MouseEnter += delegate { SampleTabColors(); };
        }

        // The height of a row of buttons: 30 pixels at 100% display scaling, more as Windows
        // scaling makes the letters bigger (Story 6846, text cut off on a small laptop).
        private int RowHeight() {
            return Math.Max(30, btnSend.Font.Height + 14);
        }

        // The dock's own box remembers the Send area's width. A conversation pane does not.
        private void SendWidthMoved(object sender, SplitterEventArgs e) {
            try { cDockSettings.SaveComposeSendWidth(pnlRight.Width); } catch { /* not remembered, no harm */ }
        }

        // Shows or hides the box. Hidden, it does nothing at all.
        // Raised when Full Screen is pressed or released: the dock hides or shows the panes.
        public event Action<bool> FullScreenChanged;

        public bool IsFullScreen { get { return chkFull.Checked; } }

        // Releases Full Screen (the box being hidden, for one), which brings the panes back.
        public void LeaveFullScreen() {
            if (chkFull.Checked) chkFull.Checked = false;
        }

        // Single conversation (Story 7095): the box fills the dock and shows the Run conversation
        // of the pane in Send to. Pressing Dock afterwards hands the panes back.
        public void EnterSingleConversation() {
            if (!IsCard && cboUpMode.SelectedIndex != (int)eUpMode.Live) cboUpMode.SelectedIndex = (int)eUpMode.Live;
            if (!chkFull.Checked) chkFull.Checked = true;
        }

        // Whether the box is switched on. Visible alone cannot say: it is false while the dock
        // itself is not on screen yet, and Run conversation then never started (1.0.35).
        private bool mblnShown;

        public void SetShown(bool ablnShow) {
            if (!ablnShow) {
                LeaveFullScreen();
                mstrLastState = null;
                if (AgentStateChanged != null) AgentStateChanged("", -1);
            }
            mblnShown    = ablnShow;
            this.Visible = ablnShow;
            if (ablnShow) { ShowTarget(); tmrTarget.Start(); }
            else tmrTarget.Stop();
            ApplyLive();
        }

        // ------------------------------------------------------------ Run conversation

        private const int CNST_LIVE_TICK_MS      = 1500;
        private const int CNST_LIVE_UNSTAMPED_TICKS = 4;    // no change sign (Copilot): reread this often
        private const int CNST_PIDS_KEEP_MS      = 15000;   // how long a pane's processes are trusted

        private bool        mblnLive;
        private int         mintHeightBeforeLive = -1;    // the height to go back to, when the box grew
        private volatile bool mblnLiveLoading;
        private bool        mblnLiveForcePending;     // a reread asked for while one was running
        private Form        mfrmLivePane;
        private string      mstrLiveStamp;
        private int         mintLiveTicks;
        private IntPtr      mhwndPids = IntPtr.Zero;
        private List<uint>  mlstPids;
        private DateTime    mdtPids = DateTime.MinValue;

        // Shows or hides the conversation to match the list and whether the box is shown.
        private void ApplyLive() {
            bool blnLive = mblnShown && UpMode() == eUpMode.Live;
            if (blnLive == mblnLive) return;
            mblnLive = blnLive;
            pnlLeft.SuspendLayout();
            if (blnLive) {
                pnlInput.Dock   = DockStyle.Bottom;
                pnlInput.Height = CNST_LIVE_PROMPT_HEIGHT + (chpReply.Visible ? chpReply.Height : 0)
                                + (mblnFormatOpen ? barFormat.Height : 0);
                splPrompt.Visible = true;
                vwLive.Visible    = true;
            } else {
                vwLive.Visible    = false;
                splPrompt.Visible = false;
                pnlInput.Dock     = DockStyle.Fill;
            }
            pnlLeft.ResumeLayout(true);
            if (blnLive) {
                // A conversation needs room: a short box grows, and goes back when this is turned
                // off. A conversation pane fills its cell and never grows.
                if (!IsCard && this.Height < CNST_LIVE_MIN_HEIGHT) {
                    mintHeightBeforeLive = this.Height;
                    this.Height = CNST_LIVE_MIN_HEIGHT;
                }
                mfrmLivePane    = null;
                mfrmLiveShowing = null;
                mstrLiveStamp   = null;
                vwLive.SetMessage("Reading the conversation...");
                RefreshLive(true);
                tmrLive.Start();
            } else {
                tmrLive.Stop();
                if (mintHeightBeforeLive > 0) { this.Height = mintHeightBeforeLive; mintHeightBeforeLive = -1; }
            }
        }

        // The pane's processes, found again every few seconds (finding them borrows its console,
        // so it is done here, on the window's thread, and not too often).
        private List<uint> PidsFor(IntPtr ahwnd) {
            if (ahwnd == mhwndPids && mlstPids != null && (DateTime.Now - mdtPids).TotalMilliseconds < CNST_PIDS_KEEP_MS)
                return mlstPids;
            List<uint> lst;
            try { lst = cConsoleInput.ConsoleProcesses(ahwnd); } catch (Exception) { lst = null; }
            mhwndPids = ahwnd; mlstPids = lst; mdtPids = DateTime.Now;
            return lst;
        }

        // Rereads the conversation when it changed (or the pane did), off the window's thread,
        // since a long transcript takes a moment to read.
        private void RefreshLive(bool ablnForce) {
            if (!mblnLive) return;
            if (mblnCmdScreen) {
                fAgentAbsorbedTerminal paneCmd = mfncTarget();
                if (paneCmd != null && !paneCmd.IsDisposed && paneCmd.AbsorbedHwnd == mhwndCmdScreen) { ShowCmdScreen(paneCmd); return; }
                mblnCmdScreen = false;              // another pane picked: its conversation
            }
            if (mblnLiveScreen && !ablnForce) ShowPaneScreen(mfncTarget());
            if (mblnLiveLoading) { if (ablnForce) mblnLiveForcePending = true; return; }
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null) {
                mfrmLivePane = null; mstrLiveStamp = null;
                vwLive.SetMessage("Pick a pane in Send to (or click inside one) to see its conversation.");
                return;
            }
            bool blnNewPane = pane != mfrmLivePane;
            List<uint> lstPids = PidsFor(pane.AbsorbedHwnd);
            if (lstPids == null || lstPids.Count == 0) {
                vwLive.SetMessage("No agent was found in " + pane.Text + ".");
                mfrmLivePane = pane;
                return;
            }
            mintLiveTicks++;
            bool blnCheckOnly = !ablnForce && !blnNewPane;
            bool blnUnstampedDue = mintLiveTicks % CNST_LIVE_UNSTAMPED_TICKS == 0;
            string strStampWas = mstrLiveStamp;
            mblnLiveLoading = true;
            List<uint> lstFor = new List<uint>(lstPids);
            string strPaneName = pane.Text;
            // Off the window's thread, the change check too (Story 6848: reading Copilot's
            // record on the window thread made the cursor sluggish across the machine).
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                string strStamp = null;
                try { strStamp = cAgentHistory.ConversationStamp(lstFor); } catch (Exception) { strStamp = null; }
                if (blnCheckOnly && ((strStamp != null && strStamp == strStampWas) || (strStamp == null && !blnUnstampedDue))) {
                    // Nothing changed. A reread asked for meanwhile still happens.
                    try {
                        if (this.IsDisposed || !this.IsHandleCreated) { mblnLiveLoading = false; return; }
                        this.BeginInvoke(new MethodInvoker(delegate {
                            mblnLiveLoading = false;
                            if (mblnLiveForcePending || mfncTarget() != pane) { mblnLiveForcePending = false; RefreshLive(true); }
                        }));
                    } catch (Exception) {
                        mblnLiveLoading = false;
                    }
                    return;
                }
                List<cHistoryEntry> lst = null;
                try { lst = cAgentHistory.ConversationForPids(lstFor, CNST_CONVERSATION_MAX); } catch (Exception) { lst = null; }
                bool blnNewSession = false;
                if (lst == null) { try { blnNewSession = cAgentHistory.HasSession(lstFor); } catch (Exception) { } }
                try {
                    // No window yet (a conversation pane read before it was placed): never leave
                    // the load marked running, or the view would wait for it forever (1.0.40).
                    if (this.IsDisposed || !this.IsHandleCreated) { mblnLiveLoading = false; return; }
                    this.BeginInvoke(new MethodInvoker(delegate {
                        mblnLiveLoading = false;
                        if (!mblnLive) return;                           // turned off meanwhile
                        if (mfncTarget() != pane) { mblnLiveForcePending = false; RefreshLive(true); return; }   // another pane picked: read that one
                        mblnLiveForcePending = false;
                        mfrmLivePane  = pane;
                        mstrLiveStamp = strStamp;
                        mlstLiveRaw   = lst;
                        if (mblnCmdScreen) return;                       // a command's screen is up meanwhile
                        // A new session has nothing to show until its first message (Story 6850,
                        // Tony saw "No conversation found" on every pane he spawned). The pane's
                        // name is left out: right after a spawn it is still the startup command.
                        mblnLiveScreen = lst == null && !blnNewSession;
                        if (mblnLiveScreen) ShowPaneScreen(pane);
                        else if (lst == null && blnNewSession)
                            vwLive.SetMessage("New session. Nothing has been said yet.\r\nWrite below and the conversation shows here.");
                        else if (lst == null) vwLive.SetMessage("No conversation yet for " + strPaneName
                            + ".\r\nIt shows here once Claude Code or GitHub Copilot CLI has started in this pane.");
                        else vwLive.SetEntries(Shown(lst), blnNewPane);
                    }));
                } catch (Exception) {
                    mblnLiveLoading = false;
                }
            });
        }

        // No conversation and no agent session yet (Story 6852): the agent is starting, asking
        // something before it starts (a folder to trust, a sign-in), or not there at all. The
        // terminal is hidden in conversation mode, so its screen is shown instead, read on every
        // tick until a session turns up. Read on the window's thread, like the menu check.
        private bool mblnLiveScreen;

        private void ShowPaneScreen(fAgentAbsorbedTerminal apane) {
            if (apane == null || apane.IsDisposed) return;
            string[] astrLines = null;
            try { astrLines = cConsoleInput.ReadScreen(apane.AbsorbedHwnd); } catch (Exception) { }
            if (astrLines == null) {
                vwLive.SetMessage("No conversation yet for " + apane.Text + ".\r\nIt shows here once Claude Code or GitHub Copilot CLI has started in this pane.");
                return;
            }
            vwLive.SetScreen("No conversation yet. The terminal shows this now (a question here is answered in the Keys window):", astrLines);
        }

        // A slash command sent from the box (Story 6851 follow-up, Tony: "the fact that I entered
        // this did not display in the output, and though the /skills command ran and put a list in
        // the terminal, the list did not display in the output either, so I could not make a
        // selection from it"). An agent keeps no record of a command in the conversation, and what
        // it shows for one (a list, a menu, a settings screen) is only on its screen. So after a
        // command is sent, the conversation view shows the terminal's screen, read again on every
        // tick and after every key, and while the box is empty the arrows, Enter, Esc and Tab go to
        // the terminal, so a pick is made right there. Typing in the box, or picking another pane,
        // brings the conversation back.
        //
        // Story 7111, round three (asked: "When I send slash review, I get an absurd message saying
        // 'while the box is empty, the arrows ... go to it.' ... I have no idea what those arrows move
        // to or how to resume from an invisible list"): the pane was busy, so the agent QUEUED the
        // command and drew no menu, and the view still swapped the conversation for the terminal's
        // lines. Now a sent command is only WATCHED (mblnCmdWatch): the conversation stays, and the
        // view changes only when the command's menu (or its one-line answer) is really on the screen.
        // Sent to a busy pane, the watch waits until the agent finishes and the menu opens. A command
        // that starts the agent working (/review, a skill) ends the watch. The terminal's raw lines
        // are never shown for a command any more.
        private bool     mblnCmdScreen;          // the view shows the command's menu or answer
        private bool     mblnCmdWatch;           // a command was sent: watching the screen for its menu
        private bool     mblnCmdQueued;          // the pane was busy when it was sent
        private DateTime mdtCmdSent;
        private DateTime mdtCmdIdleSince = DateTime.MinValue;
        private IntPtr mhwndCmdScreen = IntPtr.Zero;
        private string mstrCmdSent = "";
        private readonly Timer tmrCmdRead = new Timer();
        private const int CNST_CMD_IDLE_SECONDS = 6;     // idle this long with no menu: the watch ends

        private void StartCmdScreen(fAgentAbsorbedTerminal apane, string astrCommand) {
            if (!mblnLive || apane == null || apane.IsDisposed) return;
            if (mblnCmdScreen) EndCmdScreen();
            mblnCmdScreen   = false;
            mblnCmdWatch    = true;
            mblnCmdQueued   = PaneBusy(apane.AbsorbedHwnd);
            mhwndCmdScreen  = apane.AbsorbedHwnd;
            mstrCmdSent     = (astrCommand ?? "").Trim();
            mdtCmdSent      = DateTime.Now;
            mdtCmdIdleSince = DateTime.MinValue;
            mblnCmdMenuSeen = false;
            mintCmdMenuMisses = 0;
            mstrCmdChosen   = null;
            cMenuLog.Write("WATCH start " + mstrCmdSent + " queued=" + mblnCmdQueued);
            // The agent takes a moment to draw what the command shows.
            ReadCmdScreenSoon(400);
        }

        // Story 7111, round five (asked: "I use slash resume and nothing happens ... I see Search:
        // /resume, and at the bottom 'esc exit search'"): the menu of an earlier /resume was still
        // open in the pane, and the next /resume was typed into ITS search box. So before anything is
        // typed into a pane (a send, or the "/" mirroring), its screen is read: a menu open there is
        // shown as the question card, and nothing is typed into it. And any menu open on the screen
        // of the pane in view shows, however it got there (typed in the terminal, left open, queued).
        private cScreenMenu OpenMenu(fAgentAbsorbedTerminal apane, out string astrCommand) {
            astrCommand = "";
            if (apane == null || apane.IsDisposed) return null;
            string[] astrLines = null;
            try { astrLines = cConsoleInput.ReadScreen(apane.AbsorbedHwnd); } catch (Exception) { }
            if (astrLines == null) return null;
            cScreenMenu menu = MenuFor(apane, astrLines, "");
            if (menu == null || menu.IsResult || menu.IsLoose) return null;   // a loose reading only after a command is sent
            astrCommand = cScreenMenu.LastEcho(astrLines);
            string strSig = menu.Signature;
            if (strSig != mstrOpenMenuLogged) { mstrOpenMenuLogged = strSig; cMenuLog.Screen("OPEN MENU seen on the screen (" + menu.Rows.Count + " rows, cursor " + menu.CursorIndex + ")", astrLines); }
            return menu;
        }

        private string mstrOpenMenuLogged;

        // Shows the menu open on apane's screen. False when there is none, or a question owns it.
        private bool ShowOpenMenu(fAgentAbsorbedTerminal apane) {
            if (!mblnLive || apane == null || apane.IsDisposed) return false;
            if (QuestionKeysOn() || mhwndScreenQ != IntPtr.Zero || QuestionWaitingAtEnd()) return false;
            int intState;
            if (mdicPaneState.TryGetValue(apane.AbsorbedHwnd, out intState) && intState == cAgentHistory.CNST_ASKING) return false;
            string strCmd;
            cScreenMenu menu = OpenMenu(apane, out strCmd);
            if (menu == null) return false;
            mblnCmdWatch    = false;
            mblnCmdScreen   = true;
            mhwndCmdScreen  = apane.AbsorbedHwnd;
            mstrCmdSent     = strCmd.Length > 0 ? strCmd : "menu";
            mblnCmdMenuSeen = false;
            mintCmdMenuMisses = 0;
            mstrCmdChosen   = null;
            ShowCmdScreen(apane);
            return mblnCmdScreen;
        }

        private bool IsBusyOrAsking(fAgentAbsorbedTerminal apane) {
            int intState;
            return apane != null && mdicPaneState.TryGetValue(apane.AbsorbedHwnd, out intState)
                && (intState == 1 || intState == cAgentHistory.CNST_ASKING);
        }

        // The menu on apane's screen. Claude Code: read row by row, or none. GitHub Copilot CLI (no
        // menu of it seen yet, Story 7111): row by row when two rows and a cursor read cleanly, else
        // the loose reading (its lines in a card, worked with the keys), so a Copilot menu never
        // shows as nothing.
        private cScreenMenu MenuFor(fAgentAbsorbedTerminal apane, string[] aastrLines, string astrCommand) {
            if (aastrLines == null) return null;
            cScreenMenu menu = null;
            try { menu = cScreenMenu.Parse(aastrLines, astrCommand); } catch (Exception) { }
            if (PaneIsClaude(apane)) return menu;
            if (menu != null && (menu.IsResult || (menu.Rows.Count >= 2 && menu.CursorIndex >= 0))) return menu;
            cScreenMenu loose = null;
            try { loose = cScreenMenu.ParseLoose(aastrLines, astrCommand); } catch (Exception) { }
            return loose ?? menu;
        }

        private bool PaneBusy(IntPtr ahwnd) {
            int intState;
            return mdicPaneState.TryGetValue(ahwnd, out intState) && intState == 1;
        }

        // Reads the screen while a command is watched. Its menu takes over the view; so does its
        // one-line answer, when it came at once from an idle pane. A busy pane is waited for.
        private void WatchCmd(fAgentAbsorbedTerminal apane) {
            if (!mblnCmdWatch || mblnCmdScreen) return;
            if (apane == null || apane.IsDisposed || apane.AbsorbedHwnd != mhwndCmdScreen) { mblnCmdWatch = false; return; }
            string[] astrLines = null;
            try { astrLines = cConsoleInput.ReadScreen(apane.AbsorbedHwnd); } catch (Exception) { }
            cScreenMenu menu = MenuFor(apane, astrLines, mstrCmdSent);
            bool blnBusy  = PaneBusy(apane.AbsorbedHwnd);
            bool blnFresh = !mblnCmdQueued && !blnBusy && (DateTime.Now - mdtCmdSent).TotalSeconds < 8;
            cMenuLog.Write("WATCH read: menu=" + (menu == null ? "none" : menu.IsResult ? "answer" : (menu.IsLoose ? "loose, " : "") + "rows " + menu.Rows.Count)
                + " busy=" + blnBusy + " fresh=" + blnFresh + " after " + (int)(DateTime.Now - mdtCmdSent).TotalMilliseconds + " ms; "
                + (astrLines == null ? "screen not read" : astrLines.Length + " lines, " + cConsoleInput.LastScreenInfo));
            if (menu != null && !menu.IsResult && !mblnCmdMenuSeen) cMenuLog.Screen("WATCH found a menu", astrLines);
            if (menu != null && (!menu.IsResult || blnFresh)) {
                mblnCmdScreen = true;
                mblnCmdWatch  = false;
                ShowCmdScreen(apane);
                if (!menu.IsResult) mactStatus("Click a row in the " + mstrCmdSent + " menu to choose it, or click the note under it to close it.");
                return;
            }
            if (blnBusy) {
                // Sent to a busy pane: wait for it (half an hour at most). Sent to an idle pane and
                // the agent started working: the command was a prompt (/review), nothing to show.
                if (!mblnCmdQueued || (DateTime.Now - mdtCmdSent).TotalMinutes > 30) {
                    mblnCmdWatch = false;
                    cMenuLog.Screen("WATCH ends: the pane is working (a prompt command)", astrLines);
                }
                mdtCmdIdleSince = DateTime.MinValue;
                return;
            }
            if (mdtCmdIdleSince == DateTime.MinValue) mdtCmdIdleSince = DateTime.Now;
            if ((DateTime.Now - mdtCmdIdleSince).TotalSeconds > CNST_CMD_IDLE_SECONDS) {
                mblnCmdWatch = false;
                cMenuLog.Screen("WATCH ends: idle with no menu", astrLines);
                return;
            }
            if ((DateTime.Now - mdtCmdSent).TotalSeconds < 4) ReadCmdScreenSoon(500);
        }

        private void EndCmdScreen() {
            if (!mblnCmdScreen) return;
            try { cMenuLog.Write("MENU ends (" + new System.Diagnostics.StackTrace().GetFrame(1).GetMethod().Name + ")"); } catch (Exception) { }
            mblnCmdWatch  = false;
            mblnCmdScreen = false;
            HideMenu();
            tmrCmdRead.Stop();
            mstrLiveStamp = null;
            if (mlstLiveRaw != null) vwLive.SetEntries(Shown(mlstLiveRaw), true);
            RefreshLive(true);
        }

        private void ReadCmdScreenSoon(int aintMs) {
            tmrCmdRead.Stop();
            tmrCmdRead.Interval = aintMs;
            tmrCmdRead.Start();
        }

        // Story 7111: the menu is drawn as a card (cScreenMenu, cScreenMenuCard), not as the
        // terminal's lines. Once a menu has shown and then closed (picked, or Esc), the
        // conversation comes back by itself, with the agent's one-line answer in the status bar
        // ("Resume cancelled"). Two reads in a row without it, so a redraw does not end it.
        private bool mblnCmdMenuSeen;
        private string mstrCmdChosen;      // the row a click picked (with Enter), for the status bar
        private int  mintCmdMenuMisses;

        private void ShowCmdScreen(fAgentAbsorbedTerminal apane) {
            string[] astrLines = null;
            try { astrLines = cConsoleInput.ReadScreen(apane.AbsorbedHwnd); } catch (Exception) { }
            if (astrLines == null) { mblnCmdScreen = false; return; }
            cScreenMenu menu = MenuFor(apane, astrLines, mstrCmdSent);
            if (menu != null && !menu.IsResult) {
                if (!mblnCmdMenuSeen) cMenuLog.Write("MENU shown: " + mstrCmdSent + ", " + menu.Rows.Count + " rows");
                mblnCmdMenuSeen = true;
                mintCmdMenuMisses = 0;
                ShowMenu(menu);
                return;
            }
            if (mblnCmdMenuSeen) {
                if (++mintCmdMenuMisses < 2) { ReadCmdScreenSoon(250); return; }
                // What you chose by clicking, else the agent's one-line answer (which may be an older
                // one still on the screen, so a click's own words win).
                string strSaid = mstrCmdChosen != null ? "chose " + mstrCmdChosen
                               : menu != null && menu.Result.Count > 0 ? menu.Result[0] : "";
                EndCmdScreen();
                if (strSaid.Length > 0) mactStatus(mstrCmdSent + ": " + strSaid);
                return;
            }
            if (menu != null) { ShowCmdAnswer(menu); return; }
            // Nothing the dock can draw: the conversation, never the terminal's raw lines.
            EndCmdScreen();
        }

        // Story 7111, round four (asked: "it is ugly again, not nice like questions and answers
        // are"): a command's menu is drawn AS A QUESTION, with the question code, under the
        // conversation, in the question style and theme you chose. Its band names the command
        // ("/RESUME"), each row is a choice with its details under it, the cursor's row is ringed,
        // and a click picks it (PickByClick hands it to PickMenuRow). The note under it closes the
        // menu. A command that answered in text shows as an answer bubble.
        private cScreenMenu mMenuNow;
        private readonly List<int> mlstMenuRowOf = new List<int>();     // choice index -> row in mMenuNow.Rows

        private void ShowMenu(cScreenMenu am) {
            mMenuNow = am;
            mlstMenuRowOf.Clear();
            cQuestionItem it = new cQuestionItem();
            it.Badge = am.Command.Length > 0 ? am.Command.ToUpperInvariant() : "MENU";
            it.Mark  = "/";
            List<string> lstText = new List<string>();
            if (am.Title.Length > 0) lstText.Add(am.Title);
            foreach (string l in am.Lines) lstText.Add(l);
            it.Text = lstText.Count > 0 ? String.Join("\n", lstText.ToArray()) : "Choose one.";
            string strMore = "";
            string strCursor = null;
            for (int i = 0; i < am.Rows.Count; i++) {
                cScreenMenuRow r = am.Rows[i];
                if (r.IsMore) { strMore = r.MoreText; continue; }
                if (r.IsHeader) continue;
                it.Choices.Add(new cQuestionChoice((r.IsChecked ? CNST_MENU_TICK : "") + r.Label, r.Detail));
                mlstMenuRowOf.Add(i);
                if (r.IsCursor) strCursor = (r.IsChecked ? CNST_MENU_TICK : "") + r.Label + "  " + r.Detail;
                if (r.MoreBelow) strMore = "More below";
            }
            List<cQuestionItem> lst = new List<cQuestionItem>();
            lst.Add(it);
            vwLive.SetScreenQuestion(cAgentHistory.QuestionEntry(lst));
            vwLive.SetQuestionCursor(strCursor);
            if (am.IsLoose || it.Choices.Count == 0)
                vwLive.SetAsking("Use the arrow keys and Enter while the box below is empty to choose. Click here, or press Esc, to close the menu.");
            else
                vwLive.SetAsking("Click a row to choose it, or click here to close the menu."
                    + (strMore.Length > 0 ? "  (" + strMore + ": the arrow keys scroll while the box below is empty.)" : ""));
        }

        private static readonly string CNST_MENU_TICK = ((char)0x2713).ToString() + " ";

        // A command's one-line (or few-line) answer, as an answer bubble under the conversation.
        private void ShowCmdAnswer(cScreenMenu am) {
            mMenuNow = null;
            mlstMenuRowOf.Clear();
            vwLive.SetAsking(null);
            vwLive.SetQuestionCursor(null);
            vwLive.SetScreenQuestion(new cHistoryEntry(am.Command + "\n" + String.Join("\n", am.Result.ToArray()), true));
        }

        private void HideMenu() {
            if (mMenuNow == null && mlstMenuRowOf.Count == 0) { vwLive.SetScreenQuestion(null); return; }
            mMenuNow = null;
            mlstMenuRowOf.Clear();
            vwLive.SetScreenQuestion(null);
            vwLive.SetAsking(null);
            vwLive.SetQuestionCursor(null);
        }

        // A row of a command's menu clicked (Story 7111): the arrows that move the agent's cursor to
        // it, one at a time, then a look at the screen to be sure the cursor is on it (a row the
        // cursor skips, such as a note in /config, would throw a count off), then Enter when the
        // menu takes Enter. A menu with no Enter (/skills: Space changes a skill) only moves.
        private bool   mblnMenuPicking;
        private string mstrPickLabel, mstrPickDetail;
        private bool   mblnPickEnter;
        private int    mintPickTries;

        private fAgentAbsorbedTerminal MenuPane() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (!mblnCmdScreen || pane == null || pane.IsDisposed || pane.AbsorbedHwnd != mhwndCmdScreen) {
                mactStatus("That menu is not waiting in the pane now.");
                return null;
            }
            return pane;
        }

        private void PickMenuRow(int aintRow) {
            fAgentAbsorbedTerminal pane = MenuPane();
            cMenuLog.Write("PICK row " + aintRow + ": pane " + (pane == null ? "none" : pane.Text) + ", picking " + mblnMenuPicking
                + ", cursor " + (mMenuNow == null ? -9 : mMenuNow.CursorIndex));
            cScreenMenu menu = mMenuNow;
            if (pane == null || menu == null || mblnMenuPicking || aintRow < 0 || aintRow >= menu.Rows.Count) return;
            int intCursor = menu.CursorIndex;
            cScreenMenuRow row = menu.Rows[aintRow];
            mstrPickLabel  = row.Label;
            mstrPickDetail = row.Detail;
            // A click picks: Enter, which a narrow pane's key line may not even list (/resume drops
            // "enter to resume" when it wraps). Not in a list where Space changes a setting and no
            // Enter is offered (/skills): there a click only moves the cursor.
            bool blnEnter = false, blnSpaceChanges = false;
            foreach (cScreenMenuHint h in menu.Hints) {
                if (h.Send == "\r") blnEnter = true;
                string w = (h.Words ?? "").ToLowerInvariant();
                if (h.Send == " " && (w.StartsWith("change") || w.StartsWith("toggle"))) blnSpaceChanges = true;
            }
            mblnPickEnter  = blnEnter || !blnSpaceChanges;
            mintPickTries  = 0;
            txtPrompt.Focus();
            if (intCursor < 0) {
                mactStatus("The pane shows no cursor in that list. Use the arrows and Enter while the box is empty.");
                return;
            }
            mblnMenuPicking = true;
            MoveMenuCursor(pane.AbsorbedHwnd, menu.PickIndex(aintRow) - menu.PickIndex(intCursor));
        }

        private void MoveMenuCursor(IntPtr ahwnd, int aintSteps) {
            List<string> lstKeys = new List<string>();
            string strKey = cConsoleInput.KeyCode(aintSteps > 0 ? Keys.Down : Keys.Up);
            for (int n = Math.Abs(aintSteps); n > 0; n--) lstKeys.Add(strKey);
            int i = 0;
            Timer t = new Timer();
            t.Interval = 60;
            t.Tick += delegate {
                if (i < lstKeys.Count) { cConsoleInput.PressKeys(ahwnd, lstKeys[i++]); return; }
                t.Stop(); t.Dispose();
                Timer tw = new Timer();
                tw.Interval = 140;     // the agent redraws
                tw.Tick += delegate { tw.Stop(); tw.Dispose(); CheckMenuPick(ahwnd); };
                tw.Start();
            };
            t.Start();
        }

        private void CheckMenuPick(IntPtr ahwnd) {
            cScreenMenu menu = null;
            try { menu = cScreenMenu.Parse(cConsoleInput.ReadScreen(ahwnd), mstrCmdSent); } catch (Exception) { }
            int intCursor = menu == null ? -1 : menu.CursorIndex;
            if (menu == null || menu.IsResult || intCursor < 0) { mblnMenuPicking = false; ReadCmdScreenSoon(150); return; }
            ShowMenu(menu);
            int intWant = -1;
            for (int i = 0; i < menu.Rows.Count && intWant < 0; i++)
                if (menu.Rows[i].Label == mstrPickLabel && menu.Rows[i].Detail == mstrPickDetail && !menu.Rows[i].IsMore) intWant = i;
            if (intWant == intCursor) {
                mblnMenuPicking = false;
                if (mblnPickEnter) { cConsoleInput.PressKeys(ahwnd, "\r"); mstrCmdChosen = mstrPickLabel; }
                ReadCmdScreenSoon(mblnPickEnter ? 250 : 150);
                return;
            }
            if (intWant < 0 || ++mintPickTries > 3) {
                mblnMenuPicking = false;
                mactStatus("Could not move to that row. Use the arrows and Enter while the box is empty.");
                return;
            }
            MoveMenuCursor(ahwnd, menu.PickIndex(intWant) - menu.PickIndex(intCursor));
        }

        // A key cap under the menu clicked (Story 7111): Esc, Enter, Space, Ctrl+A ... go to the pane.
        private void PressMenuKey(string astrSend) {
            cMenuLog.Write("NOTE clicked: Esc to the menu");
            fAgentAbsorbedTerminal pane = MenuPane();
            if (pane == null || String.IsNullOrEmpty(astrSend) || mblnMenuPicking) return;
            txtPrompt.Focus();
            string strProblem = cConsoleInput.PressKeys(pane.AbsorbedHwnd, astrSend);
            if (strProblem != null) mactStatus("Not sent: " + strProblem);
            ReadCmdScreenSoon(200);
        }

        // Keys for the terminal while a command's screen shows and the box is empty. True when used.
        private bool CmdScreenKey(KeyEventArgs e) {
            bool blnQuestion = !mblnCmdScreen && QuestionKeysOn();
            if ((!mblnCmdScreen && !blnQuestion) || txtPrompt.TextLength > 0 || e.Alt) return false;
            // Story 7111: a menu's Ctrl+letter keys (/resume: Ctrl+A shows every project).
            if (e.Control) {
                if (!mblnCmdScreen || e.Shift || e.KeyCode < Keys.A || e.KeyCode > Keys.Z) return false;
                fAgentAbsorbedTerminal paneCtl = mfncTarget();
                if (paneCtl == null || paneCtl.IsDisposed || paneCtl.AbsorbedHwnd != mhwndCmdScreen) return false;
                cConsoleInput.PressKeys(paneCtl.AbsorbedHwnd, ((char)(e.KeyCode - Keys.A + 1)).ToString());
                e.SuppressKeyPress = true;
                e.Handled = true;
                ReadCmdScreenSoon(200);
                return true;
            }
            switch (e.KeyCode) {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End:
                case Keys.Enter: case Keys.Escape: case Keys.Tab: case Keys.Space:
                    break;
                default: return false;
            }
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null || pane.IsDisposed || pane.AbsorbedHwnd != (blnQuestion ? mhwndQuestionKeys : mhwndCmdScreen)) { EndCmdScreen(); return false; }
            string strCode = e.KeyCode == Keys.Space ? " " : cConsoleInput.KeyCode(e.KeyData);
            if (strCode == null) { cMenuLog.Write("KEY " + e.KeyData + ": no code for it"); return false; }
            if (blnQuestion && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)) vwLive.NoteQuestionKey();   // Story 6886
            string strProblem = cConsoleInput.PressKeys(pane.AbsorbedHwnd, strCode);
            cMenuLog.Write("KEY " + e.KeyData + " sent to the pane: " + (strProblem ?? "ok"));
            if (strProblem != null) mactStatus("Not sent: " + strProblem);
            e.SuppressKeyPress = true;
            e.Handled = true;
            ReadCmdScreenSoon(150);
            return true;
        }

        // Another pane picked (in Send to, or by clicking in it): Run conversation empties at
        // once and reads that pane's conversation, opening at its newest message (Tony,
        // 2026-11-25: "clear the compose window when we select a new terminal").
        private void FollowTarget() {
            if (!mblnLive) return;
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null || pane == mfrmLivePane || pane == mfrmLiveShowing) return;
            mfrmLiveShowing = pane;
            mlstLiveRaw     = null;
            vwLive.SetMessage("Reading the conversation of " + pane.Text + "...");
            RefreshLive(true);
        }

        private Form mfrmLiveShowing;   // the pane the view was last emptied for

        // Popup on a bubble's right-click menu: its whole text in the answer window.
        private void OpenBubble(cHistoryEntry aEntry) {
            fAgentAbsorbedTerminal pane = mfncTarget();
            string strPane = pane == null ? "Agent Dock" : pane.Text;
            // Story 7075: not modal, so the box below keeps working while it is open.
            fAnswerPopup dlg = new fAnswerPopup(aEntry.IsAnswer ? "Answer" : "Your prompt", strPane, aEntry.Text);
            if (pane != null) dlg.Resend = delegate(string s) { return SendFromPopup(pane, s); };
            dlg.ShowModeless(this.FindForm(), this);
        }

        // Reply on a bubble's right-click menu (Story 6854). Tony: "it should put the text, quoted,
        // in the prompt pane, put one hard return and then leave it such that you can type a
        // response. It should be very clear ... that I am quoting the AI and replying to what he
        // said." So a line saying whose words they are, every line of them behind "> " (the
        // usual mark for a quote, which every agent reads), then one line break, the cursor
        // there. Whatever was already in the box stays above it.
        // Story 7075 (Tony: "could we have a snippet of the text in some kind of offset bubble linked to
        // the next message, but still keep what we are replying to separate from the response?"): the
        // message no longer goes INTO the text. It sits in the strip over it (chpReply), and the text
        // holds only your reply. Send puts the two together for the agent (cReplyQuote.Build), and the
        // conversation draws them apart again. Whatever was in the box stays: it is your reply.
        private void ReplyToBubble(cHistoryEntry aEntry) {
            if (aEntry == null) return;
            string strBody = (aEntry.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            if (strBody.Trim().Length == 0) return;
            // A reply to a reply quotes only the reply, not the quote inside it.
            string strQuote, strReplyPart; bool blnInner;
            if (cReplyQuote.TrySplit(strBody, out strQuote, out blnInner, out strReplyPart)) strBody = strReplyPart;
            SetReply(strBody, aEntry.IsAnswer);
            mintHistoryAt = -1;
            HideSlash();
            txtPrompt.SelectionStart  = txtPrompt.TextLength;
            txtPrompt.SelectionLength = 0;
            txtPrompt.Focus();
            mactStatus(aEntry.IsAnswer ? "Replying to the agent's answer. Type your reply; the X on the strip drops it."
                                       : "Coming back to your prompt. Type under it; the X on the strip drops it.");
        }

        // Shows the strip, the text box keeping its own height when the conversation is above it.
        private void SetReply(string astrQuote, bool ablnFromAnswer) {
            bool blnWas = chpReply.Visible;
            chpReply.SetQuote(astrQuote, ablnFromAnswer);
            // The conversation keeps its bottom edge in place itself (cConversationView.OnResize).
            if (mblnLive && !blnWas && chpReply.Visible) pnlInput.Height += chpReply.Height;
        }

        private void DropReply() {
            if (!chpReply.Visible) return;
            int intH = chpReply.Height;
            chpReply.ClearQuote();
            if (mblnLive) pnlInput.Height = Math.Max(CNST_LIVE_PROMPT_HEIGHT, pnlInput.Height - intH);
            txtPrompt.Focus();
        }

        // What Send types into the pane: the reply alone, or the quote and the reply together.
        private string WithReply(string astrText) {
            if (!chpReply.HasQuote) return astrText;
            return cReplyQuote.Build(chpReply.Quote, chpReply.FromAnswer, astrText);
        }

        // ------------------------------------------------------------ themes

        // The look of the pane being shown (Story 6846): its own theme and bubble style when it
        // has them (cPaneThemes), else the dock's. Called when any theme changes and when the
        // box moves to another pane. Painting again only when something changed.
        private cBubbleStyle mStyle = cBubbleStyle.Named(cBubbleStyle.CNST_DEFAULT);
        private string mstrThemeKey;

        public void RefreshTheme() {
            if (this.IsDisposed) return;
            fAgentAbsorbedTerminal pane = mfncTarget();
            IntPtr hwnd = pane == null ? IntPtr.Zero : pane.AbsorbedHwnd;
            cComposeTheme     theme = cPaneThemes.ThemeFor(hwnd);
            cBubbleStyle      style = cPaneThemes.StyleFor(hwnd);
            cConversationFont font  = cPaneThemes.FontFor(hwnd);
            bool blnHideNotes = cDockSettings.HideWorkingNotes;
            bool blnHideSend  = IsCard ? cPaneThemes.HideSendArea(mfrmPane.AbsorbedHwnd) : cDockSettings.ComposeSendHidden;
            if (blnHideSend != mblnSendHidden) ApplySendArea(blnHideSend);
            if (blnHideNotes != mblnNotesHidden) {
                mblnNotesHidden = blnHideNotes;
                if (mlstLiveRaw != null) vwLive.SetEntries(Shown(mlstLiveRaw), false);
            }
            if (IsCard) PaintHeader();
            cConversationFont fontPrompt = cPaneThemes.PromptFontFor(hwnd);
            cQuestionStyle qstyle = cPaneThemes.QuestionStyleFor(hwnd);
            vwLive.SetQuestionStyle(qstyle);
            string strKey = theme.Name + "|" + style.Name + "|" + font.Name + "|" + fontPrompt.Name;
            if (strKey == mstrThemeKey) return;
            mstrThemeKey = strKey;
            mStyle = style;
            mFont  = font;
            // The compose box's own font (Tony: "fonts, for both the prompt/compose pane and the
            // output panes").
            Font fntOld = txtPrompt.Font;
            txtPrompt.Font = fontPrompt.Create();
            if (fntOld != null && fntOld != txtPrompt.Font) fntOld.Dispose();
            ApplyTheme(theme);
        }

        // Ctrl + wheel (Story 7035, Tony: "could the compose font grow as it does in chrome, if I
        // press CTRL + scroll and shrink if I scroll backwards?"). Over the text box it steps the
        // prompt font, over the conversation the conversation font, one size of
        // cConversationFont.Sizes per notch (a touchpad's small deltas add up to a notch). It is
        // kept where that look already lives: a conversation pane's own place, a pane that has
        // its own font, else the dock's global font. Remembered, like a Theme Viewer pick.
        private int mintWheelPrompt, mintWheelConversation;

        private void ZoomFont(bool ablnPrompt, int aintDelta) {
            int intSum = (ablnPrompt ? mintWheelPrompt : mintWheelConversation) + aintDelta;
            int intSteps = intSum / 120;
            intSum -= intSteps * 120;
            if (ablnPrompt) mintWheelPrompt = intSum; else mintWheelConversation = intSum;
            if (intSteps == 0) return;

            fAgentAbsorbedTerminal pane = mfncTarget();
            IntPtr hwnd = pane == null ? IntPtr.Zero : pane.AbsorbedHwnd;
            cConversationFont font = ablnPrompt ? cPaneThemes.PromptFontFor(hwnd) : cPaneThemes.FontFor(hwnd);
            float fltSize = font.Size;
            for (int i = 0; i < Math.Abs(intSteps); i++) fltSize = cConversationFont.NextSize(fltSize, intSteps);
            if (Math.Abs(fltSize - font.Size) < 0.01F) {
                mactStatus((intSteps > 0 ? "Largest" : "Smallest") + " size already: " + cConversationFont.SizeText(fltSize) + " pt.");
                return;
            }
            string strNew = font.WithSize(fltSize).Name;
            string strOwn = ablnPrompt ? cPaneThemes.PromptFontOverride(hwnd) : cPaneThemes.FontOverride(hwnd);
            bool blnThisPane = hwnd != IntPtr.Zero && (IsCard || strOwn != null);
            string strProblem = null;
            if (blnThisPane) {
                strProblem = ablnPrompt ? cPaneThemes.SetPromptFont(hwnd, strNew) : cPaneThemes.SetFont(hwnd, strNew);
            } else {
                try {
                    if (ablnPrompt) cDockSettings.SavePromptFont(strNew); else cDockSettings.SaveConversationFont(strNew);
                } catch (Exception ex) { strProblem = ex.Message; }
                cPaneThemes.RaiseChanged();
            }
            RefreshTheme();
            mactStatus((ablnPrompt ? "Prompt" : "Conversation") + " text " + cConversationFont.SizeText(fltSize) + " pt"
                + (blnThisPane ? " in " + pane.Text : "") + "." + (strProblem == null ? "" : " Not remembered: " + strProblem));
        }

        private cConversationFont mFont = cConversationFont.Named(cConversationFont.CNST_DEFAULT);
        private bool mblnNotesHidden;
        private bool mblnSendHidden;
        private List<cHistoryEntry> mlstLiveRaw;     // the conversation as read, before filtering

        // What Run conversation shows of the conversation as read: everything after the last
        // Clear Screen in this pane, and with Hide Working Notes on, only the agent's last message
        // of each run of messages (the notes it writes while it works come before it).
        private List<cHistoryEntry> Shown(List<cHistoryEntry> alst) {
            fAgentAbsorbedTerminal pane = mfncTarget();
            List<cHistoryEntry> lst = cClearMarks.After(pane == null ? IntPtr.Zero : pane.AbsorbedHwnd, alst);
            if (!mblnNotesHidden) return WithPending(pane, alst, lst);
            List<cHistoryEntry> lstOut = new List<cHistoryEntry>();
            for (int i = 0; i < lst.Count; i++) {
                bool blnNextIsAnswer = i + 1 < lst.Count && lst[i + 1].IsAnswer && !lst[i + 1].IsNote;
                // A working note: another answer follows. A question is never one (Story 6874), nor
                // an interruption (Story 7111).
                if (lst[i].IsAnswer && blnNextIsAnswer && lst[i].Questions == null && !lst[i].IsNote) continue;
                lstOut.Add(lst[i]);
            }
            return WithPending(pane, alst, lstOut);
        }

        // Prompts sent from this box that the agent has not written down yet (Story 6849, Tony:
        // "As soon as I press enter, the message I sent should show in this output pane"). The
        // conversation is read from the agent's own record, and the agent writes a prompt down only
        // when it takes it up: at once when it is waiting, but a message typed while it works waits
        // until it gets to it. So a sent prompt shows at the bottom at once and stays there until
        // the record has it, then shows where the agent took it.
        private sealed class cPending {
            public IntPtr   Hwnd;
            public string   Key;            // the text, its spaces evened out
            public string   Text;
            public int      SeenBefore;     // how many prompts with this text the record held when it was sent
            public DateTime At;
            // Story 7039: not typed yet. Sent while the pane waited on a question with fixed
            // choices, so it waits here and goes, as a message, once the question is answered.
            public bool     Held;
        }
        private const string CNST_HELD_NOTE = "(Waits until the question is answered, then goes by itself.)\r\n\r\n";
        private readonly List<cPending> mlstPending = new List<cPending>();
        private const int CNST_PENDING_MINUTES = 30;

        private static string PendingKey(string astrText) {
            return System.Text.RegularExpressions.Regex.Replace(astrText ?? "", @"\s+", " ").Trim();
        }

        private static int PromptsLike(List<cHistoryEntry> alst, string astrKey) {
            int n = 0;
            if (alst == null) return 0;
            foreach (cHistoryEntry e in alst) if (!e.IsAnswer && PendingKey(e.Text) == astrKey) n++;
            return n;
        }

        private void AddPending(fAgentAbsorbedTerminal apane, string astrText) {
            if (apane == null || !mblnLive) return;
            string strText = (astrText ?? "").TrimEnd('\r', '\n');
            if (strText.Trim().Length == 0 || strText.TrimStart().StartsWith("/")) return;   // a command is not a message
            cPending p = new cPending();
            p.Hwnd = apane.AbsorbedHwnd;
            p.Text = strText;
            p.Key  = PendingKey(strText);
            p.At   = DateTime.Now;
            p.SeenBefore = mfrmLivePane == apane ? PromptsLike(mlstLiveRaw, p.Key) : 0;
            mlstPending.Add(p);
            if (mfncTarget() == apane && mlstLiveRaw != null) vwLive.SetEntries(Shown(mlstLiveRaw), true);
        }

        // ---- Story 7039: hold a message while the pane waits on a question with fixed choices ----

        private readonly Dictionary<IntPtr, int> mdicPaneState = new Dictionary<IntPtr, int>();   // the last state read, per pane
        private bool mblnSendingHeld;

        // True when the pane is waiting on a question whose every part is a list of choices. A
        // question with a free-text part (or one we cannot read) takes what is typed as its answer.
        private bool HoldsMessages(fAgentAbsorbedTerminal apane) {
            int intState;
            if (apane == null || !mdicPaneState.TryGetValue(apane.AbsorbedHwnd, out intState) || intState != cAgentHistory.CNST_ASKING) return false;
            if (mhwndScreenQ == apane.AbsorbedHwnd) return true;            // a numbered menu read off the screen
            if (mfrmLivePane != apane || mlstLiveRaw == null) return false;  // no record to read: let it go as before
            for (int i = mlstLiveRaw.Count - 1; i >= 0; i--) {
                cHistoryEntry e = mlstLiveRaw[i];
                if (e.Questions == null) continue;
                if (e.Answer != null || e.Questions.Count == 0) return false;
                foreach (cQuestionItem q in e.Questions) if (q.Choices.Count == 0) return false;
                return true;
            }
            return false;
        }

        // The pane is no longer asking: its held messages go, one at a time, each typed and then
        // Entered like Send, and each then waits for the record like any sent message.
        private void SendHeld(fAgentAbsorbedTerminal apane) {
            if (mblnSendingHeld || mblnSending || apane == null || apane.IsDisposed) return;
            cPending p = mlstPending.Find(delegate(cPending x) { return x.Held && x.Hwnd == apane.AbsorbedHwnd; });
            if (p == null) return;
            IntPtr hwnd = apane.AbsorbedHwnd;
            string strProblem = cConsoleInput.TypeText(hwnd, p.Text);
            if (strProblem != null) { mactStatus("A waiting message was not sent yet: " + strProblem); return; }
            mblnSendingHeld = true;
            Timer t = new Timer();
            t.Interval = CNST_ENTER_DELAY_MS;
            t.Tick += delegate {
                t.Stop();
                t.Dispose();
                string strEnter = cConsoleInput.PressEnter(hwnd);
                mblnSendingHeld = false;
                if (strEnter != null) { mactStatus("A waiting message was typed, but Enter did not reach the pane: " + strEnter); return; }
                p.Held = false;
                p.At = DateTime.Now;
                p.SeenBefore = mfrmLivePane == apane ? PromptsLike(mlstLiveRaw, p.Key) : 0;
                mactStatus("The question was answered: sent your waiting message to " + apane.Text + ".");
                if (mblnLive && mfncTarget() == apane && mlstLiveRaw != null) vwLive.SetEntries(Shown(mlstLiveRaw), true);
                if (mlstPending.Exists(delegate(cPending x) { return x.Held && x.Hwnd == hwnd; })) {
                    Timer tNext = new Timer();                  // the next one a moment later, in order
                    tNext.Interval = 800;
                    tNext.Tick += delegate { tNext.Stop(); tNext.Dispose(); SendHeld(apane); };
                    tNext.Start();
                }
            };
            t.Start();
        }

        private string   mstrQuestionSeen;     // the waiting question last seen at the end, and when
        private DateTime mdtQuestionSeen;

        private List<cHistoryEntry> WithPending(fAgentAbsorbedTerminal apane, List<cHistoryEntry> alstRaw, List<cHistoryEntry> alstShown) {
            if (mlstPending.Count == 0 || apane == null) return alstShown;
            List<cHistoryEntry> lstOut = alstShown;
            // Story 7039: the agent records prompts in the order it takes them. So once a sent
            // message is in the record, any message sent BEFORE it to the same pane that is still
            // not in the record never arrived (a question form swallowed it, Rex found): it is taken
            // off the screen instead of sitting at the bottom for half an hour. Held ones were never
            // typed, so they are left alone.
            DateTime dtNewestArrived = DateTime.MinValue;
            for (int i = mlstPending.Count - 1; i >= 0; i--) {
                cPending p = mlstPending[i];
                if (!p.Held && (DateTime.Now - p.At).TotalMinutes > CNST_PENDING_MINUTES) { mlstPending.RemoveAt(i); continue; }
                if (p.Hwnd != apane.AbsorbedHwnd || p.Held) continue;
                if (PromptsLike(alstRaw, p.Key) > p.SeenBefore) {                          // the record has it now
                    if (p.At > dtNewestArrived) dtNewestArrived = p.At;
                    mlstPending.RemoveAt(i);
                }
            }
            if (dtNewestArrived > DateTime.MinValue)
                mlstPending.RemoveAll(delegate(cPending p) { return p.Hwnd == apane.AbsorbedHwnd && !p.Held && p.At < dtNewestArrived; });
            // A question waiting at the end stays the last thing shown (Story 6886): what you sent
            // before it appeared goes above it. Claude Code records a message sent while it works
            // only later, so until then such a message would sit under the question and hide it.
            cHistoryEntry entLast = alstShown.Count > 0 ? alstShown[alstShown.Count - 1] : null;
            bool blnQuestionLast = entLast != null && entLast.Questions != null;
            if (blnQuestionLast && entLast.Text != mstrQuestionSeen) { mstrQuestionSeen = entLast.Text; mdtQuestionSeen = DateTime.Now; }
            int intBefore = 0;
            foreach (cPending p in mlstPending) {
                if (p.Hwnd != apane.AbsorbedHwnd) continue;
                if (lstOut == alstShown) lstOut = new List<cHistoryEntry>(alstShown);
                cHistoryEntry ent = new cHistoryEntry(p.Held ? CNST_HELD_NOTE + p.Text : p.Text, false);
                if (blnQuestionLast && p.At < mdtQuestionSeen) lstOut.Insert(alstShown.Count - 1 + intBefore++, ent);
                else lstOut.Add(ent);
            }
            return lstOut;
        }

        // Hides or shows the Send area at the right of a conversation pane (remembered per place).
        private void ApplySendArea(bool ablnHide) {
            mblnSendHidden   = ablnHide;
            pnlRight.Visible = !ablnHide;
            splSend.Visible  = !ablnHide;
            btnSendArea.Text = ablnHide ? "Show Options" : "Hide Options";
            btnFold.Text     = ablnHide ? "<" : ">";
            mtipButtons.SetToolTip(btnFold, ablnHide ? "Show the options (Send, Popup, Copy, Clear ...)" : "Hide the options (Enter still sends)");
        }

        // The collapse strip at the right edge of every compose box (Story 6846, Tony: "I still
        // don't see a way to minimize the pane on the right"): > folds the Send area away, < brings
        // it back. Remembered: the dock's own box in agentdock.ini, a conversation pane per place.
        private readonly Button btnFold = new Button();

        private void BuildFoldStrip() {
            btnFold.Text      = ">";
            btnFold.Dock      = DockStyle.Right;
            btnFold.Width     = 16;
            btnFold.FlatStyle = FlatStyle.Flat;
            btnFold.FlatAppearance.BorderSize = 0;
            btnFold.Font      = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            btnFold.TextAlign = ContentAlignment.TopCenter;     // at the top, where the eye finds it
            btnFold.Padding   = new Padding(0, 4, 0, 0);
            btnFold.Margin    = new Padding(0);
            btnFold.TabStop   = false;
            btnFold.Click    += delegate { ToggleSendArea(); };
            this.Controls.Add(btnFold);              // docked first of the right-hand parts: the far edge
        }

        private void ToggleSendArea() {
            bool blnHide = !mblnSendHidden;
            string strProblem = null;
            if (IsCard) strProblem = cPaneThemes.SetHideSendArea(mfrmPane.AbsorbedHwnd, blnHide);
            else { try { cDockSettings.SaveComposeSendHidden(blnHide); } catch (Exception ex) { strProblem = ex.Message; } }
            ApplySendArea(blnHide);
            mactStatus((blnHide ? "Options hidden. Enter still sends. Click < at the right edge, or Show Options, to bring them back." : "Options shown.")
                + (strProblem == null ? "" : " Not remembered: " + strProblem));
            txtPrompt.Focus();
        }

        // Paints the box in a theme (Story 6845, Settings -> Compose Box Theme). Windows puts
        // every control back in its system colors.
        private void ApplyTheme(cComposeTheme aTheme) {
            mTheme = aTheme;
            bool blnSys = aTheme.IsSystem;
            this.BackColor        = blnSys ? SystemColors.Control : aTheme.Back;
            pnlLeft.BackColor     = this.BackColor;
            pnlRight.BackColor    = this.BackColor;
            pnlLabelRow.BackColor = this.BackColor;
            if (IsCard && mblnActiveCard) this.BackColor = CLR_ACTIVE_CARD;   // Story 7111: the frame of the card in use
            txtPrompt.BackColor   = blnSys ? SystemColors.Window : aTheme.InputBack;
            txtPrompt.ForeColor   = blnSys ? SystemColors.WindowText : aTheme.InputFore;
            txtPrompt.MenuTheme   = aTheme;   // Story 7074: the right-click menu in the same colors
            pnlInput.BackColor    = blnSys ? SystemColors.Window : aTheme.InputBack;   // Story 7075
            chpReply.ApplyTheme(aTheme);
            barFormat.ApplyTheme(aTheme);   // Story 7096
            togFormat.ApplyTheme(aTheme);
            txtPrompt.BorderStyle = blnSys ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
            lblTarget.ForeColor   = blnSys ? SystemColors.GrayText : aTheme.Caption;
            foreach (Button b in new Button[] { btnSend, btnAnswer, btnCopy, btnClear, btnKeys }) {
                if (blnSys) {
                    b.FlatStyle = FlatStyle.Standard;
                    b.BackColor = SystemColors.Control;
                    b.ForeColor = SystemColors.ControlText;
                    b.UseVisualStyleBackColor = true;
                } else {
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderColor = aTheme.Border;
                    b.FlatAppearance.MouseOverBackColor = Blend(aTheme.ButtonBack, aTheme.ButtonFore, 0.15);
                    b.FlatAppearance.MouseDownBackColor = Blend(aTheme.ButtonBack, aTheme.ButtonFore, 0.30);
                    b.BackColor = aTheme.ButtonBack;
                    b.ForeColor = aTheme.ButtonFore;
                }
            }
            if (blnSys) {
                chkFull.FlatStyle = FlatStyle.Standard;
                chkFull.BackColor = SystemColors.Control;
                chkFull.ForeColor = SystemColors.ControlText;
                chkFull.UseVisualStyleBackColor = true;
            } else {
                chkFull.FlatStyle = FlatStyle.Flat;
                chkFull.FlatAppearance.BorderColor = aTheme.Border;
                chkFull.FlatAppearance.CheckedBackColor   = Blend(aTheme.ButtonBack, aTheme.PromptEdge, 0.55);
                chkFull.FlatAppearance.MouseOverBackColor = Blend(aTheme.ButtonBack, aTheme.ButtonFore, 0.15);
                chkFull.BackColor = aTheme.ButtonBack;
                chkFull.ForeColor = aTheme.ButtonFore;
            }
            cboUpMode.FlatStyle = blnSys ? FlatStyle.Standard : FlatStyle.Flat;
            foreach (ListControl c in new ListControl[] { cboUpMode, cboTarget }) {
                c.BackColor = blnSys ? SystemColors.Window : aTheme.InputBack;
                c.ForeColor = blnSys ? SystemColors.WindowText : aTheme.InputFore;
            }
            cComposeTheme.ThemeScrollBars(cboTarget, aTheme);
            // A strip that stands out from the box, so it reads as a handle.
            btnFold.BackColor = blnSys ? SystemColors.ControlDark : aTheme.Border;
            btnFold.ForeColor = blnSys ? Color.White : aTheme.ButtonFore;
            btnFold.FlatAppearance.MouseOverBackColor = blnSys ? SystemColors.ControlDarkDark : Blend(aTheme.Border, aTheme.ButtonFore, 0.3);
            Color clrBar = blnSys ? SystemColors.ControlDark : aTheme.Border;
            splSend.BackColor   = clrBar;
            splPrompt.BackColor = clrBar;
            vwLive.ApplyTheme(aTheme, mStyle, mFont);
            if (IsCard) PaintHeader();
            cComposeTheme.ThemeScrollBars(txtPrompt, aTheme);
            this.Invalidate(true);
        }

        private static Color Blend(Color a, Color b, double adblB) {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * adblB), (int)(a.G + (b.G - a.G) * adblB), (int)(a.B + (b.B - a.B) * adblB));
        }

        public void FocusPrompt() {
            if (this.Visible) txtPrompt.Focus();
        }

        // One entry in the Send to list: the pane's number and title.
        private sealed class TargetItem {
            public readonly Form   Pane;
            public string Caption;     // set again in place when the pane's title changes (SyncTargetList)
            public TargetItem(Form afrm, int aintNumber) { Pane = afrm; Caption = CaptionFor(afrm, aintNumber); }
            public static string CaptionFor(Form afrm, int aintNumber) { return aintNumber + ". " + afrm.Text; }
            public override string ToString() { return Caption; }
        }

        // The Send to list without its white flash. A ListBox paints its whole background before it
        // draws the rows, so every redraw blinked the colored rows white for a moment. The rows
        // paint every pixel of their own (Target_DrawItem), so only the empty room under them is
        // painted here.
        private sealed class cTargetList : ListBox {
            private const int WM_ERASEBKGND = 0x0014;
            protected override void WndProc(ref Message m) {
                if (m.Msg == WM_ERASEBKGND && this.Items.Count > 0) {
                    int intBelow = (this.Items.Count - this.TopIndex) * this.ItemHeight;
                    if (intBelow < this.ClientSize.Height) {
                        using (Graphics g = Graphics.FromHdc(m.WParam))
                        using (SolidBrush br = new SolidBrush(this.BackColor))
                            g.FillRectangle(br, 0, intBelow, this.ClientSize.Width, this.ClientSize.Height - intBelow);
                    }
                    m.Result = (IntPtr)1;
                    return;
                }
                base.WndProc(ref m);
            }
        }

        // Popup Answer: the target pane's most recent answer, read from its agent's own record
        // (cAgentHistory.LastAnswerForPane), in fAnswerPopup.
        private void PopupAnswer() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null) {
                mactStatus("Pick a pane in Send to (or click inside one) first.");
                return;
            }
            string strAnswer;
            Cursor curOld = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try { strAnswer = cAgentHistory.LastAnswerForPane(pane.AbsorbedHwnd); }
            finally { Cursor.Current = curOld; }
            if (String.IsNullOrEmpty(strAnswer)) {
                MessageBox.Show(this.FindForm(), "No answer was found for " + pane.Text + ".\r\n\r\n"
                    + "The dock reads answers from Claude Code and GitHub Copilot CLI. The agent in this pane "
                    + "may not have answered yet, or keeps no record the dock can read.",
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Story 7075: not modal, so the box below keeps working while it is open.
            fAnswerPopup dlg = new fAnswerPopup(pane.Text, strAnswer);
            dlg.Resend = delegate(string s) { return SendFromPopup(pane, s); };
            dlg.ShowModeless(this.FindForm(), this);
        }

        // Every few ticks, and when the list opens, the panes' tab colors are read off the screen
        // (cPaneColors.SampleFromScreen), only while the dock is the window in front.
        private const int CNST_SAMPLE_EVERY_TICKS = 5;

        // The agent's state in the status bar (Story 6845, Tony: "showed 'thinking' or something
        // when I have asked a question and you have not yet responded, and idle or something
        // otherwise"). Every 2 ticks (0.8 s), for the pane in Send to. Raised with the words to
        // show and 1 working, 0 idle, -1 unknown (nothing shown).
        private const int CNST_STATE_EVERY_TICKS = 2;

        // A menu in the pane (Story 6847, Tony: "The switch commands, like resume and skills ...
        // do not pull up the options and such or allow selection, when typed in the compose box").
        // /resume, /skills, /model, a question with choices or a permission prompt waits for arrow
        // keys and Enter in the terminal, which the box cannot give and which is hidden in
        // Conversation Panes. Every few ticks the pane's screen is read. When a menu's footer
        // shows ("Esc to cancel" ...), the Keys window opens for it, and closes once the pick is
        // made. It takes the keyboard only when you were writing here or have just sent from
        // here. A dock pane with its terminal in view opens it only then too, since you may be
        // working in the terminal itself.
        private const int CNST_MENU_EVERY_TICKS = 3;
        private DateTime mdtSent = DateTime.MinValue;
        private bool mblnMenuSeen;
        private int  mintMenuSightings;

        private bool QuestionWaitingAtEnd() {
            List<cHistoryEntry> lst = mlstLiveRaw;
            if (lst == null || lst.Count == 0) return false;
            return lst[lst.Count - 1].Questions != null;
        }
        private IntPtr mhwndMenuPane = IntPtr.Zero;

        private void CheckMenu() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null || pane.IsDisposed || !this.Visible) { mblnMenuSeen = false; return; }
            if (pane.AbsorbedHwnd != mhwndMenuPane) { mhwndMenuPane = pane.AbsorbedHwnd; mblnMenuSeen = false; }
            Form frmDock = this.FindForm();
            if (frmDock == null || frmDock.WindowState == FormWindowState.Minimized) return;
            if (!cDockSettings.KeysAutoOpen || fPaneKeys.IsOpenFor(pane)) return;
            if (mblnCmdScreen && pane.AbsorbedHwnd == mhwndCmdScreen) return;   // the conversation view shows it and takes the keys
            if (QuestionKeysOn() && pane.AbsorbedHwnd == mhwndQuestionKeys) return;   // so does a question (Story 6875)
            bool blnShowing = fPaneKeys.MenuShowing(cConsoleInput.ReadScreen(pane.AbsorbedHwnd));
            // A question's list is a menu on screen too, and it shows before the record says the
            // agent is asking. So the Keys window waits for a second sighting, and never opens
            // while the newest message is a question with no answer (Story 6886: it still
            // popped up over a question).
            if (!blnShowing) { mintMenuSightings = 0; mblnMenuSeen = false; return; }
            if (mblnMenuSeen) return;
            if (++mintMenuSightings < 2) return;
            if (QuestionWaitingAtEnd()) return;
            mblnMenuSeen = true;
            // "Yours": the keyboard is (or was, before you switched away) in this box, or you sent from it just now.
            Control ctlActive = frmDock.ActiveControl;
            bool blnMine = this.ContainsFocus || (ctlActive != null && this.Contains(ctlActive))
                || (DateTime.Now - mdtSent).TotalSeconds < 30;
            if (!blnMine && !IsCard && !cDockSettings.ConversationPanes && !cDockSettings.SingleConversation) return;
            bool blnActivate = blnMine && frmDock.IsHandleCreated && Win32.GetForegroundWindow() == frmDock.Handle;
            OpenKeys(true, blnActivate);
        }

        // Opens the Keys window for the pane in Send to.
        private void OpenKeys(bool ablnAuto, bool ablnActivate) {
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null) {
                mactStatus("Pick a pane in Send to (or click inside one) first.");
                return;
            }
            fPaneKeys.Open(this.FindForm(), pane, ablnAuto, ablnActivate);
            mactStatus(ablnAuto
                ? pane.Text + " shows a menu. Pick from it in the Keys window: arrows, Enter, Esc."
                : "Keys you press in the Keys window go to " + pane.Text + ".");
        }
        public event Action<string, int> AgentStateChanged;
        private string mstrLastState;

        // The agent's record is read off the window's thread (Story 6848): a Copilot record could
        // take a tenth of a second or more, and the window thread must stay free.
        private volatile bool mblnStateReading;

        private void CheckAgentState() {
            if (mblnStateReading) return;
            fAgentAbsorbedTerminal pane = mfncTarget();
            List<uint> lstPids = pane == null ? null : PidsFor(pane.AbsorbedHwnd);
            if (lstPids == null || lstPids.Count == 0) { ShowAgentState(pane, -1); return; }
            mblnStateReading = true;
            List<uint> lstFor = new List<uint>(lstPids);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                int intRead;
                try { intRead = cAgentHistory.AgentState(lstFor); } catch (Exception) { intRead = -1; }
                try {
                    if (this.IsDisposed || !this.IsHandleCreated) { mblnStateReading = false; return; }
                    this.BeginInvoke(new MethodInvoker(delegate {
                        mblnStateReading = false;
                        if (mfncTarget() == pane) ShowAgentState(pane, intRead);
                    }));
                } catch (Exception) {
                    mblnStateReading = false;
                }
            });
        }

        private void ShowAgentState(fAgentAbsorbedTerminal pane, int intState) {
            // A question read off the screen is a question, whatever the record says (Story 6886).
            if (intState == 1 && pane != null && mhwndScreenQ == pane.AbsorbedHwnd) intState = cAgentHistory.CNST_ASKING;
            string strText = intState < 0 || pane == null ? ""
                : pane.Text + ": " + StateWords(intState);
            string strKey = intState + "|" + strText;
            // The conversation shows it too, at its bottom (Tony: "when you are 'thinking' I need
            // to know this, meaning you have not fully responded").
            vwLive.SetWorking(intState == 1);
            QuestionScreen(pane, intState == cAgentHistory.CNST_ASKING);
            // Story 7039: what each pane is doing, for Send; and once a pane is no longer asking,
            // what was held for it goes.
            if (pane != null) {
                mdicPaneState[pane.AbsorbedHwnd] = intState;
                if (intState >= 0 && intState != cAgentHistory.CNST_ASKING) SendHeld(pane);
            }
            if (strKey == mstrLastState) return;
            mstrLastState = strKey;
            if (AgentStateChanged != null) AgentStateChanged(strText, intState);
        }
        private int mintTicks;

        // The words for a state, in the status bar and on a conversation pane's header.
        public static string StateWords(int aintState) {
            if (aintState == cAgentHistory.CNST_ASKING) return "Waiting for your answer";
            return aintState == 1 ? "Thinking..." : "Idle";
        }

        public static Color StateColor(int aintState) {
            if (aintState == cAgentHistory.CNST_ASKING) return Color.FromArgb(150, 200, 255);
            return aintState == 1 ? Color.FromArgb(255, 214, 120) : Color.FromArgb(170, 225, 170);
        }

        // A question waiting for you (Story 6873, reworked in Story 6875). Tony: "The quesions are
        // coming up for a second, flashing, and then the ugly question shows ... It should not
        // show the ugly one at all and should show the pretty one." 6873 swapped the conversation
        // for the terminal's screen while a question waited, which hid the styled question. Now
        // the conversation stays, with the question drawn in its style, and the keys go to the
        // terminal from the box instead: while the box is empty, the arrows, Enter, Esc, Tab and
        // Space go to it, and the choice the terminal's cursor is on is read off its screen and
        // shown in the question. Words typed in the box and sent are the answer. The Keys window
        // stays shut for it. A note under the question says how to answer.
        private IntPtr mhwndQuestionKeys = IntPtr.Zero;   // the pane whose question takes the keys

        private bool QuestionKeysOn() {
            if (mhwndQuestionKeys == IntPtr.Zero || !mblnLive) return false;
            fAgentAbsorbedTerminal pane = mfncTarget();
            return pane != null && !pane.IsDisposed && pane.AbsorbedHwnd == mhwndQuestionKeys;
        }

        private void QuestionScreen(fAgentAbsorbedTerminal apane, bool ablnAsking) {
            if (apane == null || apane.IsDisposed) return;
            if (!ablnAsking) {
                if (mhwndQuestionKeys == apane.AbsorbedHwnd && mhwndScreenQ != apane.AbsorbedHwnd) {
                    mhwndQuestionKeys = IntPtr.Zero;
                    vwLive.SetAsking(null); mblnSubmitStep = false;
                    vwLive.SetQuestionCursor(null);
                }
                return;
            }
            if (!mblnLive) return;
            if (mhwndQuestionKeys != apane.AbsorbedHwnd) {
                mhwndQuestionKeys = apane.AbsorbedHwnd;
                mactStatus(apane.Text + " is asking you something. Pick with the arrows and Enter, or type your answer below.");
            }
            vwLive.SetAsking(mblnSubmitStep
                ? "Your answers are ready. Click here to submit them, or press Enter while the box below is empty."
                : "Pick with the arrows and Enter while the box below is empty, click a choice, or type your answer there and press Enter.");
            ReadQuestionCursor(apane);
        }

        // The line the terminal's cursor is on in the question's list ("> 2. Blue" and the like),
        // or null. Read on the window's thread, like the menu check.
        private void ReadQuestionCursor(fAgentAbsorbedTerminal apane) {
            if (apane == null || apane.IsDisposed) return;
            string[] astrLines = null;
            try { astrLines = cConsoleInput.ReadScreen(apane.AbsorbedHwnd); } catch (Exception) { }
            string strAt = null;
            List<string> lstTicks = new List<string>();
            if (astrLines != null) {
                for (int i = astrLines.Length - 1; i >= 0; i--) {
                    string t = (astrLines[i] ?? "").Trim().TrimStart('\u2503', '\u2502', '|').Trim();
                    if (strAt == null && t.Length > 1 && (t[0] == '\u276F' || t[0] == '>' || t[0] == '\u203A' || t[0] == '\u25B6')) strAt = t.Substring(1).Trim();
                    if (HasTick(t)) lstTicks.Add(t);
                }
            }
            // The last step of a question with several parts: the terminal asks you to submit
            // (Story 6886, Tony: "The terminal was waiting for me to submit answers").
            bool blnSubmit = false;
            if (astrLines != null)
                foreach (string s in astrLines)
                    if (s != null && (s.IndexOf("Submit answers", StringComparison.OrdinalIgnoreCase) >= 0
                                   || s.IndexOf("Ready to submit", StringComparison.OrdinalIgnoreCase) >= 0)) { blnSubmit = true; break; }
            if (blnSubmit != mblnSubmitStep) {
                mblnSubmitStep = blnSubmit;
                vwLive.SetAsking(blnSubmit
                    ? "Your answers are ready. Click here to submit them, or press Enter while the box below is empty."
                    : "Pick with the arrows and Enter while the box below is empty, click a choice, or type your answer there and press Enter.");
            }
            vwLive.SetQuestionCursor(strAt);
            vwLive.SetQuestionTicks(lstTicks.Count == 0 ? null : lstTicks.ToArray());
            vwLive.SetScreenChoices(vwLive.NeedsScreenChoices() ? ScreenChoices(astrLines) : null);
        }

        private bool mblnSubmitStep;

        // ------------------------------------------------------------ A question on a Claude screen
        // Claude Code sometimes never writes a question into its record (Story 6886, 2026-11-30:
        // the record held only the cancel, so the dock showed nothing and the Keys window opened).
        // So on a Claude pane the dock also reads a question off the screen: numbered choices
        // above Claude's "Enter to select ... Esc to cancel" line. It is shown only when the
        // record has no waiting question of its own. Copilot panes are left out on purpose: their
        // questions are read from Copilot's record, which works.
        private IntPtr mhwndScreenQ;
        private IntPtr mhwndClaudeKnown;
        private bool   mblnClaudeKnown;
        private DateTime mdtClaudeKnown;

        private bool PaneIsClaude(fAgentAbsorbedTerminal apane) {
            if (apane.AbsorbedHwnd == mhwndClaudeKnown && (DateTime.Now - mdtClaudeKnown).TotalSeconds < 30) return mblnClaudeKnown;
            List<uint> lst = PidsFor(apane.AbsorbedHwnd);
            bool bln = false;
            try { bln = lst != null && lst.Count > 0 && cAgentHistory.IsClaude(lst); } catch (Exception) { }
            mhwndClaudeKnown = apane.AbsorbedHwnd; mblnClaudeKnown = bln; mdtClaudeKnown = DateTime.Now;
            return bln;
        }

        private void CheckScreenQuestion() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (!mblnLive || pane == null || pane.IsDisposed || mblnCmdScreen || !PaneIsClaude(pane)) { EndScreenQuestion(); return; }
            string[] astrLines = null;
            try { astrLines = cConsoleInput.ReadScreen(pane.AbsorbedHwnd); } catch (Exception) { }
            cHistoryEntry ent = ScreenQuestion(astrLines);
            if (ent == null) { EndScreenQuestion(); return; }
            vwLive.SetScreenQuestion(QuestionWaitingAtEnd() ? null : ent);
            mhwndScreenQ = pane.AbsorbedHwnd;
            if (mhwndQuestionKeys != pane.AbsorbedHwnd) {
                mhwndQuestionKeys = pane.AbsorbedHwnd;
                mactStatus(pane.Text + " is asking you something. Pick with the arrows and Enter, click a choice, or type your answer below.");
            }
            vwLive.SetAsking(mblnSubmitStep
                ? "Your answers are ready. Click here to submit them, or press Enter while the box below is empty."
                : "Pick with the arrows and Enter while the box below is empty, click a choice, or type your answer there and press Enter.");
            ReadQuestionCursor(pane);
        }

        // The screen moved on: the screen's question goes. The record's state decides the rest.
        private void EndScreenQuestion() {
            if (mhwndScreenQ == IntPtr.Zero) return;
            mhwndScreenQ = IntPtr.Zero;
            vwLive.SetScreenQuestion(null);
        }

        // The question on screen: the line(s) above choice 1, the numbered choices with the
        // lines under each as its description, above a line holding both "Enter to select" and
        // "Esc to cancel". Null when the screen shows no such question.
        private static cHistoryEntry ScreenQuestion(string[] aastrLines) {
            if (aastrLines == null) return null;
            int intFoot = -1;
            for (int i = aastrLines.Length - 1; i >= 0; i--) {
                string s = aastrLines[i] ?? "";
                if (s.IndexOf("Enter to select", StringComparison.OrdinalIgnoreCase) >= 0
                    && s.IndexOf("Esc to cancel", StringComparison.OrdinalIgnoreCase) >= 0) { intFoot = i; break; }
            }
            if (intFoot < 0) return null;
            // Choice 1, nearest above the foot.
            int intFirst = -1;
            for (int i = intFoot - 1; i >= 0; i--) {
                System.Text.RegularExpressions.Match m = RX_SCREEN_CHOICE.Match(ScreenTrim(aastrLines[i]));
                if (m.Success && m.Groups[1].Value == "1") { intFirst = i; break; }
            }
            if (intFirst < 0) return null;
            cQuestionItem it = new cQuestionItem();
            cQuestionChoice last = null;
            int intNext = 1;
            for (int i = intFirst; i < intFoot; i++) {
                string t = ScreenTrim(aastrLines[i]);
                if (t.Length == 0 || IsRule(t)) continue;
                System.Text.RegularExpressions.Match m = RX_SCREEN_CHOICE.Match(t);
                if (m.Success && Int32.Parse(m.Groups[1].Value) == intNext) {
                    string strLabel = m.Groups[2].Value;
                    if (strLabel.StartsWith("[")) {          // a pick more than one list: "[ ] Apples"
                        int j = strLabel.IndexOf(']');
                        if (j > 0 && j < 4) { strLabel = strLabel.Substring(j + 1).Trim(); it.Multi = true; }
                    }
                    last = new cQuestionChoice(strLabel, null);
                    it.Choices.Add(last);
                    intNext++;
                } else if (last != null) {
                    last = new cQuestionChoice(last.Label, String.IsNullOrEmpty(last.Description) ? t : last.Description + " " + t);
                    it.Choices[it.Choices.Count - 1] = last;
                }
            }
            if (it.Choices.Count < 2) return null;
            // The question: the text lines just above choice 1, up to a blank line.
            List<string> lstQ = new List<string>();
            for (int i = intFirst - 1; i >= 0 && lstQ.Count < 4; i--) {
                string t = ScreenTrim(aastrLines[i]);
                if (t.Length == 0) { if (lstQ.Count > 0) break; continue; }
                if (IsRule(t) || t.IndexOfAny(new char[] { '\u2610', '\u2612', '\u2190', '\u2192' }) >= 0) break;   // the tabs line
                lstQ.Insert(0, t);
            }
            it.Text = lstQ.Count > 0 ? String.Join(" ", lstQ.ToArray()) : "(The question is in the terminal.)";
            List<cQuestionItem> lstItems = new List<cQuestionItem>();
            lstItems.Add(it);
            return cAgentHistory.QuestionEntry(lstItems);
        }

        private static string ScreenTrim(string astr) {
            return (astr ?? "").Trim().Trim('\u2503', '\u2502', '|').Trim();
        }

        private static bool IsRule(string at) {
            return at.Trim('\u2500', '\u2501', '\u2550', '-', '_', ' ').Length == 0;
        }

        // The note under the question clicked: at the Submit step, submits (Enter on Submit;
        // from Cancel, Up first).
        private void SubmitByClick() {
            // Story 7111: under a command's menu, the note closes it (Esc).
            if (mblnCmdScreen && mMenuNow != null) { PressMenuKey("\u001b"); return; }
            if (!mblnSubmitStep) return;
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null || pane.IsDisposed || !QuestionKeysOn() || pane.AbsorbedHwnd != mhwndQuestionKeys) return;
            string strCursor = vwLive.QuestionCursor ?? "";
            IntPtr hwnd = pane.AbsorbedHwnd;
            if (strCursor.IndexOf("Cancel", StringComparison.OrdinalIgnoreCase) >= 0)
                cConsoleInput.PressKeys(hwnd, cConsoleInput.KeyCode(Keys.Up));
            Timer t = new Timer();
            t.Interval = 90;
            t.Tick += delegate { t.Stop(); t.Dispose(); cConsoleInput.PressKeys(hwnd, "\r"); ReadCmdScreenSoon(150); };
            t.Start();
            mactStatus("Submitted your answers.");
        }

        // A choice clicked in the conversation (Story 6886): the keys that move the terminal's
        // cursor to it, then Enter (Space in a pick more than one list), sent one at a time.
        private void PickByClick(cQuestionItem ait, int aintIndex) {
            cMenuLog.Write("CLICK choice " + aintIndex + " (mark " + (ait == null ? "-" : ait.Mark) + ", cmdScreen " + mblnCmdScreen + ", menu " + (mMenuNow != null) + ")");
            // Story 7111: a command's menu, drawn as a question.
            if (mblnCmdScreen && mMenuNow != null && ait != null && ait.Mark == "/") {
                if (aintIndex >= 0 && aintIndex < mlstMenuRowOf.Count) PickMenuRow(mlstMenuRowOf[aintIndex]);
                return;
            }
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null || pane.IsDisposed || !QuestionKeysOn() || pane.AbsorbedHwnd != mhwndQuestionKeys) {
                mactStatus("That question is not waiting in the terminal now.");
                return;
            }
            if (txtPrompt.TextLength > 0) { mactStatus("Empty the box first, then click your choice."); return; }
            int intAt = -1;
            cQuestionChoice cur = cConversationView.CursorChoice(ait, vwLive.QuestionCursor);
            if (cur != null) intAt = ait.Choices.IndexOf(cur);
            List<string> lstKeys = new List<string>();
            if (intAt >= 0) {
                string strMove = cConsoleInput.KeyCode(aintIndex > intAt ? Keys.Down : Keys.Up);
                for (int n = Math.Abs(aintIndex - intAt); n > 0; n--) lstKeys.Add(strMove);
                lstKeys.Add(ait.Multi ? " " : "\r");
            } else if (String.IsNullOrEmpty(vwLive.QuestionCursor) && aintIndex < 9) {
                lstKeys.Add((aintIndex + 1).ToString());   // no cursor seen: its number picks it
            } else {
                mactStatus("The terminal is on another part of the question. Answer that part first, then click.");
                return;
            }
            vwLive.NotePick(ait, ait.Choices[aintIndex].Label);
            IntPtr hwnd = pane.AbsorbedHwnd;
            Timer t = new Timer();
            t.Interval = 70;
            t.Tick += delegate {
                if (lstKeys.Count == 0) { t.Stop(); t.Dispose(); ReadCmdScreenSoon(150); return; }
                string strProblem = cConsoleInput.PressKeys(hwnd, lstKeys[0]);
                lstKeys.RemoveAt(0);
                if (strProblem != null) { mactStatus("Not sent: " + strProblem); lstKeys.Clear(); }
            };
            t.Start();
            mactStatus("Picked " + ait.Choices[aintIndex].Label + ".");
        }

        // The numbered choices on the terminal's screen ("> 1. Yes", "  2. No"): the run of
        // numbered lines nearest the bottom, holding the cursor's line when there is one. Null
        // when there are fewer than two (Story 6886).
        private static readonly System.Text.RegularExpressions.Regex RX_SCREEN_CHOICE = new System.Text.RegularExpressions.Regex(
            @"^[\u276F>\u203A\u25B6]?\s*(\d{1,2})[.)]\s+(.+?)\s*$");

        private static List<string> ScreenChoices(string[] aastrLines) {
            if (aastrLines == null) return null;
            List<string> lstRun = null;
            int intExpect = 0;
            for (int i = aastrLines.Length - 1; i >= 0; i--) {
                string t = (aastrLines[i] ?? "").Trim().Trim('\u2503', '\u2502', '|').Trim();
                System.Text.RegularExpressions.Match m = RX_SCREEN_CHOICE.Match(t);
                if (m.Success) {
                    int n = Int32.Parse(m.Groups[1].Value);
                    if (lstRun == null || n != intExpect) { lstRun = new List<string>(); }
                    lstRun.Insert(0, m.Groups[2].Value);
                    intExpect = n - 1;
                    if (n == 1 && lstRun.Count >= 2) return lstRun;   // read up to choice 1: done
                } else if (lstRun != null && t.Length > 0) {
                    // A description line under a choice is fine. Anything else ends the run.
                    if (intExpect == 0 && lstRun.Count >= 2) return lstRun;
                }
            }
            return lstRun != null && lstRun.Count >= 2 && intExpect == 0 ? lstRun : null;
        }

        // A screen line that marks a choice as picked (Story 6886): a ticked box ("[x]", a check
        // mark, a filled circle) or the review's arrow ("-> Green").
        private static bool HasTick(string astrLine) {
            if (astrLine.IndexOf("[x]", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return astrLine.IndexOfAny(new char[] { '\u2713', '\u2714', '\u2611', '\u2612', '\u25C9', '\u2192' }) >= 0;
        }

        private void SampleTabColors() {
            Form frmDock = this.FindForm();
            if (frmDock == null || !frmDock.IsHandleCreated || Win32.GetForegroundWindow() != frmDock.Handle) return;
            bool blnChanged = false;
            foreach (Form f in mfncPanes()) {
                fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                if (abs != null && cPaneColors.SampleFromScreen(abs.AbsorbedHwnd)) blnChanged = true;
            }
            if (blnChanged) cboTarget.Invalidate();
        }

        // Draws a Send to entry on its pane's tab color, with black or white text, whichever
        // reads better. The chosen entry in the open list gets a frame instead of the usual blue,
        // so its color still shows. A pane whose color the dock does not know is drawn plainly.
        private Font mfntTargetBold;

        private void Target_DrawItem(object sender, DrawItemEventArgs e) {
            if (e.Index < 0 || e.Index >= cboTarget.Items.Count) { e.DrawBackground(); return; }
            TargetItem item = (TargetItem)cboTarget.Items[e.Index];
            fAgentAbsorbedTerminal abs = item.Pane as fAgentAbsorbedTerminal;
            Color clrBack = abs == null ? Color.Empty : cPaneColors.ColorOf(abs.AbsorbedHwnd);
            bool  blnSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color clrText;
            if (clrBack.IsEmpty) {
                e.DrawBackground();
                clrText = e.ForeColor;
            } else {
                using (SolidBrush br = new SolidBrush(clrBack)) e.Graphics.FillRectangle(br, e.Bounds);
                double dblLight = 0.299 * clrBack.R + 0.587 * clrBack.G + 0.114 * clrBack.B;
                clrText = dblLight > 150 ? Color.Black : Color.White;
            }
            // Story 7111: the pane the conversation is with stands out: a thick bar at its left, a
            // marker, bold, and a frame. The others are plain.
            Rectangle rcText = Rectangle.Inflate(e.Bounds, -3, 0);
            if (blnSelected) {
                Color clrMark = clrBack.IsEmpty ? clrText : clrText;
                using (SolidBrush br = new SolidBrush(clrMark)) e.Graphics.FillRectangle(br, e.Bounds.X, e.Bounds.Y, 5, e.Bounds.Height);
                Rectangle r = e.Bounds;
                r.Width -= 1; r.Height -= 1;
                using (Pen pen = new Pen(clrMark, 2)) e.Graphics.DrawRectangle(pen, r);
                rcText = new Rectangle(e.Bounds.X + 9, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height);
            }
            if (mfntTargetBold == null || mfntTargetBold.Size != cboTarget.Font.Size) mfntTargetBold = new Font(cboTarget.Font, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, (blnSelected ? CNST_TALK_MARK : "") + item.Caption, blnSelected ? mfntTargetBold : cboTarget.Font,
                rcText, clrText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // Story 7111, asked: "On the list, I should be able to right click and close a terminal on
        // the items in the list." A right-click on a pane offers Send here and Close pane. Close is
        // the dock's own (PaneCloseWanted), so it asks first and names the pane, as Agents -> Close
        // Active Pane does.
        public event Action<Form> PaneCloseWanted;
        private ContextMenuStrip mmnuTarget;
        private cComposeTheme    mmnuTargetTheme;
        private Form             mfrmMenuPane;

        private void Target_MouseUp(object sender, MouseEventArgs e) {
            if (e.Button != MouseButtons.Right) { txtPrompt.Focus(); return; }
            int intAt = cboTarget.IndexFromPoint(e.Location);
            if (intAt < 0 || intAt >= cboTarget.Items.Count) return;
            TargetItem item = (TargetItem)cboTarget.Items[intAt];
            mfrmMenuPane = item.Pane;
            if (mmnuTarget != null && mmnuTargetTheme != mTheme) { mmnuTarget.Dispose(); mmnuTarget = null; }
            if (mmnuTarget == null) {
                mmnuTargetTheme = mTheme;
                mmnuTarget = cFancyMenu.Create(mTheme);
                ToolStripMenuItem miSend = cFancyMenu.Item(mmnuTarget, "&Send here", cFancyMenu.GLYPH_REPLY, cFancyMenu.TINT_REPLY, null, true,
                    delegate {
                        if (mfrmMenuPane == null || mfrmMenuPane.IsDisposed) return;
                        mactSetTarget(mfrmMenuPane); FollowTarget(); txtPrompt.Focus();
                    });
                miSend.ToolTipText = "Send prompts to this pane.";
                ToolStripMenuItem miClose = cFancyMenu.Item(mmnuTarget, "&Close pane", cFancyMenu.GLYPH_HIDE, cFancyMenu.TINT_UNDO, null, true,
                    delegate {
                        if (mfrmMenuPane == null || mfrmMenuPane.IsDisposed) return;
                        if (PaneCloseWanted != null) PaneCloseWanted(mfrmMenuPane);
                        txtPrompt.Focus();
                    });
                miClose.ToolTipText = "Close this pane as Agents -> Close Active Pane does: a terminal the dock took in goes back to the desktop. The dock asks first.";
                // Asked: "We also need a terminate pane option on right click, which does not send back
                // to the desktop. It would be like clicking the x when not in conversation mode."
                ToolStripMenuItem miEnd = cFancyMenu.Item(mmnuTarget, "&Terminate pane", cFancyMenu.GLYPH_DELETE, cFancyMenu.TINT_DELETE, null, true,
                    delegate { TerminatePane(mfrmMenuPane); txtPrompt.Focus(); });
                miEnd.ToolTipText = "Close this pane and its terminal with it, as a conversation pane's X does. The agent session in it ends. The dock asks first.";
            }
            mmnuTarget.Show(cboTarget, e.Location);
        }

        // Terminate pane: the pane and its terminal close together (CloseWithTerminal), whoever
        // started the terminal, after asking. The same as a conversation pane's X (CloseCard).
        private void TerminatePane(Form afrm) {
            if (afrm == null || afrm.IsDisposed) return;
            int intAt = mfncPanes().IndexOf(afrm);
            string strName = (intAt >= 0 ? (intAt + 1) + ". " : "") + afrm.Text;
            DialogResult dr = MessageBox.Show(this.FindForm(),
                "Terminate pane: " + strName + "?\r\n\r\n"
                + "Its terminal closes too, and the agent session in it ends. This cannot be undone.",
                "Agent Dock", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (dr != DialogResult.Yes || afrm.IsDisposed) return;
            string strText = afrm.Text;
            fAgentAbsorbedTerminal abs = afrm as fAgentAbsorbedTerminal;
            if (abs != null) abs.CloseWithTerminal(); else afrm.Close();
            mactStatus("Closed " + strText + " and its terminal.");
        }

        // Keeps the Send to list in step with the panes and the current pane. Left alone while it
        // is being clicked, so it never changes under the mouse.
        private bool mblnSyncing;

        private void ShowTarget() {
            ShowTalking();
            if ((Control.MouseButtons & MouseButtons.Left) != 0 && cboTarget.ClientRectangle.Contains(cboTarget.PointToClient(Control.MousePosition))) return;
            mblnSyncing = true;
            try { SyncTargetList(); } finally { mblnSyncing = false; }
        }

        private readonly Label lblTalking = new Label();
        private static readonly string CNST_TALK_MARK = ((char)0x25B6).ToString() + "  ";

        // The bar over the conversation: which pane this conversation is, in its tab color.
        private void ShowTalking() {
            bool blnShow = !IsCard && mblnLive;
            fAgentAbsorbedTerminal pane = blnShow ? mfncTarget() : null;
            if (pane == null || pane.IsDisposed) { if (lblTalking.Visible) lblTalking.Visible = false; return; }
            int intAt = mfncPanes().IndexOf(pane);
            string strText = CNST_TALK_MARK + (intAt >= 0 ? (intAt + 1) + ". " : "") + pane.Text;
            Color clrBack = cPaneColors.ColorOf(pane.AbsorbedHwnd);
            if (clrBack.IsEmpty) clrBack = mTheme.IsSystem ? SystemColors.Highlight : mTheme.PromptEdge;
            double dblLight = 0.299 * clrBack.R + 0.587 * clrBack.G + 0.114 * clrBack.B;
            Color clrText = dblLight > 150 ? Color.Black : Color.White;
            if (lblTalking.Text != strText) lblTalking.Text = strText;
            if (lblTalking.BackColor != clrBack) lblTalking.BackColor = clrBack;
            if (lblTalking.ForeColor != clrText) lblTalking.ForeColor = clrText;
            if (!lblTalking.Visible) lblTalking.Visible = true;
        }

        // Only a new set or order of panes rebuilds the list. A title that changed (an agent animates
        // its title while it works, about once a second per pane) is redrawn in its own row: the
        // rebuild it used to cause, every 400 ms, made the whole list flicker (Tony, 2026-12-18:
        // "the entire thing flickers, maybe every two seconds").
        private void SyncTargetList() {
            List<Form> lstPanes = mfncPanes();
            bool blnSame = cboTarget.Items.Count == lstPanes.Count;
            for (int i = 0; blnSame && i < lstPanes.Count; i++)
                blnSame = ((TargetItem)cboTarget.Items[i]).Pane == lstPanes[i];
            if (blnSame) {
                for (int i = 0; i < lstPanes.Count; i++) {
                    TargetItem it = (TargetItem)cboTarget.Items[i];
                    string strCaption = TargetItem.CaptionFor(lstPanes[i], i + 1);
                    if (it.Caption == strCaption) continue;
                    it.Caption = strCaption;
                    if (cboTarget.IsHandleCreated) cboTarget.Invalidate(cboTarget.GetItemRectangle(i));
                }
            }
            if (!blnSame) {
                cboTarget.BeginUpdate();
                cboTarget.Items.Clear();
                for (int i = 0; i < lstPanes.Count; i++) cboTarget.Items.Add(new TargetItem(lstPanes[i], i + 1));
                cboTarget.EndUpdate();
            }
            Form current = mfncTarget();
            int intAt = -1;
            for (int i = 0; i < cboTarget.Items.Count; i++)
                if (((TargetItem)cboTarget.Items[i]).Pane == current) intAt = i;
            if (cboTarget.SelectedIndex != intAt) cboTarget.SelectedIndex = intAt;
        }

        private void Prompt_KeyDown(object sender, KeyEventArgs e) {
            if (mblnCmdScreen || mblnCmdWatch) {
                Keys k = e.KeyCode;
                if (k == Keys.Up || k == Keys.Down || k == Keys.Escape || k == Keys.Enter || k == Keys.Space || k == Keys.Tab)
                    cMenuLog.Write("KEY " + e.KeyData + " in the box (text " + txtPrompt.TextLength + " chars, menu " + (mMenuNow != null) + ", cmdScreen " + mblnCmdScreen + ")");
            }
            if (SlashKey(e)) return;
            if (CmdScreenKey(e)) return;
            // Story 7111 (asked: "When I escape in compose dialog, it should clear the compose dialog I
            // am typing into, then send escape"): Esc clears the box, then goes to the pane, whatever
            // the pane shows (a menu, a search, a working agent: there Esc stops it, as in the
            // terminal). What was typed goes into the box's own history first (the Up list of a pane
            // whose agent keeps no record), as a send does.
            if (e.KeyCode == Keys.Escape)
                cMenuLog.Write("ESC reached the box (text " + txtPrompt.TextLength + " chars, quote " + chpReply.HasQuote + ", mods " + e.Modifiers + ")");
            if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift) {
                fAgentAbsorbedTerminal paneEsc = mfncTarget();
                if (paneEsc != null && !paneEsc.IsDisposed) {
                    if (txtPrompt.TextLength > 0 && !txtPrompt.ReadOnly) {
                        string strTyped = txtPrompt.Markdown;
                        if (strTyped.Trim().Length > 0) Remember(strTyped);
                        txtPrompt.Clear();
                    }
                    bool blnWasBusy = PaneBusy(paneEsc.AbsorbedHwnd);
                    string strProblem = cConsoleInput.PressKeys(paneEsc.AbsorbedHwnd, "\u001b");
                    cMenuLog.Write("ESC from the box to [" + paneEsc.Text + "]: " + (strProblem ?? "ok"));
                    mactStatus(strProblem != null ? "Esc not sent: " + strProblem
                        : blnWasBusy ? "Interrupted " + paneEsc.Text + ". The agent stopped where it was." : "Sent Esc to " + paneEsc.Text + ".");
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    if (mblnCmdScreen) ReadCmdScreenSoon(200);
                    return;
                }
            }
            if (e.KeyCode == Keys.Enter && !e.Shift && !e.Control && !e.Alt) {
                e.SuppressKeyPress = true;
                Send();
                return;
            }
            // Story 7039: Ctrl+Enter types it into the pane now, even while a question waits: the
            // way to answer a question with choices in your own words.
            if (e.KeyCode == Keys.Enter && e.Control && !e.Shift && !e.Alt) {
                e.SuppressKeyPress = true;
                Send(true);
                return;
            }
            // A multi-line TextBox ignores Ctrl+A on its own.
            if (e.KeyCode == Keys.A && e.Control && !e.Shift && !e.Alt) {
                e.SuppressKeyPress = true;
                txtPrompt.SelectAll();
                return;
            }
            if (e.KeyCode == Keys.Up && !e.Shift && !e.Control && !e.Alt
                && txtPrompt.GetLineFromCharIndex(txtPrompt.SelectionStart) == 0) {
                if (StepHistory(-1)) e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Down && !e.Shift && !e.Control && !e.Alt && mintHistoryAt >= 0
                && txtPrompt.GetLineFromCharIndex(txtPrompt.SelectionStart)
                   == txtPrompt.GetLineFromCharIndex(txtPrompt.TextLength)) {
                if (StepHistory(+1)) e.SuppressKeyPress = true;
            }
        }

        // ------------------------------------------------------------ slash commands (Story 6851)
        // A "/" at the very start of the box shows the target pane's own command list, the one
        // the agent itself shows (Tony: "When I typed /skill, I should have seen this, and did
        // not"). While the box holds a one-line command, the agent's input line is kept the same
        // as the box: cleared (Ctrl+U) and the text typed in, never Enter. Its screen is then read
        // (cSlashScreen) and its rows shown over the box (fSlashList): its own commands, skills
        // and plugins, matched its own way, and once a command is complete, the arguments it
        // takes. Up / Down go to the agent, so the pick is the agent's. Tab or Enter put the picked
        // command in the box with a space after it, and the agent then shows what it takes. Enter
        // on a complete command sends, as always: Send clears the agent's input line first, so
        // nothing is typed twice. Escape closes the list. Clearing the box clears the line.
        // When the pane's screen cannot be read, the dock's own list (cSlashCommands) is used.
        private fSlashList mfrmSlash;
        private readonly Timer tmrSlashType = new Timer();   // waits for a pause in typing
        private readonly Timer tmrSlashRead = new Timer();   // waits for the agent to draw
        private bool   mblnSlashMirrored;                    // the agent's input line holds mstrSlashMirrored
        private IntPtr mhwndSlashMirror = IntPtr.Zero;
        private string mstrSlashMirrored;
        private int    mintSlashReadTries;
        private bool   mblnSlashLocal;                       // showing the dock's own list
        private bool   mblnSlashSuppressed;                  // Escape closed it: shut until the text changes
        private string mstrSlashClosedFor;
        private IntPtr mhwndSlashPane = IntPtr.Zero;         // for the dock's own list
        private bool   mblnSlashCopilot;
        private string mstrSlashCwd;

        private const string CNST_CLEAR_LINE = "\u0015";     // Ctrl+U: clears the agent's input line

        private void WireSlash() {
            tmrSlashType.Interval = 120;
            tmrSlashType.Tick += delegate { tmrSlashType.Stop(); MirrorSlash(); };
            tmrSlashRead.Interval = 220;
            tmrSlashRead.Tick += delegate { tmrSlashRead.Stop(); ReadSlash(); };
            txtPrompt.TextChanged    += delegate { if (txtPrompt.TextLength > 0) EndCmdScreen(); UpdateSlash(); };
            txtPrompt.PreviewKeyDown += delegate(object s, PreviewKeyDownEventArgs e) {
                // Tab and Escape reach KeyDown only while the list is open, or while a command's
                // screen takes the keys.
                if ((SlashOpen() || ((mblnCmdScreen || QuestionKeysOn()) && txtPrompt.TextLength == 0))
                    && (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Escape)) e.IsInputKey = true;
                // Story 7111: Esc always reaches KeyDown (it goes to the pane).
                if (e.KeyCode == Keys.Escape) e.IsInputKey = true;
            };
            tmrCmdRead.Tick += delegate {
                tmrCmdRead.Stop();
                fAgentAbsorbedTerminal pane = mfncTarget();
                if (mblnCmdScreen && pane != null && !pane.IsDisposed && pane.AbsorbedHwnd == mhwndCmdScreen) ShowCmdScreen(pane);
                else if (mblnCmdWatch) WatchCmd(pane);
                else if (QuestionKeysOn()) ReadQuestionCursor(pane);
            };
            txtPrompt.Leave      += delegate { HideSlash(); };
            this.VisibleChanged  += delegate { if (!this.Visible) HideSlash(); };
            this.Disposed        += delegate {
                tmrSlashType.Dispose(); tmrSlashRead.Dispose();
                if (mfrmSlash != null && !mfrmSlash.IsDisposed) mfrmSlash.Dispose();
            };
        }

        private bool SlashOpen() { return mfrmSlash != null && !mfrmSlash.IsDisposed && mfrmSlash.Visible; }

        private void HideSlash() { if (SlashOpen()) mfrmSlash.Hide(); }

        // A one-line command in the box: it starts with "/" and has no line break.
        private bool SlashText() {
            string s = txtPrompt.Text;
            return s.Length > 0 && s[0] == '/' && s.IndexOf('\n') < 0 && s.IndexOf('\r') < 0;
        }

        private void UpdateSlash() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            IntPtr hwnd = pane == null ? IntPtr.Zero : pane.AbsorbedHwnd;
            if (txtPrompt.ReadOnly || !SlashText() || hwnd == IntPtr.Zero) {
                tmrSlashType.Stop();
                HideSlash();
                ClearSlashMirror();
                mblnSlashSuppressed = false;
                return;
            }
            if (hwnd != mhwndSlashMirror) ClearSlashMirror();
            if (mblnSlashSuppressed && txtPrompt.Text != mstrSlashClosedFor) mblnSlashSuppressed = false;
            tmrSlashType.Stop();
            tmrSlashType.Start();
        }

        // Puts the box's text in the agent's input line, then reads what the agent shows.
        private void MirrorSlash() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null || pane.IsDisposed || !SlashText() || txtPrompt.ReadOnly) return;
            // Story 7111: never type into a pane whose screen holds a menu (it would search it).
            if (mblnCmdScreen && pane.AbsorbedHwnd == mhwndCmdScreen) { ShowLocalSlash(); return; }
            string strOpenCmd;
            if (!mblnSlashMirrored && OpenMenu(pane, out strOpenCmd) != null) { ShowLocalSlash(); return; }
            IntPtr hwnd = pane.AbsorbedHwnd;
            string s = txtPrompt.Text;
            if (!mblnSlashMirrored || hwnd != mhwndSlashMirror || s != mstrSlashMirrored) {
                string strProblem = cConsoleInput.PressKeys(hwnd, CNST_CLEAR_LINE);
                if (strProblem == null) strProblem = cConsoleInput.TypeText(hwnd, s);
                if (strProblem != null) { ShowLocalSlash(); return; }
                mblnSlashMirrored = true;
                mhwndSlashMirror  = hwnd;
                mstrSlashMirrored = s;
            }
            mintSlashReadTries = 0;
            tmrSlashRead.Stop();
            tmrSlashRead.Start();
        }

        // Clears the agent's input line when it holds a mirrored command.
        private void ClearSlashMirror() {
            if (mblnSlashMirrored && mhwndSlashMirror != IntPtr.Zero && Win32.IsWindow(mhwndSlashMirror))
                cConsoleInput.PressKeys(mhwndSlashMirror, CNST_CLEAR_LINE);
            mblnSlashMirrored = false;
            mstrSlashMirrored = null;
            mhwndSlashMirror  = IntPtr.Zero;
        }

        // Reads the agent's list off its screen and shows it. Tries again for a moment when the
        // agent has not drawn the new text yet.
        private void ReadSlash() {
            if (!mblnSlashMirrored || !SlashText()) return;
            string[] astrLines = null;
            try { astrLines = cConsoleInput.ReadScreen(mhwndSlashMirror); } catch (Exception) { }
            if (astrLines == null) { ShowLocalSlash(); return; }
            cSlashScreen scr = cSlashScreen.Parse(astrLines);
            string strTyped = mstrSlashMirrored ?? "";
            bool blnDrawn = scr.FoundInput && scr.Input.StartsWith(strTyped.TrimEnd(), StringComparison.Ordinal);
            if (!blnDrawn && mintSlashReadTries++ < 6) { tmrSlashRead.Start(); return; }
            if (!scr.FoundInput) { ShowLocalSlash(); return; }
            mblnSlashLocal = false;
            string strHint = scr.HintAfter(strTyped);
            if (mblnSlashSuppressed || (scr.Rows.Count == 0 && strHint.Length == 0)) { HideSlash(); return; }
            ShowSlash(scr.Rows, scr.Selected, scr.More, strHint);
        }

        private void ShowSlash(List<cSlashCommand> arows, int aintSelected, string astrMore, string astrHint) {
            if (mfrmSlash == null || mfrmSlash.IsDisposed) {
                mfrmSlash = new fSlashList();
                mfrmSlash.Picked += delegate(cSlashCommand c) { PickSlash(c); txtPrompt.Focus(); };
                Form frmHost = this.FindForm();
                if (frmHost != null) {
                    frmHost.Deactivate += delegate { HideSlash(); };
                    frmHost.Move       += delegate { HideSlash(); };
                    frmHost.Resize     += delegate { HideSlash(); };
                }
            }
            Rectangle rc = txtPrompt.RectangleToScreen(txtPrompt.ClientRectangle);
            mfrmSlash.ShowFor(arows, aintSelected, astrMore, astrHint, rc, txtPrompt.BackColor, txtPrompt.ForeColor, this.FindForm());
        }

        // The pane's screen cannot be read: the dock's own list, matched on the name typed.
        private void ShowLocalSlash() {
            mblnSlashLocal = true;
            if (mblnSlashSuppressed) { HideSlash(); return; }
            string s = txtPrompt.Text;
            int intEnd = 1;
            while (intEnd < s.Length && !Char.IsWhiteSpace(s[intEnd])) intEnd++;
            if (intEnd < s.Length) { HideSlash(); return; }       // past the name
            List<cSlashCommand> lst = cSlashCommands.Matching(SlashCommandsForTarget(), s.Substring(1, intEnd - 1));
            if (lst.Count == 0) { HideSlash(); return; }
            ShowSlash(lst, 0, "", "");
        }

        // The dock's own list for the pane the box sends to (fallback). Which agent and folder
        // are looked up once per pane.
        private List<cSlashCommand> SlashCommandsForTarget() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            IntPtr hwnd = pane == null ? IntPtr.Zero : pane.AbsorbedHwnd;
            if (hwnd != mhwndSlashPane) {
                mhwndSlashPane   = hwnd;
                mblnSlashCopilot = false;
                mstrSlashCwd     = null;
                if (hwnd != IntPtr.Zero) {
                    try {
                        List<uint> lstPids = cConsoleInput.ConsoleProcesses(hwnd);
                        mblnSlashCopilot = !cAgentHistory.IsClaude(lstPids) && cAgentHistory.HasSession(lstPids);
                        mstrSlashCwd     = cAgentHistory.ClaudeCwd(lstPids);
                    } catch (Exception) { }
                    if (mstrSlashCwd == null) mhwndSlashPane = IntPtr.Zero;
                }
            }
            return cSlashCommands.For(mblnSlashCopilot, mstrSlashCwd);
        }

        // Puts "/name " in the box in place of the command typed so far (anything after the
        // name stays), caret after the space. The mirror then shows the agent what it takes.
        private void PickSlash(cSlashCommand ac) {
            if (ac == null || !SlashText()) { HideSlash(); return; }
            string s = txtPrompt.Text;
            int intEnd = 1;
            while (intEnd < s.Length && !Char.IsWhiteSpace(s[intEnd])) intEnd++;
            string strRest = s.Substring(intEnd).TrimStart();
            string strName = ac.Name;
            if (strName.IndexOf(' ') > 0) {
                // A Copilot argument row ("model --session|-s"): it is the whole line, and of
                // the choices it offers ("a|b") the first is put in.
                string[] astrParts = strName.Split(' ');
                for (int i = 0; i < astrParts.Length; i++) {
                    int intBar = astrParts[i].IndexOf('|');
                    if (intBar > 0) astrParts[i] = astrParts[i].Substring(0, intBar);
                }
                strName = String.Join(" ", astrParts);
                strRest = "";
            }
            txtPrompt.Text = "/" + strName + " " + strRest;
            txtPrompt.SelectionStart  = strName.Length + 2;
            txtPrompt.SelectionLength = 0;
            mactStatus("/" + ac.Name + (ac.Description.Length > 0 ? ": " + Shorten(ac.Description, 160) : "")
                + ". Type anything it needs after it, then Enter.");
        }

        private static string Shorten(string s, int aintMax) {
            return s.Length <= aintMax ? s : s.Substring(0, aintMax - 3).TrimEnd() + "...";
        }

        // Keys for the open list. True when the key was used.
        private bool SlashKey(KeyEventArgs e) {
            if (!SlashOpen() || e.Control || e.Alt) return false;
            bool blnRows = mfrmSlash.RowCount > 0;
            switch (e.KeyCode) {
                case Keys.Up:
                case Keys.Down:
                case Keys.PageUp:
                case Keys.PageDown:
                    if (!blnRows) return false;
                    if (mblnSlashLocal) {
                        mfrmSlash.Step(e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.PageUp ? -9 : 9);
                    } else if (mblnSlashMirrored) {
                        cConsoleInput.PressKeys(mhwndSlashMirror, cConsoleInput.KeyCode(e.KeyCode));
                        mintSlashReadTries = 6;            // the text is there already: one read
                        tmrSlashRead.Stop();
                        tmrSlashRead.Start();
                    }
                    break;
                case Keys.Escape:
                    // Story 7111: Esc clears the box and goes to the pane (Prompt_KeyDown), the list too.
                    HideSlash();
                    return false;
                case Keys.Tab:
                    if (!blnRows) return false;
                    PickSlash(mfrmSlash.Selected);
                    break;
                case Keys.Enter: {
                    if (e.Shift) return false;
                    cSlashCommand c = mfrmSlash.Selected;
                    string s = txtPrompt.Text;
                    int intEnd = 1;
                    while (intEnd < s.Length && !Char.IsWhiteSpace(s[intEnd])) intEnd++;
                    string strTyped = s.Substring(1, intEnd - 1);
                    // Nothing picked, or the command is typed in full: send it, like any Enter.
                    if (!blnRows || c == null || String.Equals(strTyped, c.Name, StringComparison.OrdinalIgnoreCase)) {
                        HideSlash();
                        return false;
                    }
                    PickSlash(c);
                    break;
                }
                default: return false;
            }
            e.SuppressKeyPress = true;
            e.Handled = true;
            return true;
        }

        // Moves through earlier prompts. Leaving the newest end puts the unsent draft back.
        // The list being stepped through. Taken fresh on the first Up: the target pane's own
        // prompts from its agent (cAgentHistory), so prompts typed straight into the terminal are
        // there too, in the order they were sent. A pane whose agent keeps no record the dock can
        // read uses the prompts sent from this box.
        // What it holds follows the Up list beside Send to (Story 6828): your prompts (the
        // default), the whole conversation, or only the agent's answers.
        private List<cHistoryEntry> mlstBrowse = new List<cHistoryEntry>();

        private eUpMode UpMode() {
            if (IsCard) return eUpMode.Live;       // a conversation pane always shows the conversation
            return (eUpMode)Math.Max(0, cboUpMode.SelectedIndex);
        }

        private static string UpModeWords(eUpMode aeMode) {
            if (aeMode == eUpMode.Conversation) return "the whole conversation";
            if (aeMode == eUpMode.Answers) return "the agent's answers";
            if (aeMode == eUpMode.Live) return "your prompts (the conversation shows above)";
            return "your prompts";
        }

        private List<cHistoryEntry> HistoryForTarget() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            eUpMode eMode = UpMode();
            List<cHistoryEntry> lst = new List<cHistoryEntry>();
            // Run conversation shows the whole conversation already, so Up there brings back prompts.
            if (eMode == eUpMode.Prompts || eMode == eUpMode.Live) {
                List<string> lstAgent = pane == null ? null : cAgentHistory.ForPane(pane.AbsorbedHwnd, CNST_HISTORY_MAX);
                if (lstAgent == null || lstAgent.Count == 0) lstAgent = new List<string>(mlstHistory);
                foreach (string s in lstAgent) lst.Add(new cHistoryEntry(s, false));
                return lst;
            }
            List<cHistoryEntry> lstConv = pane == null ? null
                : cAgentHistory.ConversationForPane(pane.AbsorbedHwnd, CNST_CONVERSATION_MAX, eMode == eUpMode.Answers);
            if (lstConv == null || lstConv.Count == 0)
                mactStatus("No " + (eMode == eUpMode.Answers ? "answers" : "conversation")
                    + " found for this pane. The dock reads Claude Code and GitHub Copilot CLI.");
            return lstConv ?? lst;
        }

        private const int CNST_CONVERSATION_MAX = 200;

        // Copy: the selection, or the whole box when nothing is selected.
        // Story 7096, round two: the "A" shows or hides the formatting bar. In Run conversation the box grows by the
        // bar's height, so the text keeps its room (the conversation above keeps its bottom edge).
        private void ShowFormatBar(bool ablnOn) {
            if (ablnOn == mblnFormatOpen) return;
            mblnFormatOpen = ablnOn;
            int intH = barFormat.Height;
            pnlInput.SuspendLayout();
            barFormat.Visible = ablnOn;
            if (mblnLive) pnlInput.Height = Math.Max(CNST_LIVE_PROMPT_HEIGHT, pnlInput.Height + (ablnOn ? intH : -intH));
            pnlInput.ResumeLayout(true);
            togFormat.On = ablnOn;
            PlaceFormatToggle();
            txtPrompt.Focus();
        }

        // The "A" sits in the lower right corner, left of the text's scroll bar, and stays there whether the bar
        // is shown (it is then at the bar's right end) or not.
        private void PlaceFormatToggle() {
            int x = pnlInput.ClientSize.Width - togFormat.Width - SystemInformation.VerticalScrollBarWidth - 4;
            int y = pnlInput.ClientSize.Height - togFormat.Height - 3;
            togFormat.Location = new Point(Math.Max(0, x), Math.Max(0, y));
            barFormat.RightReserve = togFormat.Width + SystemInformation.VerticalScrollBarWidth + 8;
            togFormat.BringToFront();
        }

        // Story 7096: with its formatting, so it pastes formatted into Outlook, Teams, Gmail or Word.
        private void CopySelection() {
            if (txtPrompt.TextLength == 0) { mactStatus("Nothing to copy."); txtPrompt.Focus(); return; }
            bool blnSel = txtPrompt.SelectionLength > 0;
            string strCopied = txtPrompt.CopyRich(true);
            if (strCopied == null) mactStatus("Not copied: the clipboard is busy. Try again.");
            else mactStatus(blnSel ? "Copied the selection." : "Copied all of it (nothing was selected).");
            txtPrompt.Focus();
        }

        private Form mfrmBrowsePane;           // the pane mlstBrowse came from

        private bool StepHistory(int aintStep) {
            // Another pane picked while stepping: its own prompts, from the newest again.
            // What you were writing before you started stepping stays the draft.
            Form frmTarget = mfncTarget();
            bool blnSwitched = mintHistoryAt >= 0 && frmTarget != mfrmBrowsePane;
            if (blnSwitched) mintHistoryAt = -1;
            if (mintHistoryAt < 0) {
                mfrmBrowsePane = frmTarget;
                if (aintStep > 0) return false;
                mlstBrowse = HistoryForTarget();
            }
            if (mlstBrowse.Count == 0) return false;
            int intAt = mintHistoryAt < 0 ? mlstBrowse.Count : mintHistoryAt;
            intAt += aintStep;
            if (intAt < 0) return true;                       // already at the oldest
            if (intAt >= mlstBrowse.Count) {
                mintHistoryAt = -1;
                SetPrompt(mstrDraft);
                return true;
            }
            if (mintHistoryAt < 0 && !blnSwitched) mstrDraft = txtPrompt.Markdown;
            mintHistoryAt = intAt;
            cHistoryEntry entry = mlstBrowse[intAt];
            SetPrompt(entry.Text);
            // Up leaves the cursor at the top so the next Up steps again at once, Down at the end.
            if (aintStep < 0) {
                txtPrompt.SelectionStart = 0;
                txtPrompt.ScrollToCaret();
            }
            mactStatus((entry.IsAnswer ? "Agent's answer" : "Your prompt") + ", " + (intAt + 1) + " of " + mlstBrowse.Count + ".");
            return true;
        }

        // A Windows text box breaks lines only at CR LF. Prompts come back from the agent's record
        // with bare LF (or CR) line breaks, which the box would run together, so they become CR LF.
        // Story 7096: the box is a rich text box now; markdown comes back formatted when it can.
        private void SetPrompt(string astrText) {
            txtPrompt.SetMarkdown(astrText ?? "");
            txtPrompt.SelectionStart = txtPrompt.TextLength;
            txtPrompt.ScrollToCaret();
        }

        // Types the prompt into the target pane, then presses Enter there a moment later. The text
        // stays in the box when it cannot be sent.
        private void Send() { Send(false); }

        // ablnNow (Ctrl+Enter, Story 7039): type it in even while the pane waits on a question.
        private void Send(bool ablnNow) {
            if (mblnSending) return;
            string strText = txtPrompt.Markdown;   // Story 7096: the agent reads the marks
            if (strText.Trim().Length == 0) {
                if (chpReply.HasQuote) mactStatus("Type your reply under the quote first (or drop the quote with its X).");
                return;
            }
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null) {
                mactStatus("Pick a pane in Send to (or click inside one) first.");
                return;
            }
            IntPtr hwnd = pane.AbsorbedHwnd;
            // Story 7111: a menu open in the pane takes what is typed as its search. Show it instead.
            if (strText.TrimStart().StartsWith("/"))
                cMenuLog.Write("SEND " + strText.Trim() + " to [" + pane.Text + "] card=" + IsCard + " live=" + mblnLive
                    + " busyOrAsking=" + IsBusyOrAsking(pane) + " cmdScreen=" + mblnCmdScreen + " watch=" + mblnCmdWatch);
            if (!ablnNow && mblnLive && !IsBusyOrAsking(pane) && ShowOpenMenu(pane)) {
                cMenuLog.Write("SEND refused: a menu is open on the screen (" + mstrCmdSent + ")");
                tmrSlashType.Stop(); tmrSlashRead.Stop(); HideSlash();
                mactStatus(pane.Text + " has a " + mstrCmdSent + " menu open, shown above. Choose from it or click the note under it to close it, then send again.");
                return;
            }
            // A slash command was mirrored into the agent's input line (Story 6851): clear it, so
            // the command is not typed in twice. Any pane it was mirrored to is cleared.
            tmrSlashType.Stop();
            tmrSlashRead.Stop();
            HideSlash();
            ClearSlashMirror();
            // Story 7039 (Rex found it, Tony: "Ideally, it would have sent them as me speaking"): while
            // the pane waits on a question with fixed choices, its keyboard belongs to the question
            // form, and a message typed now is swallowed by it and never reaches the conversation.
            // So it is held, shown as waiting, and sent as a message the moment the question is
            // answered. A question that takes free text still gets what you type: that is the answer.
            // Story 7075: a reply goes to the agent with what it answers.
            if (!strText.TrimStart().StartsWith("/")) strText = WithReply(strText);
            if (!ablnNow && HoldsMessages(pane) && !strText.TrimStart().StartsWith("/")) {
                Remember(strText);
                txtPrompt.Clear();
                cPending held = new cPending();
                held.Hwnd = hwnd;
                held.Text = strText.TrimEnd('\r', '\n');
                held.Key  = PendingKey(held.Text);
                held.At   = DateTime.Now;
                held.Held = true;
                DropReply();
                mlstPending.Add(held);                       // kept whether or not the conversation is showing
                if (mblnLive && mfncTarget() == pane && mlstLiveRaw != null) { vwLive.SetEntries(Shown(mlstLiveRaw), true); vwLive.ScrollToBottom(); }
                mactStatus(pane.Text + " is waiting on its question. Your message waits and goes by itself once the question is answered. (To answer the question with your own words instead, type them and press Ctrl+Enter.)");
                return;
            }
            string strProblem = cConsoleInput.TypeText(hwnd, strText.TrimEnd('\r', '\n'));
            if (strProblem != null) {
                mactStatus("Not sent: " + strProblem);
                return;
            }
            DropReply();   // Story 7075: on its way, with the quote
            mblnSending = true;
            txtPrompt.ReadOnly = true;
            Timer t = new Timer();
            t.Interval = CNST_ENTER_DELAY_MS;
            t.Tick += delegate {
                t.Stop();
                t.Dispose();
                string strEnter = cConsoleInput.PressEnter(hwnd);
                mblnSending        = false;
                txtPrompt.ReadOnly = false;
                if (strEnter != null) {
                    mactStatus("The text was typed, but Enter did not reach the pane: " + strEnter);
                    return;
                }
                Remember(strText);
                txtPrompt.Clear();
                mdtSent = DateTime.Now;
                AddPending(pane, strText);
                if (mblnLive) vwLive.ScrollToBottom();   // what you just said, at the bottom (Story 6886)
                mactStatus("Sent to " + pane.Text + ".");
                if (strText.TrimStart().StartsWith("/")) cMenuLog.Write("ENTER pressed for " + strText.Trim() + " live=" + mblnLive);
                if (strText.TrimStart().StartsWith("/") && mblnLive) {
                    StartCmdScreen(pane, strText);
                    mactStatus(mblnCmdQueued
                        ? pane.Text + " is working. " + strText.Trim() + " waits in its queue, and its menu shows here when it opens."
                        : "Sent " + strText.Trim() + " to " + pane.Text + ".");
                }
            };
            t.Start();
        }

        // Resend from a popup (Story 6846): types the text into the pane and presses Enter there a
        // moment later, like Send, without touching what is in the box. Null when it went in.
        private string SendFromPopup(fAgentAbsorbedTerminal apane, string astrText) {
            if (apane == null || apane.IsDisposed) return "That pane has closed.";
            IntPtr hwnd = apane.AbsorbedHwnd;
            string strProblem = cConsoleInput.TypeText(hwnd, astrText.TrimEnd('\r', '\n'));
            if (strProblem != null) return strProblem;
            Timer t = new Timer();
            t.Interval = CNST_ENTER_DELAY_MS;
            t.Tick += delegate {
                t.Stop();
                t.Dispose();
                string strEnter = cConsoleInput.PressEnter(hwnd);
                mactStatus(strEnter == null ? "Resent to " + apane.Text + "."
                    : "The text was typed, but Enter did not reach the pane: " + strEnter);
                if (strEnter == null) AddPending(apane, astrText);
            };
            t.Start();
            Remember(astrText);
            return null;
        }

        private void Remember(string astrText) {
            mintHistoryAt = -1;
            mstrDraft     = "";
            if (mlstHistory.Count > 0 && mlstHistory[mlstHistory.Count - 1] == astrText) return;
            mlstHistory.Add(astrText);
            if (mlstHistory.Count > CNST_HISTORY_MAX) mlstHistory.RemoveAt(0);
        }

        // Raised after Clear Screen, so other boxes showing that pane empty their conversation too.
        public event Action<fAgentAbsorbedTerminal> ScreenCleared;

        // Another box cleared this pane: show only what comes after the clear.
        public void PaneCleared(fAgentAbsorbedTerminal apane) {
            if (mblnLive && mlstLiveRaw != null && mfncTarget() == apane) vwLive.SetEntries(Shown(mlstLiveRaw), true);
        }

        // Clear Screen: wipes the screen of the pane in Send to (cConsoleInput.ClearScreen).
        private void ClearScreen() {
            fAgentAbsorbedTerminal pane = mfncTarget();
            if (pane == null) {
                mactStatus("Pick a pane in Send to (or click inside one) first.");
                return;
            }
            string strProblem = cConsoleInput.ClearScreen(pane.AbsorbedHwnd);
            cMenuLog.Write("CLEAR SCREEN [" + pane.Text + "]: " + (strProblem ?? "ok"));
            // The conversation above the text empties too (Tony: "Clear screen is not clearing the
            // upper screen"): from now on it shows only what is said after this clear.
            List<cHistoryEntry> lstNow = mblnLive && mfrmLivePane == pane ? mlstLiveRaw : null;
            if (lstNow == null) {
                try { lstNow = cAgentHistory.ConversationForPane(pane.AbsorbedHwnd, CNST_CONVERSATION_MAX, false); }
                catch (Exception) { lstNow = null; }
            }
            cClearMarks.Set(pane.AbsorbedHwnd, lstNow);
            if (mblnLive && mlstLiveRaw != null) vwLive.SetEntries(Shown(mlstLiveRaw), true);
            if (ScreenCleared != null) ScreenCleared(pane);
            mactStatus(strProblem == null
                ? "Cleared the screen of " + pane.Text + ". The agent keeps its conversation. Its prompt line comes back when you type or it next writes."
                : "Not cleared: " + strProblem);
            txtPrompt.Focus();
        }

        // ------------------------------------------------------------ conversation pane

        // The header of a conversation pane: its number and name on its tab's color, and what its
        // agent is doing at the right. Right-click it (or use the Theme button) for the pane's look.
        private readonly Panel  pnlHeader  = new Panel();
        private readonly Label  lblHeader  = new Label();
        private readonly Label  lblState   = new Label();
        private readonly Button btnTheme   = new Button();
        private int    mintCardState = -1;

        // Raised when a conversation pane's Theme button or header is right-clicked, with where the
        // menu goes. The dock builds the menu (the same one as Settings -> Pane Theme).
        public event Action<cComposeBox, Control, Point> ThemeMenuWanted;

        // The pane's place in the order, for the header ("2. Pane title").
        public int Number { get { return mintNumber; } set { mintNumber = value; PaintHeader(); } }
        private int mintNumber;

        private TableLayoutPanel mtblButtons;
        private const int CNST_CARD_SEND_WIDTH = 92;

        private void BuildCard() {
            this.Dock    = DockStyle.Fill;
            this.Height  = 200;
            this.Padding = new Padding(3);
            pnlLabelRow.Visible = false;
            cboTarget.Visible   = false;
            chkFull.Visible     = false;
            splSend.SplitterMoved -= SendWidthMoved;
            // A slim column of small buttons, one above the other (Tony: "with conversation panes,
            // it takes up too much space"). The > strip at the far right folds even that away.
            mtblButtons.Visible = false;
            mpnlFull.Visible    = false;
            // Every size here comes from the text (Tony: "On a smaller laptop, the text of the side
            // button are cut off"): the dock follows Windows' display scaling, so at 125% or 150%
            // the letters grow, and sizes fixed in pixels cut them off.
            Font fntButton = new Font("Segoe UI", 8.25F);
            btnAnswer.Text = "Popup";
            btnClear.Text  = "Clear";
            Button[] aButtons = new Button[] { btnSend, btnAnswer, btnCopy, btnClear, btnKeys };
            int intRow = fntButton.Height + 12;
            int intWide = 0;
            foreach (Button b in aButtons) intWide = Math.Max(intWide, TextRenderer.MeasureText(b.Text, fntButton).Width);
            TableLayoutPanel tblCard = new TableLayoutPanel();
            tblCard.Dock        = DockStyle.Top;
            tblCard.ColumnCount = 1;
            tblCard.RowCount    = aButtons.Length;
            tblCard.Height      = aButtons.Length * (intRow + 2);
            tblCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < aButtons.Length; i++) {
                tblCard.RowStyles.Add(new RowStyle(SizeType.Absolute, intRow + 2));
                aButtons[i].Parent = null;
                aButtons[i].Dock   = DockStyle.Fill;
                aButtons[i].Margin = new Padding(0, 0, 0, 2);
                aButtons[i].Font   = fntButton;
                tblCard.Controls.Add(aButtons[i], 0, i);
            }
            mtipButtons.SetToolTip(btnAnswer, "The latest answer in a window you can edit, copy and resend.");
            pnlRight.Controls.Add(tblCard);
            // A gap under the header, so the first button is not pressed against it (Tony: "the
            // button on the right look slightly cut off at the top").
            pnlRight.Padding = new Padding(4, 5, 2, 0);
            pnlRight.Width   = Math.Max(CNST_CARD_SEND_WIDTH, intWide + 30);
            splSend.Width    = 3;

            lblHeader.Font      = new Font("Segoe UI", 9F, FontStyle.Bold);
            lblState.Font       = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            pnlHeader.Dock    = DockStyle.Top;
            pnlHeader.Height  = Math.Max(lblHeader.Font.Height, lblState.Font.Height) + 12;
            pnlHeader.Padding = new Padding(6, 0, 2, 0);
            lblHeader.Dock      = DockStyle.Fill;
            lblHeader.TextAlign = ContentAlignment.MiddleLeft;
            lblHeader.AutoEllipsis = true;
            lblState.Dock       = DockStyle.Right;
            lblState.AutoSize   = false;
            lblState.Width      = TextRenderer.MeasureText("Thinking...", lblState.Font).Width + 16;
            lblState.TextAlign  = ContentAlignment.MiddleCenter;
            HeaderButton(btnTheme, "Theme", 0, "This pane's own colors, bubbles and fonts, or the global look.");
            btnTheme.Click += delegate {
                if (ThemeMenuWanted != null) ThemeMenuWanted(this, btnTheme, new Point(0, btnTheme.Height));
            };
            MouseEventHandler rightClick = delegate(object o, MouseEventArgs e) {
                if (e.Button == MouseButtons.Right && ThemeMenuWanted != null) ThemeMenuWanted(this, (Control)o, e.Location);
            };
            lblHeader.MouseUp += rightClick;
            pnlHeader.MouseUp += rightClick;

            // Use Global (Tony: "always get back to global themes on a pane at the click of a
            // button"): this pane's place follows the global look again.
            HeaderButton(btnGlobal, "Use Global", 76, "Drop this pane's own look: it follows the global theme, bubbles and font again.");
            btnGlobal.Click += delegate {
                string strProblem = cPaneThemes.Clear(mfrmPane.AbsorbedHwnd);
                mactStatus(mfrmPane.Text + " follows the global look again." + (strProblem == null ? "" : " Not remembered: " + strProblem));
            };
            // Hide Send / Show Send (Tony: "remembered options to hide the pane to the right for
            // each terminal"). Enter still sends with the Send area hidden.
            HeaderButton(btnSendArea, "Hide Options", 86, "Hide or show the options at the right of this pane (Send, Popup, Copy, Clear). Enter still sends. Remembered for this pane's place.");
            btnSendArea.Click += delegate { ToggleSendArea(); };
            // Close (Story 6850, Tony: "There should be an easy way to close a pane and the
            // terminal that goes with it, from the conversation mode"): the pane and its terminal
            // both go, the agent session ends. Asks first, naming the pane.
            HeaderButton(btnCloseCard, "Close", 0, "Close this pane and its terminal. The agent session in it ends.");
            btnCloseCard.Click += delegate { CloseCard(); };

            pnlHeader.Resize += delegate { FitHeader(); };
            pnlHeader.Controls.Add(lblHeader);
            pnlHeader.Controls.Add(btnTheme);
            pnlHeader.Controls.Add(btnGlobal);
            pnlHeader.Controls.Add(btnSendArea);
            pnlHeader.Controls.Add(lblState);
            pnlHeader.Controls.Add(btnCloseCard);   // outermost: at the far right, always shown
            this.Controls.Add(pnlHeader);           // docked last of all: across the top

            // Writing in a conversation pane makes its pane the dock's current one, so the Agents
            // menu (Close Active Pane, Unparent Active Pane) acts on it.
            txtPrompt.Enter += delegate { mactSetTarget(mfrmPane); };
            AgentStateChanged += delegate(string astrText, int aintState) { mintCardState = aintState; PaintHeader(); };
            PaintHeader();
        }

        private readonly Button btnGlobal   = new Button();
        private readonly Button btnSendArea = new Button();
        private readonly Button btnCloseCard = new Button();

        private void CloseCard() {
            if (mfrmPane == null || mfrmPane.IsDisposed) return;
            string strName = (mintNumber > 0 ? mintNumber + ". " : "") + mfrmPane.Text;
            DialogResult dr = MessageBox.Show(this.FindForm(),
                "Close pane: " + strName + "?\r\n\r\n"
                + "Its terminal closes too, and the agent session in it ends. This cannot be undone.",
                "Agent Dock", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (dr != DialogResult.Yes) return;
            string strText = mfrmPane.Text;
            mfrmPane.CloseWithTerminal();
            mactStatus("Closed " + strText + " and its terminal.");
        }

        // A flat header button as wide as its longest text needs (aintWidth is ignored, kept so the
        // calls read as before). "Hide Options" is measured with "Show Options", its other face.
        private void HeaderButton(Button ab, string astrText, int aintWidth, string astrTip) {
            ab.Text      = astrText;
            ab.Dock      = DockStyle.Right;
            ab.FlatStyle = FlatStyle.Flat;
            ab.FlatAppearance.BorderSize = 0;
            ab.Font      = new Font("Segoe UI", 8.25F);
            int w = TextRenderer.MeasureText(astrText, ab.Font).Width;
            if (astrText == "Hide Options") w = Math.Max(w, TextRenderer.MeasureText("Show Options", ab.Font).Width);
            ab.Width     = w + 16;
            mtipButtons.SetToolTip(ab, astrTip);
        }

        // A narrow pane drops header buttons, least needed first, so the title keeps some room and
        // Idle / Thinking always shows (Tony: "the idle button does not show at all"). What they
        // do stays one click away: right-click the header, or the > strip at the right edge.
        private bool mblnGlobalWanted;
        private const int CNST_TITLE_MIN = 70;

        private void FitHeader() {
            if (!IsCard) return;
            int intRoom = pnlHeader.ClientSize.Width - pnlHeader.Padding.Horizontal - CNST_TITLE_MIN
                        - (lblState.Visible ? lblState.Width : 0) - btnCloseCard.Width;
            Button[] aByNeed = new Button[] { btnTheme, btnGlobal, btnSendArea };   // most needed first
            foreach (Button b in aByNeed) {
                bool blnWanted = b != btnGlobal || mblnGlobalWanted;
                bool blnShow = blnWanted && intRoom >= b.Width;
                if (blnShow) intRoom -= b.Width;
                if (b.Visible != blnShow) b.Visible = blnShow;
            }
        }

        private void PaintHeader() {
            if (!IsCard) return;
            Color clrTab = cPaneColors.ColorOf(mfrmPane.AbsorbedHwnd);
            Color clrBack = clrTab.IsEmpty ? (mTheme.IsSystem ? SystemColors.ControlDark : mTheme.Border) : clrTab;
            double dblLight = 0.299 * clrBack.R + 0.587 * clrBack.G + 0.114 * clrBack.B;
            Color clrText = dblLight > 150 ? Color.Black : Color.White;
            pnlHeader.BackColor = clrBack;
            lblHeader.ForeColor = clrText;
            foreach (Button b in new Button[] { btnTheme, btnGlobal, btnSendArea, btnCloseCard }) {
                b.BackColor = clrBack;
                b.ForeColor = clrText;
                b.FlatAppearance.MouseOverBackColor = Blend(clrBack, clrText, 0.2);
            }
            // Use Global only shows while the pane has a look of its own.
            mblnGlobalWanted = !cPaneThemes.FollowsGlobal(mfrmPane.AbsorbedHwnd);
            string strTitle = (mblnActiveCard ? CNST_ACTIVE_MARK : "") + (mintNumber > 0 ? mintNumber + ". " : "") + (mfrmPane.IsDisposed ? "" : mfrmPane.Text);
            if (lblHeader.Text != strTitle) lblHeader.Text = strTitle;
            lblState.Visible   = mintCardState >= 0;
            lblState.Text      = StateWords(mintCardState);
            lblState.BackColor = StateColor(mintCardState);
            lblState.ForeColor = Color.Black;
            FitHeader();
        }

        // Story 7111 (asked: "It is unclear on which terminal is selected now. I see a list of three
        // and don't know the context."): the conversation pane you are working in wears a bright
        // frame and a marker before its name. The grid sets it (cConversationGrid.SetActive).
        private static readonly Color CLR_ACTIVE_CARD = Color.FromArgb(245, 158, 11);
        private static readonly string CNST_ACTIVE_MARK = ((char)0x25B6).ToString() + " ";
        private bool mblnActiveCard;

        public bool ActiveCard {
            get { return mblnActiveCard; }
            set {
                if (value == mblnActiveCard || !IsCard) return;
                mblnActiveCard = value;
                this.BackColor = value ? CLR_ACTIVE_CARD : (mTheme.IsSystem ? SystemColors.Control : mTheme.Back);
                PaintHeader();
            }
        }

        // Called by the dock about once a second: the pane's title and tab color may have changed.
        public void RefreshHeader() {
            if (IsCard) PaintHeader();
        }

        // Puts the keyboard in this pane's text box.
        public void FocusText() { txtPrompt.Focus(); }

        // What is typed here and not yet sent (Story 6913): the dock keeps it across an update.
        // Setting it never overwrites text already in the box.
        public string Draft {
            get { return txtPrompt.Markdown; }   // Story 7096: with its formatting, as markdown
            set {
                if (String.IsNullOrEmpty(value) || txtPrompt.TextLength > 0) return;
                txtPrompt.SetMarkdown(value);
                txtPrompt.SelectionStart = txtPrompt.TextLength;
            }
        }

        // The terminal of the pane this box belongs to (a conversation pane), else zero.
        public IntPtr OwnPaneHwnd {
            get { return mfrmPane == null || mfrmPane.IsDisposed ? IntPtr.Zero : mfrmPane.AbsorbedHwnd; }
        }

        protected override void Dispose(bool ablnDisposing) {
            if (ablnDisposing) {
                cPaneThemes.Changed -= new Action(RefreshTheme);
                tmrTarget.Dispose(); tmrLive.Dispose(); mtipButtons.Dispose();
            }
            base.Dispose(ablnDisposing);
        }
    }
}

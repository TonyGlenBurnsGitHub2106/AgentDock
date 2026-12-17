using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using AgentDockShared;

namespace AgentDockStandalone {

    public partial class fAgentDockMain : Form {

        private const string CNST_WT_CLASS    = "CASCADIA_HOSTING_WINDOW_CLASS";
        private const int    CNST_TIMEOUT_SEC = 15;

        private readonly int    mintInitialSpawn;
        private readonly bool   mblnInitialAbsorb;
        private readonly string mstrBatPath;
        private readonly string mstrCwd;
        private int             mintNextPaneNumber = 1;

        // Set by "Close Dock & Terminate All" so OnFormClosing kills absorbed
        // terminals instead of releasing them.
        private bool mblnTerminateOnClose;

        // Low-level mouse hook -- keeps a strong ref on the delegate so the GC
        // can't collect it while Windows still holds the function pointer.
        private Win32.LowLevelMouseProc mMouseHookProc;
        private IntPtr mMouseHookId = IntPtr.Zero;

        // Pane order, custom tiling, maximize, reorder dialog and the Ctrl+Shift chords
        // (Story 5616).
        private readonly cPaneArranger mPanes;

        // "Become admin": a pane asks, the dock reopens its conversation as an admin pane.
        private cAdminSwap mAdminSwap;

        // The window's icon (Story 6817): AgentDock.ico, the Agent Dock robot,
        // embedded in the exe as a resource and read from there. Reading it back out of the exe
        // file (Icon.ExtractAssociatedIcon) showed the standard icon on the work machine -- it
        // fails on some paths, such as a network share -- so that is only the fallback.
        private const string CNST_ICON_RESOURCE = "AgentDockStandalone.AgentDock.ico";

        private void LoadDockIcon() {
            try {
                using (Stream s = typeof(fAgentDockMain).Assembly.GetManifestResourceStream(CNST_ICON_RESOURCE)) {
                    if (s != null) { this.Icon = new Icon(s); return; }
                }
            } catch { }
            try { this.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        }

        public fAgentDockMain(int aintInitialSpawn, bool ablnInitialAbsorb,
                              string astrBatPath, string astrCwd) {
            InitializeComponent();
            LoadDockIcon();
            AddCloseActivePaneMenuItem();
            AddSettingsMenu();
            mintInitialSpawn   = aintInitialSpawn;
            mblnInitialAbsorb  = ablnInitialAbsorb;
            mstrBatPath        = astrBatPath;
            mstrCwd            = astrCwd;
            mPanes = new cPaneArranger(this, this.mnuWindow,
                                       delegate(string s) { this.tslStatus.Text = s; });
            // Pane looks are kept by place (Story 6846): pane 1 always opens in pane 1's look.
            cPaneThemes.PlaceOf = PlaceOfTerminal;
            AddComposeBox();
        }

        // ---------------------------------------------------------------- compose box

        // Story 6826: the compose box across the bottom, above the status bar. Built always, shown
        // only when Settings turns it on (config\agentdock.ini ShowComposeBox, default false).
        private cComposeBox mCompose;

        private void AddComposeBox() {
            mCompose = new cComposeBox(ComposeTarget,
                delegate { return mPanes == null ? new List<Form>() : mPanes.OrderedPanes(); },
                delegate(Form f) { if (mPanes != null) mPanes.SetCurrentPane(f); },
                delegate(string s) { this.tslStatus.Text = s; });
            mCompose.Height = cDockSettings.ComposeBoxHeight;
            this.Controls.Add(mCompose);
            // Run conversation grows the box (Story 6845): the panes make room.
            mCompose.SizeChanged += delegate { if (mPanes != null && mCompose.Visible && !mCompose.IsFullScreen) mPanes.ReTile(); };
            mCompose.FullScreenChanged += new Action<bool>(SetComposeFullScreen);
            mCompose.PaneCloseWanted   += new Action<Form>(ClosePane);       // Story 7111: right-click in Send to

            // The agent's state, at the right of the status bar (Story 6845): amber while the
            // pane in Send to is working, green when it is waiting for you.
            this.tslStatus.Spring    = true;
            this.tslStatus.TextAlign = ContentAlignment.MiddleLeft;
            mtslAgentState = new ToolStripStatusLabel();
            mtslAgentState.Visible     = false;
            mtslAgentState.Padding     = new Padding(8, 0, 8, 0);
            mtslAgentState.Font        = new Font(this.ssStatus.Font, FontStyle.Bold);
            mtslAgentState.ToolTipText = "What the agent in the Send to pane is doing: Thinking (working on your prompt) or Idle (waiting for you).";
            this.ssStatus.Items.Add(mtslAgentState);
            mCompose.AgentStateChanged += delegate(string astrText, int aintState) {
                mtslAgentState.Visible = aintState >= 0;
                mtslAgentState.Text    = astrText;
                mtslAgentState.BackColor = cComposeBox.StateColor(aintState);
                mtslAgentState.ForeColor = Color.Black;
            };

            // The bar between the panes and the compose box: drag it up for a taller box and
            // smaller panes, down for the other way. The height is remembered (ComposeBoxHeight).
            msplCompose = new Splitter();
            msplCompose.Dock      = DockStyle.Bottom;
            msplCompose.Height    = 6;
            msplCompose.MinSize   = cDockSettings.CNST_COMPOSE_MIN_HEIGHT;
            msplCompose.MinExtra  = 120;            // always leave the panes this much
            msplCompose.BackColor = SystemColors.ControlDark;
            msplCompose.Cursor    = Cursors.HSplit;
            msplCompose.SplitterMoved += delegate {
                if (mPanes != null) mPanes.ReTile();
                try { cDockSettings.SaveComposeBoxHeight(mCompose.Height); } catch { /* not remembered, no harm */ }
            };
            this.Controls.Add(msplCompose);
            mCompose.VisibleChanged += delegate { msplCompose.Visible = mCompose.Visible && !mCompose.IsFullScreen; };

            // Docking runs from the back of the z-order to the front: the menu and status bar stay
            // outermost, then the compose box, its bar, and the pane area fills what is left.
            // Conversation panes (Story 6846): fills the pane area in place of the terminals.
            mGrid = new cConversationGrid(mPanes,
                delegate(string s) { this.tslStatus.Text = s; },
                delegate(cComposeBox card, Control ctl, Point pt) {
                    ContextMenuStrip cms = new ContextMenuStrip();
                    FillPaneThemeMenu(cms.Items, card.Pane);
                    cms.Closed += delegate { this.BeginInvoke(new MethodInvoker(cms.Dispose)); };
                    cms.Show(ctl, pt);
                });
            this.Controls.Add(mGrid);

            KeepComposeOrder();   // Story 7017: also checked on every layout from here on
            mCompose.SetShown(cDockSettings.ShowComposeBox);
            msplCompose.Visible = mCompose.Visible;
        }

        // Story 7017 (Tony: "I used to be able to grab the upper border with the mouse and size it.
        // It no longer works."): his running dock had the bar BELOW the compose box, between it
        // and the status bar, so dragging it moved nothing. Docking follows the order of
        // this.Controls, and something at run time (not found: a fresh dock is right, and every
        // mode switch tried kept it right) had put the bar behind the box. So every layout checks
        // the order and puts it back: the pane area, then the bar, then the box.
        private bool mblnFixingOrder;

        protected override void OnLayout(LayoutEventArgs levent) {
            if (!mblnFixingOrder) KeepComposeOrder();
            base.OnLayout(levent);
        }

        private void KeepComposeOrder() {
            if (mCompose == null || msplCompose == null || mGrid == null) return;
            MdiClient mdi = null;
            foreach (Control c in this.Controls) { if (c is MdiClient) mdi = (MdiClient)c; }
            if (mdi == null) return;
            // Front to back: the grid, the pane area, the bar, the box, then the rest (the
            // status bar and the menu, docked first so they stay outermost).
            Control[] aOrder = new Control[] { mGrid, mdi, msplCompose, mCompose };
            bool blnRight = true;
            for (int i = 0; i < aOrder.Length; i++) {
                if (this.Controls.GetChildIndex(aOrder[i], false) != i) { blnRight = false; break; }
            }
            if (blnRight) return;
            mblnFixingOrder = true;
            this.SuspendLayout();
            try {
                // Each one set in turn leaves the ones before it where they are.
                for (int i = 0; i < aOrder.Length; i++) this.Controls.SetChildIndex(aOrder[i], i);
            } finally {
                this.ResumeLayout(false);
                mblnFixingOrder = false;
            }
        }

        private cConversationGrid mGrid;
        private bool              mblnConversationPanes;

        // Conversation panes on or off (Story 6846). On: the terminals' area and the dock's own
        // compose box hide, and every terminal is shown as its conversation with a box to write
        // in. The terminals keep running. Off: back as before.
        private void ApplyConversationPanes(bool ablnOn) {
            if (mnuConversationPanes != null) mnuConversationPanes.Checked = ablnOn;
            if (ablnOn == mblnConversationPanes) return;
            mblnConversationPanes = ablnOn;
            MdiClient mdi = null;
            foreach (Control c in this.Controls) { if (c is MdiClient) mdi = (MdiClient)c; }
            this.SuspendLayout();
            if (ablnOn) {
                mCompose.LeaveFullScreen();
                mCompose.SetShown(false);
                msplCompose.Visible = false;
                if (mdi != null) mdi.Visible = false;
                if (mPanes != null) mPanes.ReTile();   // Story 7111: hidden terminals get a real size
                mGrid.SetShown(true);
            } else {
                mGrid.SetShown(false);
                if (mdi != null) mdi.Visible = true;
                if (mPanes != null) mPanes.ReTile();   // Story 7111: back to the visible area
                mCompose.SetShown(cDockSettings.ShowComposeBox);
                msplCompose.Visible = mCompose.Visible;
            }
            this.ResumeLayout(true);
            if (!ablnOn && mPanes != null) mPanes.ReTile();
            if (ablnOn) mGrid.FocusPane(mPanes == null ? null : mPanes.CurrentPane());
        }

        private void ToggleConversationPanes() {
            bool blnOn = !mblnConversationPanes;
            string strProblem = null;
            // Story 7095: the three views are one at a time, so conversation panes end a single conversation.
            if (blnOn && mblnSingle) EndSingleConversation();
            // Story 7017 (Tony: "if I check conversations, then compose should uncheck"): one or the
            // other, so turning conversation panes on turns Show Compose Box off, and it stays off
            // when they end.
            bool blnComposeOff = blnOn && cDockSettings.ShowComposeBox;
            try {
                if (blnComposeOff) cDockSettings.Save(cDockSettings.HidePaneTitleBars, cDockSettings.StartAsAdministrator, false);
                cDockSettings.SaveConversationPanes(blnOn);
            } catch (Exception ex) { strProblem = ex.Message; }
            if (blnComposeOff) mnuShowCompose.Checked = false;
            ApplyConversationPanes(blnOn);
            this.tslStatus.Text = (blnOn
                    ? "Conversation panes: each terminal shows as its conversation. The terminals keep running."
                    : "The terminals are back.")
                + (blnComposeOff ? " Show Compose Box is off." : "")
                + (strProblem == null ? "" : " Not remembered: " + strProblem);
        }

        private ToolStripMenuItem mnuConversationPanes;

        // ---------------------------------------------------------------- single conversation

        // Story 7095 (Tony: "I need a third option. We have compose panes, conversation panes. I need
        // a Conversation Pane that hides other panes. It is basically a maximized compose pane."):
        // the dock's own compose box, held full screen in Run conversation. Its Send to list picks
        // which pane's conversation fills the dock; the other panes and every terminal hide and
        // keep running. Remembered. One of three, with Show Compose Box and Conversation Panes.
        // Dock (the Full Screen button) ends it and leaves the compose box under the panes.
        private bool mblnSingle;
        private bool mblnSettingSingle;     // true while this code moves Full Screen itself
        private ToolStripMenuItem mnuSingle;

        private void ApplySingleConversation(bool ablnOn) {
            if (mnuSingle != null) mnuSingle.Checked = ablnOn;
            if (ablnOn == mblnSingle) return;
            mblnSettingSingle = true;
            try {
                mblnSingle = ablnOn;
                if (ablnOn) {
                    if (mblnConversationPanes) ApplyConversationPanes(false);
                    mCompose.SetShown(true);
                    mCompose.EnterSingleConversation();
                    mCompose.FocusPrompt();
                } else {
                    mCompose.LeaveFullScreen();
                    mCompose.SetShown(cDockSettings.ShowComposeBox);
                    msplCompose.Visible = mCompose.Visible;
                    if (mPanes != null) mPanes.ReTile();
                }
            } finally {
                mblnSettingSingle = false;
            }
        }

        private void ToggleSingleConversation() {
            bool blnOn = !mblnSingle;
            string strProblem = null;
            bool blnComposeOff = blnOn && cDockSettings.ShowComposeBox;
            bool blnPanesOff   = blnOn && mblnConversationPanes;
            try {
                if (blnComposeOff) cDockSettings.Save(cDockSettings.HidePaneTitleBars, cDockSettings.StartAsAdministrator, false);
                if (blnPanesOff) cDockSettings.SaveConversationPanes(false);
                cDockSettings.SaveSingleConversation(blnOn);
            } catch (Exception ex) { strProblem = ex.Message; }
            if (blnComposeOff) mnuShowCompose.Checked = false;
            ApplySingleConversation(blnOn);
            this.tslStatus.Text = (blnOn
                    ? "Single conversation: the pane in Send to fills the dock. Pick another pane in Send to. Dock brings the panes back."
                    : "The terminals are back.")
                + (blnComposeOff ? " Show Compose Box is off." : "")
                + (blnPanesOff ? " Conversation panes are off." : "")
                + (strProblem == null ? "" : " Not remembered: " + strProblem);
        }

        // Ends a single conversation (and remembers it) because another view was chosen.
        private void EndSingleConversation() {
            try { cDockSettings.SaveSingleConversation(false); } catch { /* not remembered, no harm */ }
            ApplySingleConversation(false);
        }

        // Dock pressed in a single conversation: the box stays, under the panes, as Show Compose Box.
        private void DockFromSingleConversation() {
            mblnSingle = false;
            if (mnuSingle != null) mnuSingle.Checked = false;
            try {
                cDockSettings.SaveSingleConversation(false);
                cDockSettings.Save(cDockSettings.HidePaneTitleBars, cDockSettings.StartAsAdministrator, true);
            } catch { /* not remembered, no harm */ }
            mnuShowCompose.Checked = true;
        }

        // The Pane Theme menu for one pane (Story 6846): follow the dock, or its own colors, its
        // own bubbles, or both. Used by Settings -> Pane Theme (for the current pane) and by a
        // conversation pane's Theme button and header.
        private void FillPaneThemeMenu(ToolStripItemCollection aItems, fAgentAbsorbedTerminal apane) {
            aItems.Clear();
            if (apane == null || apane.IsDisposed) {
                ToolStripMenuItem miNone = new ToolStripMenuItem("Click inside a pane first, or pick it in Send to");
                miNone.Enabled = false;
                aItems.Add(miNone);
                return;
            }
            IntPtr hwnd = apane.AbsorbedHwnd;
            string strTheme = cPaneThemes.ThemeOverride(hwnd);
            string strStyle = cPaneThemes.StyleOverride(hwnd);
            ToolStripMenuItem miFor = new ToolStripMenuItem("For " + apane.Text);
            miFor.Enabled = false;
            aItems.Add(miFor);
            ToolStripMenuItem miDock = new ToolStripMenuItem("Use Global");
            miDock.ToolTipText = "Drop this pane's own look: its place follows the global colors, bubbles and fonts again.";
            miDock.Checked = cPaneThemes.FollowsGlobal(hwnd);
            miDock.Click += delegate { SayThemeSaved(cPaneThemes.Clear(hwnd), apane.Text + " follows the global look again."); };
            aItems.Add(miDock);
            ToolStripMenuItem miPalette = new ToolStripMenuItem("Palette");
            miPalette.ToolTipText = "Try looks for this pane with a live preview.";
            miPalette.Click += delegate { ShowPalette(apane); };
            aItems.Add(miPalette);
            aItems.Add(new ToolStripSeparator());

            ToolStripMenuItem miColors = new ToolStripMenuItem("&Colors");
            ToolStripMenuItem miColorsDock = new ToolStripMenuItem("Global (" + cDockSettings.ComposeTheme + ")");
            miColorsDock.Checked = strTheme == null;
            miColorsDock.Click += delegate { SayThemeSaved(cPaneThemes.SetTheme(hwnd, null), apane.Text + ": the global colors."); };
            miColors.DropDownItems.Add(miColorsDock);
            miColors.DropDownItems.Add(new ToolStripSeparator());
            foreach (cComposeTheme t in cComposeTheme.All) {
                string strName = t.Name;
                ToolStripMenuItem mi = new ToolStripMenuItem(strName);
                mi.Checked = strTheme == strName;
                mi.Click += delegate { SayThemeSaved(cPaneThemes.SetTheme(hwnd, strName), apane.Text + ": " + strName + " colors."); };
                miColors.DropDownItems.Add(mi);
            }
            aItems.Add(miColors);

            ToolStripMenuItem miBubbles = new ToolStripMenuItem("&Bubbles");
            ToolStripMenuItem miBubblesDock = new ToolStripMenuItem("Global (" + cDockSettings.BubbleStyle + ")");
            miBubblesDock.Checked = strStyle == null;
            miBubblesDock.Click += delegate { SayThemeSaved(cPaneThemes.SetStyle(hwnd, null), apane.Text + ": the global bubbles."); };
            miBubbles.DropDownItems.Add(miBubblesDock);
            miBubbles.DropDownItems.Add(new ToolStripSeparator());
            foreach (cBubbleStyle s in cBubbleStyle.All) {
                string strName = s.Name;
                ToolStripMenuItem mi = new ToolStripMenuItem(strName);
                mi.ToolTipText = s.Description;
                mi.Checked = strStyle == strName;
                mi.Click += delegate { SayThemeSaved(cPaneThemes.SetStyle(hwnd, strName), apane.Text + ": " + strName + " bubbles."); };
                miBubbles.DropDownItems.Add(mi);
            }
            aItems.Add(miBubbles);
            aItems.Add(FontMenu("&Font", "conversation", cPaneThemes.FontOverride(hwnd), cDockSettings.ConversationFont,
                delegate(string s) { return cPaneThemes.SetFont(hwnd, s); }, apane.Text));
            aItems.Add(FontMenu("&Prompt Font", "compose box", cPaneThemes.PromptFontOverride(hwnd), cDockSettings.PromptFont,
                delegate(string s) { return cPaneThemes.SetPromptFont(hwnd, s); }, apane.Text));
        }

        // A pane's font submenu: the global font, or one of its own.
        private ToolStripMenuItem FontMenu(string astrText, string astrWhat, string astrOwn, string astrGlobal,
                                           Func<string, string> afncSet, string astrPane) {
            ToolStripMenuItem miFont = new ToolStripMenuItem(astrText);
            ToolStripMenuItem miGlobal = new ToolStripMenuItem("Global (" + astrGlobal + ")");
            miGlobal.Checked = astrOwn == null;
            miGlobal.Click += delegate { SayThemeSaved(afncSet(null), astrPane + ": the global " + astrWhat + " font."); };
            miFont.DropDownItems.Add(miGlobal);
            miFont.DropDownItems.Add(new ToolStripSeparator());
            string strOwnBase = astrOwn == null ? null : cConversationFont.Named(astrOwn).BaseName;
            foreach (cConversationFont f in cConversationFont.All) {
                string strName = f.Name;
                ToolStripMenuItem mi = new ToolStripMenuItem(strName);
                mi.Checked = strOwnBase == strName;
                mi.Click += delegate { SayThemeSaved(afncSet(strName), astrPane + ": " + strName + " " + astrWhat + " font."); };
                miFont.DropDownItems.Add(mi);
            }
            // The size of the font the pane shows now (Tony: "pick font and font size").
            cConversationFont fontNow = cConversationFont.Named(astrOwn ?? astrGlobal);
            miFont.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem miSize = new ToolStripMenuItem("&Size (" + cConversationFont.SizeText(fontNow.Size) + " pt)");
            foreach (float fltSize in cConversationFont.Sizes) {
                float fltThis = fltSize;
                ToolStripMenuItem mi = new ToolStripMenuItem(cConversationFont.SizeText(fltThis) + " pt");
                mi.Checked = Math.Abs(fontNow.Size - fltThis) < 0.01F;
                mi.Click += delegate {
                    cConversationFont sized = fontNow.WithSize(fltThis);
                    SayThemeSaved(afncSet(sized.Name), astrPane + ": " + sized.Name + " " + astrWhat + " font.");
                };
                miSize.DropDownItems.Add(mi);
            }
            miFont.DropDownItems.Add(miSize);
            return miFont;
        }

        // Opens the Palette on the given pane's look (or the current pane's, or the global look).
        private void ShowPalette(fAgentAbsorbedTerminal apane) {
            List<fAgentAbsorbedTerminal> lst = new List<fAgentAbsorbedTerminal>();
            foreach (Form f in mPanes.OrderedPanes()) {
                fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                if (abs != null) lst.Add(abs);
            }
            if (apane == null) apane = mPanes.CurrentPane() as fAgentAbsorbedTerminal;
            using (fPalette dlg = new fPalette(lst, apane)) dlg.ShowDialog(this);
        }

        // The place (1, 2, ...) of the pane holding a terminal window, for cPaneThemes.
        private int PlaceOfTerminal(IntPtr ahwnd) {
            if (mPanes == null) return 0;
            List<Form> lst = mPanes.OrderedPanes();
            for (int i = 0; i < lst.Count; i++) {
                fAgentAbsorbedTerminal abs = lst[i] as fAgentAbsorbedTerminal;
                if (abs != null && abs.AbsorbedHwnd == ahwnd) return i + 1;
            }
            return 0;
        }

        private void SayThemeSaved(string astrProblem, string astrDone) {
            this.tslStatus.Text = astrDone + (astrProblem == null ? "" : " Not remembered: " + astrProblem);
        }

        private Splitter msplCompose;

        // Where a prompt goes: the pane last clicked, or the only pane when there is one.
        private fAgentAbsorbedTerminal ComposeTarget() {
            Form pane = mPanes == null ? null : mPanes.CurrentPane();
            if (pane == null && this.MdiChildren != null && this.MdiChildren.Length == 1)
                pane = this.MdiChildren[0];
            return pane as fAgentAbsorbedTerminal;
        }

        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            InstallMouseHook();
            InstallFocusHook();
            StartClickPoll();
            mPanes.InstallKeyboardHook();
            // Ctrl+Shift+U works while a terminal has the keyboard (the arranger's hook).
            mPanes.AddChord(Keys.U, delegate { UnparentActivePane(); });
            // The rest of the menu shortcuts go through the same hook (Story 6817), so they work
            // while a terminal has the keyboard. The menu items show them as text only.
            mPanes.AddCtrlChord(Keys.N, delegate { mnuAgentsNewPane.PerformClick(); });
            mPanes.AddCtrlChord(Keys.U, delegate { mnuAgentsNewUnparentedPane.PerformClick(); });
            mPanes.AddChord(Keys.N,     delegate { mnuAgentsNewAdminPane.PerformClick(); });
            mPanes.AddChord(Keys.A,     delegate { mnuAgentsAbsorbAll.PerformClick(); });
            mPanes.AddBareKey(Keys.F1,  delegate { mnuHelpUsage.PerformClick(); });
            ApplyAdminSetting();
            UpdateStatus();

            // Drive any startup action from CLI flags. UI is otherwise idle.
            if (mintInitialSpawn > 0) {
                SpawnPanes(mintInitialSpawn);
            } else if (mblnInitialAbsorb) {
                AbsorbAllRunning();
                RestoreLastPane();
                RestoreDrafts();
            }
            StartDraftWatch();
            // Restarted as administrator to open an admin pane (Story 6817): open it now.
            if (Program.SpawnAdminOnStart && IsRunningElevated()) {
                SpawnPane(true);
                ReTileIfMultiple();
                UpdateStatus();
            }
            // A single conversation was on when the dock last closed (Story 7095). A config with
            // more than one view on (edited by hand) gets this one, and the others are saved off.
            if (cDockSettings.SingleConversation) {
                try {
                    if (cDockSettings.ShowComposeBox) cDockSettings.Save(cDockSettings.HidePaneTitleBars, cDockSettings.StartAsAdministrator, false);
                    if (cDockSettings.ConversationPanes) cDockSettings.SaveConversationPanes(false);
                } catch { }
                if (mnuShowCompose != null) mnuShowCompose.Checked = false;
                if (mnuConversationPanes != null) mnuConversationPanes.Checked = false;
                ApplySingleConversation(true);
            }
            // Conversation panes were on when the dock last closed (Story 6846).
            else if (cDockSettings.ConversationPanes) {
                // Story 7017: one or the other. A config from before then may have both on:
                // conversation panes win, as they always did on screen, and the menu says so.
                if (cDockSettings.ShowComposeBox) {
                    try { cDockSettings.Save(cDockSettings.HidePaneTitleBars, cDockSettings.StartAsAdministrator, false); } catch { }
                    if (mnuShowCompose != null) mnuShowCompose.Checked = false;
                }
                ApplyConversationPanes(true);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            mtmrClickPoll.Stop();
            UninstallMouseHook();
            if (mAdminSwap != null) mAdminSwap.Dispose();
            mPanes.Dispose();
            base.OnFormClosed(e);
        }

        // -------------------------------------------------------------------
        // Mouse hook -- brings the dock forward when the user clicks on any
        // descendant of the dock (including absorbed Windows Terminal HWNDs
        // in another process, which don't propagate WM_MOUSEACTIVATE /
        // WM_PARENTNOTIFY back to us through the SetParent boundary).

        // The hook lives on a thread of its own (cHookThread, Story 6848): Windows holds every
        // mouse move on the machine until the hook's thread answers, and the dock's window thread
        // is often busy (Tony: "my cursor becomes very sluggish").
        private IntPtr mhwndSelf;

        private void InstallMouseHook() {
            mhwndSelf = this.Handle;
            mMouseHookProc = new Win32.LowLevelMouseProc(MouseHookCallback);
            cHookThread.Start("Agent Dock mouse hook", delegate {
                using (System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess())
                using (System.Diagnostics.ProcessModule m = p.MainModule) {
                    mMouseHookId = Win32.SetWindowsHookEx(
                        Win32.WH_MOUSE_LL, mMouseHookProc, Win32.GetModuleHandle(m.ModuleName), 0);
                }
            });
        }

        private void UninstallMouseHook() {
            if (mMouseHookId != IntPtr.Zero) {
                Win32.UnhookWindowsHookEx(mMouseHookId);
                mMouseHookId = IntPtr.Zero;
            }
            if (mFocusHookId != IntPtr.Zero) {
                UnhookWinEvent(mFocusHookId);
                mFocusHookId = IntPtr.Zero;
            }
        }

        // A second way to know which pane you are in (Story 6826): Windows reports every change of
        // keyboard focus, and a focus landing inside a pane makes it the current pane. Unlike the
        // low-level mouse hook, Windows never drops this one, and it also follows keyboard moves.
        private WinEventProc mFocusHookProc;
        private IntPtr       mFocusHookId = IntPtr.Zero;

        // A third way, and the one that cannot fail (Story 6826): look at the mouse buttons 25 times
        // a second, and when one goes down over a pane, that pane is the current one. Testing found
        // clicks inside a terminal still did not move the compose box's target with title bars
        // hidden (a title bar click did, through the focus hook), so the hook alone is not trusted.
        private readonly Timer mtmrClickPoll = new Timer();
        private bool           mblnButtonWasDown;

        private void StartClickPoll() {
            mtmrClickPoll.Interval = 40;
            mtmrClickPoll.Tick    += delegate { PollClick(); };
            mtmrClickPoll.Start();
        }

        private void PollClick() {
            bool blnDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0
                        || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
            if (blnDown && !mblnButtonWasDown && mPanes != null) {
                Point pt = Cursor.Position;
                Win32.POINT wp = new Win32.POINT();
                wp.x = pt.X; wp.y = pt.Y;
                IntPtr h = Win32.WindowFromPoint(wp);
                if (h != IntPtr.Zero && Win32.GetAncestor(h, Win32.GA_ROOT) == this.Handle) { mdtIgnoreFocusUntil = DateTime.MinValue; mhwndLastCurrent = IntPtr.Zero; mPanes.NoteClick(h); }
            }
            mblnButtonWasDown = blnDown;
        }

        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private void InstallFocusHook() {
            mFocusHookProc = new WinEventProc(FocusHookCallback);
            mFocusHookId = SetWinEventHook(EVENT_OBJECT_FOCUS, EVENT_OBJECT_FOCUS, IntPtr.Zero,
                mFocusHookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        }

        private void FocusHookCallback(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
                                       int idObject, int idChild, uint idEventThread, uint dwmsEventTime) {
            try {
                // Right after the panes come back from an update, Windows moves the focus through
                // each terminal as it is taken in. That is not you choosing a pane, so it is
                // ignored until the pane you were on has been restored (Story 6886).
                if (DateTime.Now < mdtIgnoreFocusUntil) return;
                if (hwnd != IntPtr.Zero && mPanes != null) mPanes.NoteClick(hwnd);
            } catch { /* a hook must never throw */ }
        }

        private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
                                           int idObject, int idChild, uint idEventThread, uint dwmsEventTime);
        private const uint EVENT_OBJECT_FOCUS    = 0x8005;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam) {
            try {
                if (nCode < 0) return Win32.CallNextHookEx(mMouseHookId, nCode, wParam, lParam);
                int msg = wParam.ToInt32();
                if (msg == Win32.WM_LBUTTONDOWN || msg == Win32.WM_RBUTTONDOWN || msg == Win32.WM_MBUTTONDOWN) {
                    Win32.MSLLHOOKSTRUCT data = (Win32.MSLLHOOKSTRUCT)
                        Marshal.PtrToStructure(lParam, typeof(Win32.MSLLHOOKSTRUCT));
                    IntPtr clicked = Win32.WindowFromPoint(data.pt);
                    if (clicked != IntPtr.Zero && !this.IsDisposed) {
                        // This runs on the hook's own thread: the dock's objects are touched only
                        // on its window thread.
                        this.BeginInvoke(new MethodInvoker(delegate {
                            mdtIgnoreFocusUntil = DateTime.MinValue;   // you clicked: that pane wins
                            mhwndLastCurrent = IntPtr.Zero;
                            if (mPanes != null) mPanes.NoteClick(clicked);
                        }));
                        IntPtr root = Win32.GetAncestor(clicked, Win32.GA_ROOT);
                        if (root == mhwndSelf && Win32.GetForegroundWindow() != mhwndSelf) {
                            // Never inside the hook (Story 6826): BringSelfForward attaches to the
                            // terminal's input thread, which can take long enough that Windows
                            // silently removes a slow low-level hook. After that no click was seen,
                            // and "the pane last clicked" stuck on one pane. Post it instead.
                            this.BeginInvoke(new MethodInvoker(BringSelfForward));
                        }
                    }
                }
            } catch { /* hook must never throw */ }
            return Win32.CallNextHookEx(mMouseHookId, nCode, wParam, lParam);
        }

        // SetForegroundWindow alone gets refused when our process isn't already
        // the foreground process. AttachThreadInput merges input queues so the
        // call succeeds.
        private void BringSelfForward() {
            if (this.IsDisposed) return;
            if (this.WindowState == FormWindowState.Minimized)
                this.WindowState = FormWindowState.Normal;

            IntPtr fgHwnd = Win32.GetForegroundWindow();
            uint myThread = Win32.GetCurrentThreadId();
            uint fgThread = (fgHwnd == IntPtr.Zero) ? 0
                          : Win32.GetWindowThreadProcessId(fgHwnd, IntPtr.Zero);

            bool attached = false;
            if (fgThread != 0 && fgThread != myThread)
                attached = Win32.AttachThreadInput(myThread, fgThread, true);

            try {
                Win32.BringWindowToTop(this.Handle);
                Win32.SetForegroundWindow(this.Handle);
                Win32.ShowWindow(this.Handle, Win32.SW_SHOW);
            } finally {
                if (attached) Win32.AttachThreadInput(myThread, fgThread, false);
            }
        }

        // -------------------------------------------------------------------
        // Spawn pipeline
        //
        // "Spawn N" means "bring the total pane count up to N." If there are
        // already M panes in the dock, only (N - M) more are needed. Of those,
        // any unabsorbed Windows Terminal windows on the desktop are grabbed
        // first; only the remainder are spawned fresh as `cmd /k claude`.
        // This avoids both duplicating already-running sessions and stacking
        // the dock past what the user asked for.

        private void SpawnPanes(int aintTarget) {
            int intExisting = (this.MdiChildren == null) ? 0 : this.MdiChildren.Length;
            int intNeed     = Math.Max(0, aintTarget - intExisting);
            if (intNeed == 0) { UpdateStatus(); return; }

            int intAbsorbed = AbsorbAvailable(intNeed);
            intNeed -= intAbsorbed;

            for (int i = 0; i < intNeed; i++) SpawnPane();

            ReTileIfMultiple();
            UpdateStatus();
        }

        // Spawn one new agent by shelling out to the user's batch via
        // `wt.exe --window new cmd /k <bat>`, then polling for that
        // newcomer and absorbing it as an MDI child. Going through wt.exe
        // is what makes the new window inherit the user's Windows Terminal
        // settings -- the prior `cmd /k claude` embed path (still in
        // fAgentTerminal) bypassed WT entirely and produced raw conhost
        // visuals, which is the "jacked" pane the user kept seeing after
        // clicking Spawn 2/3/4.
        //
        // ablnAdmin = true launches the terminal with Verb = "runas" (UAC
        // prompts unless AgentDock is already elevated) and tags the WT
        // tab + MDI child caption with "[ADMIN]". An elevated WT can only
        // be embedded into the dock when AgentDock itself is elevated --
        // Windows UIPI blocks SetParent from a medium-integrity process
        // onto a high-integrity window. When AgentDock is medium and the
        // user requests admin, the elevated terminal launches as a free-
        // floating window (still marked [ADMIN] via wt's --title flag),
        // and the dock surfaces a status note explaining why.
        private void SpawnPane() {
            SpawnPane(false);
        }

        private void SpawnPane(bool ablnAdmin) {
            SpawnPane(ablnAdmin, null);
        }

        // cAdminSwap callback: reopen a conversation in an admin pane (become-admin skill).
        private void SpawnAdminResume(string astrSession, string astrCwd) {
            SpawnPane(true, cAdminSwap.ResumeCommand(astrSession, astrCwd));
            ReTileIfMultiple();
        }

        // astrCommand = what cmd /k runs; null runs the user's batch.
        private void SpawnPane(bool ablnAdmin, string astrCommand) {
            SpawnPane(ablnAdmin, astrCommand, false);
        }

        // ablnUnparented = true (Story 6805): the terminal is launched exactly like a pane --
        // same batch, so the same folder and startup flags, same tab color, same integrity
        // level -- but it is left on the desktop and never absorbed.
        private void SpawnPane(bool ablnAdmin, string astrCommand, bool ablnUnparented) {
            if (astrCommand == null && !File.Exists(mstrBatPath)) {
                MessageBox.Show(this,
                    "The pane batch file was not found at:\r\n\r\n" + mstrBatPath
                    + "\r\n\r\nPut the command a new pane should run in config\\pane.bat "
                    + "(see samples\\Copilot.bat), or start the dock with --bat <file>.",
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool blnSelfElevated = IsRunningElevated();
            bool blnEmbedAdmin   = ablnAdmin && blnSelfElevated;

            if (ablnAdmin && !blnSelfElevated && !ablnUnparented) {
                DialogResult dr = MessageBox.Show(this,
                    "Admin panes can only be embedded into the dock when "
                    + "AgentDock itself runs as administrator -- Windows UIPI "
                    + "blocks a medium-integrity dock from absorbing a high-"
                    + "integrity terminal.\r\n\r\n"
                    + "Launch the admin terminal anyway? It will appear as a "
                    + "separate window on the desktop with [ADMIN] in its tab "
                    + "title. To embed admin panes inside the dock, restart "
                    + "AgentDock as administrator.",
                    "Agent Dock", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information, MessageBoxDefaultButton.Button1);
                if (dr != DialogResult.Yes) return;
            }

            string strTabHex;
            string strColorArg = cTabColor.TabColorArgument(out strTabHex);
            string strArgs = "--window new "
                           + (ablnAdmin ? "--title \"[ADMIN] Agent\" " : "")
                           + strColorArg
                           + "cmd /k "
                           + (astrCommand ?? ("\"" + mstrBatPath + "\""));

            List<IntPtr> lstBefore = FindTerminalHwnds();
            bool blnRightLevel;
            try {
                // From an elevated dock a normal pane is started through Explorer so it is NOT
                // admin; an admin pane prompts UAC unless the dock is already admin (cPaneLauncher).
                blnRightLevel = cPaneLauncher.Start("wt.exe", strArgs, ablnAdmin);
            } catch (System.ComponentModel.Win32Exception wex) {
                MessageBox.Show(this,
                    "Could not launch "
                    + (ablnAdmin ? "admin " : "")
                    + "Windows Terminal:\r\n\r\n" + wex.Message,
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            } catch (Exception ex) {
                MessageBox.Show(this,
                    "Could not launch Windows Terminal:\r\n\r\n" + ex.Message,
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            mintNextPaneNumber++;   // bump for status-label feedback only

            if (ablnUnparented) {
                // Nothing to poll for and nothing to absorb: it stays a desktop window. Absorb
                // All (or a Spawn N top-up) can still pull it in later, like any terminal.
                this.tslStatus.Text = blnRightLevel
                    ? "Unparented terminal launched on the desktop."
                    : "Unparented terminal launched on the desktop (it came up as administrator).";
                return;
            }

            if (ablnAdmin && !blnEmbedAdmin) {
                // UIPI keeps us out -- don't poll, don't try to absorb.
                this.tslStatus.Text = "Admin terminal launched as a separate desktop window (UIPI blocks embedding).";
                return;
            }

            // 300 ms poll, 15 s ceiling. WinForms.Timer ticks serialize on
            // the UI thread, so even when several SpawnPane calls (Spawn 4)
            // each spin up their own timer, each tick claims one distinct
            // newcomer -- once SetParent'd into the dock the HWND drops out
            // of FindTerminalHwnds() for the next timer's pass.
            DateTime dtStart = DateTime.Now;
            Timer    tmr     = new Timer();
            tmr.Interval = 300;
            tmr.Tick += delegate {
                if (this.IsDisposed) { tmr.Stop(); tmr.Dispose(); return; }
                IntPtr hNew = IntPtr.Zero;
                foreach (IntPtr h in FindTerminalHwnds()) {
                    if (!lstBefore.Contains(h)) { hNew = h; break; }
                }
                if (hNew != IntPtr.Zero) {
                    tmr.Stop();
                    tmr.Dispose();
                    // ownedSpawn: true -- we launched this terminal, so closing
                    // the pane should kill its cmd.exe + claude, not release
                    // the WT window back to the desktop.
                    // A normal pane that fell back to an elevated launch is admin -- say so.
                    cPaneColors.Remember(hNew, strTabHex);   // the Send to list shows it (Story 6828)
                    fAgentAbsorbedTerminal frm = new fAgentAbsorbedTerminal(hNew, true, ablnAdmin || !blnRightLevel);
                    ShowPane(frm);
                    ReTileIfMultiple();
                    UpdateStatus();
                    return;
                }
                if ((DateTime.Now - dtStart).TotalSeconds > 15) {
                    tmr.Stop();
                    tmr.Dispose();
                    UpdateStatus();
                }
            };
            tmr.Start();
        }

        private static bool IsRunningElevated() {
            using (System.Security.Principal.WindowsIdentity id =
                       System.Security.Principal.WindowsIdentity.GetCurrent()) {
                System.Security.Principal.WindowsPrincipal p =
                    new System.Security.Principal.WindowsPrincipal(id);
                return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
        }

        // -------------------------------------------------------------------
        // Absorb pipeline -- pull every visible CASCADIA_HOSTING_WINDOW_CLASS

        private void AbsorbAllRunning() {
            List<string> lstAdmin;
            int intAbsorbed = AbsorbAvailable(Int32.MaxValue, out lstAdmin);
            if (intAbsorbed > 0) {
                ReTileIfMultiple();
                UpdateStatus();
            }
            // Windows does not let a dock without admin rights take in a terminal running as
            // administrator: the window stays where it is and the pane would sit empty. So those
            // are skipped, and the dock offers to restart as administrator to take them in.
            if (lstAdmin.Count > 0) {
                DialogResult dr = MessageBox.Show(this,
                    (lstAdmin.Count == 1 ? "This terminal runs" : "These terminals run") + " as administrator:\r\n\r\n    "
                    + String.Join("\r\n    ", lstAdmin.ToArray()) + "\r\n\r\n"
                    + "The dock is not running as administrator, so Windows will not let it take "
                    + (lstAdmin.Count == 1 ? "that window" : "those windows") + " in.\r\n\r\n"
                    + "Restart the dock as administrator and take every terminal in? Your open panes keep running "
                    + "and come back in. (Windows asks first.)",
                    "Agent Dock", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
                if (dr == DialogResult.Yes) RestartDock(true, "--absorb");
                return;
            }
            if (intAbsorbed == 0) {
                MessageBox.Show(this,
                    "No Windows Terminal windows found to absorb.\r\n\r\n"
                    + "Open a Windows Terminal window (wt.exe) first, then try again.",
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private int AbsorbAvailable(int amaxCount) {
            List<string> lstAdmin;
            return AbsorbAvailable(amaxCount, out lstAdmin);
        }

        // Absorb up to amaxCount unabsorbed top-level WT windows. Skips any
        // HWND already wrapped by an existing absorbed MDI child, and (when the dock is not
        // running as administrator) any terminal running as administrator, whose title goes in
        // alstAdmin. Returns the number actually absorbed. Caller is responsible for re-tile / status.
        private int AbsorbAvailable(int amaxCount, out List<string> alstAdmin) {
            alstAdmin = new List<string>();
            if (amaxCount <= 0) return 0;
            HashSet<IntPtr> already = SnapshotAbsorbedHwnds();
            bool blnDockAdmin = IsRunningElevated();
            int intCount = 0;
            foreach (IntPtr h in InLastOrder(FindTerminalHwnds())) {
                if (already.Contains(h)) continue;
                if (!blnDockAdmin && IsWindowElevated(h)) {
                    StringBuilder sbTitle = new StringBuilder(256);
                    Win32.GetWindowText(h, sbTitle, sbTitle.Capacity);
                    alstAdmin.Add(sbTitle.Length > 0 ? sbTitle.ToString() : "Windows Terminal");
                    continue;
                }
                // Absorbed windows get a tab color too. One the dock colored before (coming back
                // after an update) keeps its color, so the Send to list still matches it.
                if (!cPaneColors.Known(h)) {
                    string strTabHex;
                    if (cTabColor.ColorExistingWindow(h, out strTabHex)) cPaneColors.Remember(h, strTabHex);
                }
                fAgentAbsorbedTerminal frm = new fAgentAbsorbedTerminal(h);
                ShowPane(frm);
                intCount++;
                if (intCount >= amaxCount) break;
            }
            return intCount;
        }

        // ------------------------------------------------------------------- The pane you were on
        // An update or restart hands every pane to the new dock. The new dock used to come up on
        // whichever pane it took in last, in whatever order Windows listed them (Story 6886, Tony:
        // "when I update agent doc, it does not focus the tab I was on before ... so I suddenly
        // find myself in a different conversation and I don't realize it"). So the closing dock
        // writes the panes' order and the current one to config\last-panes.txt, and the new dock
        // takes them in that order and makes that pane current again. Read only within 10 minutes.
        private const string CNST_LAST_PANES = "last-panes.txt";
        private List<IntPtr> mlstLastOrder;
        private IntPtr mhwndLastCurrent = IntPtr.Zero;

        private void SaveLastPanes() {
            try {
                if (mPanes == null || String.IsNullOrEmpty(cDockSettings.ConfigFolder)) return;
                fAgentAbsorbedTerminal cur = ComposeTarget();
                List<string> lst = new List<string>();
                lst.Add(cur == null ? "0" : cur.AbsorbedHwnd.ToInt64().ToString());
                foreach (Form f in mPanes.OrderedPanes()) {
                    fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                    if (abs != null) lst.Add(abs.AbsorbedHwnd.ToInt64().ToString());
                }
                File.WriteAllLines(Path.Combine(cDockSettings.ConfigFolder, CNST_LAST_PANES), lst.ToArray());
            } catch (Exception) { }
        }

        private void LoadLastPanes() {
            if (mlstLastOrder != null) return;
            mlstLastOrder = new List<IntPtr>();
            try {
                if (String.IsNullOrEmpty(cDockSettings.ConfigFolder)) return;
                string strFile = Path.Combine(cDockSettings.ConfigFolder, CNST_LAST_PANES);
                if (!File.Exists(strFile) || (DateTime.Now - File.GetLastWriteTime(strFile)).TotalMinutes > 10) return;
                string[] astr = File.ReadAllLines(strFile);
                long n;
                for (int i = 0; i < astr.Length; i++) {
                    if (!Int64.TryParse(astr[i].Trim(), out n)) continue;
                    if (i == 0) mhwndLastCurrent = new IntPtr(n); else mlstLastOrder.Add(new IntPtr(n));
                }
            } catch (Exception) { }
        }

        // The terminals in the order the last dock had them; any it did not have come after.
        private List<IntPtr> InLastOrder(List<IntPtr> alst) {
            LoadLastPanes();
            if (mlstLastOrder.Count == 0) return alst;
            List<IntPtr> lst = new List<IntPtr>();
            foreach (IntPtr h in mlstLastOrder) if (alst.Contains(h)) lst.Add(h);
            foreach (IntPtr h in alst) if (!lst.Contains(h)) lst.Add(h);
            return lst;
        }

        // The pane that was current in the last dock is current again, and shown.
        private DateTime mdtIgnoreFocusUntil = DateTime.MinValue;

        // Restored now, and again once the focus changes from taking the panes in have settled.
        private void RestoreLastPane() {
            LoadLastPanes();
            if (mhwndLastCurrent == IntPtr.Zero || mPanes == null) return;
            mdtIgnoreFocusUntil = DateTime.Now.AddSeconds(4);
            RestoreLastPaneNow();
            foreach (int intMs in new int[] { 600, 2000, 3800 }) {
                Timer t = new Timer();
                t.Interval = intMs;
                t.Tick += delegate { t.Stop(); t.Dispose(); RestoreLastPaneNow(); };
                t.Start();
            }
        }

        // ------------------------------------------------------------------- Unsent text
        // What is typed in the compose box and in each conversation pane, not yet sent, survives
        // an update or restart (Story 6913, 2026-12-01: an update ran while a long reply was being
        // typed, and the reply was lost). It is written to config\drafts.txt every couple of
        // seconds when it changed and again as the dock hands its panes over, and the new dock
        // puts it back. Only a dock that takes panes back in (an update or restart) reads it, and
        // only a file written in the last 10 minutes. One line per box: "dock" or the pane's
        // terminal handle, a bar, then the text in Base64.
        private const string CNST_DRAFTS = "drafts.txt";
        private string mstrDraftsWritten = "";
        private Dictionary<string, string> mdicDraftsToRestore;

        private void StartDraftWatch() {
            Timer t = new Timer();
            t.Interval = 2000;
            t.Tick += delegate { SaveDrafts(); };
            t.Start();
        }

        private List<cComposeBox> AllComposeBoxes() {
            List<cComposeBox> lst = new List<cComposeBox>();
            if (mCompose != null) lst.Add(mCompose);
            if (mGrid != null) lst.AddRange(mGrid.Cards);
            return lst;
        }

        private void SaveDrafts() {
            try {
                if (String.IsNullOrEmpty(cDockSettings.ConfigFolder) || this.IsDisposed) return;
                // Not while drafts from the last dock wait to go back: they would be written over.
                if (mdicDraftsToRestore != null && mdicDraftsToRestore.Count > 0) return;
                List<string> lst = new List<string>();
                foreach (cComposeBox box in AllComposeBoxes()) {
                    string strText = box.Draft;
                    if (String.IsNullOrEmpty(strText) || strText.Trim().Length == 0) continue;
                    string strKey = box == mCompose ? "dock" : box.OwnPaneHwnd.ToInt64().ToString();
                    lst.Add(strKey + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(strText)));
                }
                string strAll = String.Join("\r\n", lst.ToArray());
                if (strAll == mstrDraftsWritten) return;
                File.WriteAllText(Path.Combine(cDockSettings.ConfigFolder, CNST_DRAFTS), strAll);
                mstrDraftsWritten = strAll;
            } catch (Exception) { }
        }

        // Read the last dock's drafts, then put them back now and again as conversation panes
        // appear (they are built a moment after the terminals are taken in).
        private void RestoreDrafts() {
            mdicDraftsToRestore = new Dictionary<string, string>();
            try {
                if (String.IsNullOrEmpty(cDockSettings.ConfigFolder)) return;
                string strFile = Path.Combine(cDockSettings.ConfigFolder, CNST_DRAFTS);
                if (!File.Exists(strFile) || (DateTime.Now - File.GetLastWriteTime(strFile)).TotalMinutes > 10) return;
                foreach (string strLine in File.ReadAllLines(strFile)) {
                    int intBar = strLine.IndexOf('|');
                    if (intBar <= 0) continue;
                    try {
                        mdicDraftsToRestore[strLine.Substring(0, intBar)] =
                            Encoding.UTF8.GetString(Convert.FromBase64String(strLine.Substring(intBar + 1).Trim()));
                    } catch (FormatException) { }
                }
            } catch (Exception) { }
            if (mdicDraftsToRestore.Count == 0) return;
            RestoreDraftsNow();
            foreach (int intMs in new int[] { 1000, 2500, 5000 }) {
                Timer t = new Timer();
                t.Interval = intMs;
                int intLast = intMs;
                t.Tick += delegate {
                    t.Stop(); t.Dispose();
                    RestoreDraftsNow();
                    if (intLast == 5000) mdicDraftsToRestore.Clear();   // whatever is left had no pane to go to
                };
                t.Start();
            }
        }

        private void RestoreDraftsNow() {
            if (mdicDraftsToRestore == null || mdicDraftsToRestore.Count == 0 || this.IsDisposed) return;
            foreach (cComposeBox box in AllComposeBoxes()) {
                string strKey = box == mCompose ? "dock" : box.OwnPaneHwnd.ToInt64().ToString();
                string strText;
                if (!mdicDraftsToRestore.TryGetValue(strKey, out strText)) continue;
                box.Draft = strText;
                mdicDraftsToRestore.Remove(strKey);
                this.tslStatus.Text = "Your unsent text is back where you left it.";
            }
        }

        private void RestoreLastPaneNow() {
            if (mhwndLastCurrent == IntPtr.Zero || mPanes == null || this.IsDisposed) return;
            foreach (Form f in mPanes.OrderedPanes()) {
                fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                if (abs == null || abs.AbsorbedHwnd != mhwndLastCurrent) continue;
                mPanes.SetCurrentPane(abs);
                abs.Activate();
                this.tslStatus.Text = "Back on " + abs.Text + ", the pane you were on.";
                return;
            }
        }

        // Puts a new pane in the dock and takes its terminal in (Story 6850). With conversation
        // panes on, or the compose box full screen, the area that holds the panes is hidden, and
        // WinForms destroys a pane's window the moment it is made there (measured 2026-11-25: made
        // and destroyed four times in one call). The terminal went into a window that no longer
        // existed, Windows put it back on the desktop, and the dock kept an empty pane with no
        // conversation card to close it from (Tony: "it absorbs a pane with nothing in it and I
        // cannot then close the pane"). So the area is shown for the moment it takes, with drawing
        // held off so nothing flickers. A pane already in survives the area being hidden again.
        private void ShowPane(fAgentAbsorbedTerminal afrm) {
            MdiClient mdi = null;
            foreach (Control c in this.Controls) { if (c is MdiClient) mdi = (MdiClient)c; }
            bool blnHidden = mdi != null && !mdi.Visible;
            if (blnHidden) {
                Win32.SendMessage(this.Handle, CNST_WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
                mdi.Visible = true;
            }
            try {
                afrm.MdiParent   = this;
                afrm.FormClosed += new FormClosedEventHandler(ChildPane_FormClosed);
                afrm.Show();
                afrm.EnsureAbsorbed();
            } finally {
                if (blnHidden) {
                    mdi.Visible = false;
                    Win32.SendMessage(this.Handle, CNST_WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
                    this.Refresh();
                    // Story 7111: the terminal taken in while the panes area is hidden gets a real
                    // size now (cPaneArranger.ClientArea), not the scrap it was tiled into.
                    if (mPanes != null) mPanes.ReTile();
                }
            }
        }

        private const uint CNST_WM_SETREDRAW = 0x000B;

        private HashSet<IntPtr> SnapshotAbsorbedHwnds() {
            HashSet<IntPtr> set = new HashSet<IntPtr>();
            if (this.MdiChildren != null) {
                foreach (Form f in this.MdiChildren) {
                    fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                    if (abs != null) set.Add(abs.AbsorbedHwnd);
                }
            }
            return set;
        }

        // True when the window's process runs as administrator. A process this dock cannot even
        // look at counts as administrator too, since the dock could not take its window in either.
        private static bool IsWindowElevated(IntPtr ahwnd) {
            uint intPid;
            GetWindowThreadProcessId(ahwnd, out intPid);
            if (intPid == 0) return false;
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, intPid);
            if (hProc == IntPtr.Zero) return true;
            try {
                IntPtr hToken;
                if (!OpenProcessToken(hProc, TOKEN_QUERY, out hToken)) return true;
                try {
                    int intElevated, intLen;
                    if (!GetTokenInformation(hToken, TOKEN_ELEVATION_CLASS, out intElevated, 4, out intLen)) return true;
                    return intElevated != 0;
                } finally { CloseHandle(hToken); }
            } finally { CloseHandle(hProc); }
        }

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_QUERY                       = 0x0008;
        private const int  TOKEN_ELEVATION_CLASS             = 20;   // TokenElevation

        [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass,
            out int TokenInformation, int TokenInformationLength, out int ReturnLength);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private static List<IntPtr> FindTerminalHwnds() {
            List<IntPtr> lst = new List<IntPtr>();
            Win32.EnumWindowsProc cb = delegate(IntPtr h, IntPtr l) {
                if (!Win32.IsWindowVisible(h)) return true;
                StringBuilder sb = new StringBuilder(256);
                Win32.GetClassName(h, sb, sb.Capacity);
                if (sb.ToString() == CNST_WT_CLASS) lst.Add(h);
                return true;
            };
            Win32.EnumWindows(cb, IntPtr.Zero);
            return lst;
        }

        // -------------------------------------------------------------------
        // Resize behavior -- retile when the dock changes shape

        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            // mPanes is null during InitializeComponent, which can raise OnResize.
            if (mPanes != null && this.WindowState != FormWindowState.Minimized) mPanes.ReTile();
        }

        // Re-applies the remembered layout in the remembered pane order (cPaneArranger).
        private void ReTileIfMultiple() {
            mPanes.ReTile();
        }

        private void ChildPane_FormClosed(object sender, FormClosedEventArgs e) {
            UpdateStatus();
            // After the close finishes, let the remaining panes fill the gap.
            if (!this.IsDisposed) this.BeginInvoke(new MethodInvoker(delegate { mPanes.ReTile(); UpdateStatus(); }));
        }

        private void UpdateStatus() {
            int intCount = (this.MdiChildren == null) ? 0 : this.MdiChildren.Length;
            if (intCount == 0) {
                this.tslStatus.Text = "0 panes - use Agents menu to spawn or absorb";
            } else {
                this.tslStatus.Text = intCount + " pane" + (intCount == 1 ? "" : "s") + " active";
            }
        }

        // -------------------------------------------------------------------
        // Close -- confirm, then release absorbed terminals to the desktop

        protected override void OnFormClosing(FormClosingEventArgs e) {
            base.OnFormClosing(e);
            if (e.Cancel) return;

            List<fAgentAbsorbedTerminal> lstAbsorbed = new List<fAgentAbsorbedTerminal>();
            int intSpawned = 0;
            if (this.MdiChildren != null) {
                foreach (Form f in this.MdiChildren) {
                    fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                    if (abs != null) lstAbsorbed.Add(abs);
                    else intSpawned++;
                }
            }

            if (lstAbsorbed.Count == 0 && intSpawned == 0) return;

            if (mblnTerminateOnClose) {
                foreach (fAgentAbsorbedTerminal abs in lstAbsorbed) {
                    abs.UnparentAndRestore();
                    IntPtr h = abs.AbsorbedHwnd;
                    if (h != IntPtr.Zero && Win32.IsWindow(h))
                        Win32.PostMessage(h, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    abs.Close();
                }
                return;
            }

            int intTotal = lstAbsorbed.Count + intSpawned;
            string strMsg = "Close Agent Dock?\n\n"
                          + intTotal + " pane" + (intTotal == 1 ? "" : "s")
                          + " will be released back to the desktop (sessions stay alive).";

            if (MessageBox.Show(this, strMsg, "Agent Dock",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
                e.Cancel = true;
                return;
            }

            // Release every pane to the desktop, alive -- owned-spawn panes
            // get SuppressTerminateOnClose so the cmd.exe + claude tree
            // survives the dock closing. Snap to quadrants for usable
            // positions.
            List<IntPtr> lstReleased = new List<IntPtr>();
            foreach (fAgentAbsorbedTerminal abs in lstAbsorbed) {
                lstReleased.Add(abs.AbsorbedHwnd);
                abs.SuppressTerminateOnClose = true;
                abs.UnparentAndRestore();
                abs.Close();
            }
            if (lstReleased.Count > 0) SnapToQuadrants(lstReleased);
        }

        // -------------------------------------------------------------------
        // Menu handlers

        private void mnuFileExit_Click(object sender, EventArgs e) {
            this.Close();
        }

        private void mnuAgentsSpawn1_Click(object sender, EventArgs e) {
            SpawnPanes(1);
        }

        // New Pane = "always add one fresh pane running config\pane.bat."
        // Bypasses the top-up logic so it works even when the dock is already
        // full, and never absorbs an existing desktop WT window.
        private void mnuAgentsNewPane_Click(object sender, EventArgs e) {
            SpawnPane(false);
            ReTileIfMultiple();
            UpdateStatus();
        }

        // Same as New Pane but launches the terminal elevated. See SpawnPane
        // for the UIPI caveat: a non-elevated dock cannot embed an elevated
        // terminal, so on a medium-integrity AgentDock the admin pane lives
        // as a free-floating desktop window.
        private void mnuAgentsNewAdminPane_Click(object sender, EventArgs e) {
            // Story 6817: the dock usually runs with normal rights, and Windows will not let it take
            // in an admin window. So it offers to restart itself as administrator first.
            if (!IsRunningElevated()) {
                DialogResult dr = MessageBox.Show(this,
                    "An admin pane can sit inside the dock only while the dock runs as administrator.\r\n\r\n"
                    + "Yes: restart the dock as administrator (Windows will ask), then open the admin pane in it."
                    + ((this.MdiChildren != null && this.MdiChildren.Length > 0)
                        ? " Your open panes keep running and come back in." : "") + "\r\n"
                    + "No: open the admin pane as a separate window.\r\n"
                    + "Cancel: no admin pane.",
                    "Agent Dock", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button1);
                if (dr == DialogResult.Cancel) return;
                if (dr == DialogResult.Yes) {
                    // Declined at Windows' prompt: stop there, rather than prompting again.
                    RestartDock(true, Program.CNST_ARG_SPAWN_ADMIN);
                    return;
                }
                SpawnPane(true, null, true);   // admin, left on the desktop (no second prompt)
                return;
            }
            SpawnPane(true);
            ReTileIfMultiple();
            UpdateStatus();
        }

        private void mnuAgentsSpawn2_Click(object sender, EventArgs e) {
            SpawnPanes(2);
        }

        private void mnuAgentsSpawn3_Click(object sender, EventArgs e) {
            SpawnPanes(3);
        }

        private void mnuAgentsSpawn4_Click(object sender, EventArgs e) {
            SpawnPanes(4);
        }

        private void mnuAgentsAbsorbAll_Click(object sender, EventArgs e) {
            AbsorbAllRunning();
        }

        // A fresh terminal started the way a pane is, left on the desktop (Story 6805).
        private void mnuAgentsNewUnparentedPane_Click(object sender, EventArgs e) {
            SpawnPane(false, null, true);
        }

        // Pops the pane the user last clicked out of the dock, alive (Story 6805). The same
        // action as Undock on the pane's own system menu; the rest stay and re-tile.
        private void mnuAgentsUnparentActive_Click(object sender, EventArgs e) {
            UnparentActivePane();
        }

        private void UnparentActivePane() {
            Form pane = mPanes.CurrentPane();
            if (pane == null && this.MdiChildren != null && this.MdiChildren.Length == 1)
                pane = this.MdiChildren[0];
            if (pane == null) {
                this.tslStatus.Text = (this.MdiChildren == null || this.MdiChildren.Length == 0)
                    ? "No pane to unparent."
                    : "Click inside a pane first, then unparent it.";
                return;
            }
            fAgentAbsorbedTerminal abs = pane as fAgentAbsorbedTerminal;
            if (abs == null) {
                this.tslStatus.Text = "That pane is not a Windows Terminal window, so it cannot leave the dock.";
                return;
            }
            abs.UndockToDesktop();
        }

        // Agents -> Close Active Pane (Story 6817). With pane title bars hidden there is no X on
        // a pane, so this closes the pane you last clicked, after asking. A pane the dock started
        // ends its agent session; an absorbed one goes back to the desktop, as the X did.
        private ToolStripMenuItem mnuAgentsCloseActive;

        private void AddCloseActivePaneMenuItem() {
            mnuAgentsCloseActive = new ToolStripMenuItem("&Close Active Pane");
            mnuAgentsCloseActive.ToolTipText = "Close the pane you last clicked. A pane the dock started ends its session.";
            mnuAgentsCloseActive.Click += delegate { CloseActivePane(); };
            int intAt = mnuAgents.DropDownItems.IndexOf(mnuAgentsUnparentActive);
            mnuAgents.DropDownItems.Insert(intAt + 1, mnuAgentsCloseActive);
        }

        // Settings menu, beside Window (Story 6817): the settings dialog, and the config folder
        // in Explorer.
        private void AddSettingsMenu() {
            ToolStripMenuItem mnuSettings = new ToolStripMenuItem("&Settings");
            ToolStripMenuItem mnuEdit = new ToolStripMenuItem("Agent Dock &Settings...");
            mnuEdit.ToolTipText = "The agent command, the start folder, the pane title bars and the compose box.";
            mnuEdit.Click += delegate { ShowSettings(); };
            ToolStripMenuItem mnuFolder = new ToolStripMenuItem("&Open Config Folder");
            mnuFolder.ToolTipText = "Open the folder holding pane.bat and agentdock.ini in Explorer.";
            mnuFolder.Click += delegate { OpenConfigFolder(); };
            ToolStripMenuItem mnuUpdate = new ToolStripMenuItem("&Update Agent Dock");
            mnuUpdate.ToolTipText = "Get the newest version with git, build it, and restart the dock. Open panes keep running.";
            mnuUpdate.Click += delegate { UpdateAgentDock(); };
            // Show Compose Box: the same switch as the one in the settings dialog, one click away.
            mnuShowCompose = new ToolStripMenuItem("Show &Compose Box");
            mnuShowCompose.ToolTipText = "Show or hide the compose box across the bottom of the dock. Remembered.";
            mnuShowCompose.Checked = cDockSettings.ShowComposeBox;
            mnuShowCompose.Click += delegate { ToggleComposeBox(); };
            mnuSettings.DropDownItems.Add(mnuShowCompose);
            // Conversation Panes (Story 6846): the terminals hide, each shown as its conversation.
            mnuConversationPanes = new ToolStripMenuItem("Con&versation Panes");
            mnuConversationPanes.ToolTipText = "Hide the terminals and show each one as its conversation, with a box to write in. The terminals keep running. Remembered.";
            mnuConversationPanes.Checked = cDockSettings.ConversationPanes;
            mnuConversationPanes.Click += delegate { ToggleConversationPanes(); };
            mnuSettings.DropDownItems.Add(mnuConversationPanes);
            // Single Conversation (Story 7095): one conversation fills the dock, picked in Send to.
            mnuSingle = new ToolStripMenuItem("S&ingle Conversation");
            mnuSingle.ToolTipText = "Hide the terminals and the other panes and show one conversation, filling the dock. Pick the pane in Send to. Dock brings the panes back. Remembered.";
            mnuSingle.Checked = cDockSettings.SingleConversation;
            mnuSingle.Click += delegate { ToggleSingleConversation(); };
            mnuSettings.DropDownItems.Add(mnuSingle);
            // Hide Working Notes (Story 6846, Tony: "I want the option to see or not see the echoed
            // thoughts at a toggle"): only the agent's last message of each turn shows.
            ToolStripMenuItem mnuHideNotes = new ToolStripMenuItem("&Hide Working Notes");
            mnuHideNotes.ToolTipText = "Show only the agent's last message of each turn in the conversation, not the notes it writes while it works. Remembered.";
            mnuHideNotes.Checked = cDockSettings.HideWorkingNotes;
            mnuHideNotes.Click += delegate {
                bool blnOn = !cDockSettings.HideWorkingNotes;
                string strProblem = null;
                try { cDockSettings.SaveHideWorkingNotes(blnOn); } catch (Exception ex) { strProblem = ex.Message; }
                mnuHideNotes.Checked = blnOn;
                cPaneThemes.RaiseChanged();
                this.tslStatus.Text = (blnOn ? "Working notes hidden: only each turn's last message shows." : "Working notes shown.")
                    + (strProblem == null ? "" : " Not remembered: " + strProblem);
            };
            mnuSettings.DropDownItems.Add(mnuHideNotes);
            // Check Spelling (Story 6911): red wavy underlines and right-click suggestions in every
            // compose box, from Windows' own spell checker.
            ToolStripMenuItem mnuSpell = new ToolStripMenuItem("Check &Spelling");
            mnuSpell.ToolTipText = "Underline misspelled words in the compose box and offer suggestions on right-click. Remembered.";
            mnuSpell.Checked = cDockSettings.SpellCheck;
            mnuSpell.Click += delegate {
                bool blnOn = !cDockSettings.SpellCheck;
                string strProblem = null;
                try { cDockSettings.SaveSpellCheck(blnOn); } catch (Exception ex) { strProblem = ex.Message; }
                mnuSpell.Checked = blnOn;
                cSpellChecker.RaiseChanged();
                string strMsg = blnOn ? "Spelling is checked as you write." : "Spelling is not checked.";
                if (blnOn && !cSpellChecker.Available) strMsg = "Windows has no spell checker for this language here, so nothing is checked.";
                this.tslStatus.Text = strMsg + (strProblem == null ? "" : " Not remembered: " + strProblem);
            };
            mnuSettings.DropDownItems.Add(mnuSpell);
            // The Palette (Story 6846): try colors, bubbles and fonts, then save for all or one pane.
            ToolStripMenuItem mnuPalette = new ToolStripMenuItem("Pa&lette");
            mnuPalette.ToolTipText = "Try colors, bubbles and fonts with a live preview, then save them for all panes or one.";
            mnuPalette.Click += delegate { ShowPalette(null); };
            mnuSettings.DropDownItems.Add(mnuPalette);
            mnuSettings.DropDownItems.Add(BuildThemeMenu());
            mnuSettings.DropDownItems.Add(BuildBubbleStyleMenu());
            // Pane Theme: the current pane's own look, built fresh each time it opens.
            ToolStripMenuItem mnuPaneTheme = new ToolStripMenuItem("&Pane Theme");
            mnuPaneTheme.ToolTipText = "Give the current pane its own colors or bubbles, or let it follow the dock's.";
            mnuPaneTheme.DropDownItems.Add(new ToolStripMenuItem("..."));   // so the arrow shows
            mnuPaneTheme.DropDownOpening += delegate {
                Form pane = mPanes == null ? null : mPanes.CurrentPane();
                if (pane == null && this.MdiChildren != null && this.MdiChildren.Length == 1) pane = this.MdiChildren[0];
                FillPaneThemeMenu(mnuPaneTheme.DropDownItems, pane as fAgentAbsorbedTerminal);
            };
            mnuSettings.DropDownItems.Add(mnuPaneTheme);
            mnuSettings.DropDownItems.Add(new ToolStripSeparator());
            mnuSettings.DropDownItems.Add(mnuEdit);
            mnuSettings.DropDownItems.Add(mnuFolder);
            mnuSettings.DropDownItems.Add(new ToolStripSeparator());
            mnuSettings.DropDownItems.Add(mnuUpdate);
            msMenu.Items.Insert(msMenu.Items.IndexOf(mnuWindow) + 1, mnuSettings);
        }

        private ToolStripMenuItem mnuShowCompose;

        // Full Screen in the compose box (Story 6845): the pane area and its bar hide and the
        // box fills the dock. The terminals keep running, hidden, and Send still reaches them.
        // Released, the box goes back to its height and the panes are tiled again.
        private int mintComposeHeightBeforeFull = -1;
        private ToolStripStatusLabel mtslAgentState;

        private void SetComposeFullScreen(bool ablnFull) {
            MdiClient mdi = null;
            foreach (Control c in this.Controls) { if (c is MdiClient) mdi = (MdiClient)c; }
            this.SuspendLayout();
            if (ablnFull) {
                mintComposeHeightBeforeFull = mCompose.Height;
                if (mdi != null) mdi.Visible = false;
                if (mPanes != null) mPanes.ReTile();   // Story 7111: hidden terminals get a real size
                msplCompose.Visible = false;
                mCompose.Dock = DockStyle.Fill;
            } else {
                mCompose.Dock = DockStyle.Bottom;
                if (mintComposeHeightBeforeFull > 0) mCompose.Height = mintComposeHeightBeforeFull;
                msplCompose.Visible = mCompose.Visible;
                if (mdi != null) mdi.Visible = true;
                if (mPanes != null) mPanes.ReTile();   // Story 7111: back to the visible area
            }
            this.ResumeLayout(true);
            if (!ablnFull && mPanes != null) mPanes.ReTile();
            // Story 7095: Dock pressed in a single conversation ends it.
            if (!ablnFull && mblnSingle && !mblnSettingSingle) DockFromSingleConversation();
        }

        // Settings -> Compose Box Theme (Story 6845): every theme, the current one ticked.
        // Picking one paints the box at once and is remembered (agentdock.ini ComposeTheme).
        private ToolStripMenuItem BuildThemeMenu() {
            ToolStripMenuItem mnuTheme = new ToolStripMenuItem("Compose Box &Theme");
            mnuTheme.ToolTipText = "The colors of the compose box and its conversation bubbles. Remembered.";
            foreach (cComposeTheme t in cComposeTheme.All) {
                cComposeTheme theme = t;
                ToolStripMenuItem mi = new ToolStripMenuItem(theme.Name);
                mi.Checked = theme.Name == cDockSettings.ComposeTheme;
                mi.Click += delegate {
                    string strProblem = null;
                    try { cDockSettings.SaveComposeTheme(theme.Name); } catch (Exception ex) { strProblem = ex.Message; }
                    foreach (ToolStripItem o in mnuTheme.DropDownItems) {
                        ToolStripMenuItem m = o as ToolStripMenuItem;
                        if (m != null) m.Checked = m == mi;
                    }
                    cPaneThemes.RaiseChanged();
                    this.tslStatus.Text = "Compose box theme: " + theme.Name + " (panes with their own theme keep it)."
                        + (strProblem == null ? "" : " Not remembered: " + strProblem)
                        + (mCompose.Visible || mblnConversationPanes ? "" : " Turn on Show Compose Box to see it.");
                };
                mnuTheme.DropDownItems.Add(mi);
            }
            // The Palette can change the global look too: tick what is current each time it opens.
            mnuTheme.DropDownOpening += delegate {
                foreach (ToolStripItem o in mnuTheme.DropDownItems) {
                    ToolStripMenuItem m = o as ToolStripMenuItem;
                    if (m != null) m.Checked = m.Text == cDockSettings.ComposeTheme;
                }
            };
            return mnuTheme;
        }

        // Settings -> Bubble Style (Story 6846): how every pane's conversation draws its messages,
        // from Plain to Fancy, unless a pane has its own (Pane Theme). Remembered (BubbleStyle).
        private ToolStripMenuItem BuildBubbleStyleMenu() {
            ToolStripMenuItem mnuStyle = new ToolStripMenuItem("&Bubble Style");
            mnuStyle.ToolTipText = "How the conversation's messages look, from Plain to Fancy. Remembered.";
            foreach (cBubbleStyle s in cBubbleStyle.All) {
                cBubbleStyle style = s;
                ToolStripMenuItem mi = new ToolStripMenuItem(style.Name);
                mi.ToolTipText = style.Description;
                mi.Checked = style.Name == cDockSettings.BubbleStyle;
                mi.Click += delegate {
                    string strProblem = null;
                    try { cDockSettings.SaveBubbleStyle(style.Name); } catch (Exception ex) { strProblem = ex.Message; }
                    foreach (ToolStripItem o in mnuStyle.DropDownItems) {
                        ToolStripMenuItem m = o as ToolStripMenuItem;
                        if (m != null) m.Checked = m == mi;
                    }
                    cPaneThemes.RaiseChanged();
                    this.tslStatus.Text = "Bubble style: " + style.Name + ". " + style.Description
                        + (strProblem == null ? "" : " Not remembered: " + strProblem);
                };
                mnuStyle.DropDownItems.Add(mi);
            }
            mnuStyle.DropDownOpening += delegate {
                foreach (ToolStripItem o in mnuStyle.DropDownItems) {
                    ToolStripMenuItem m = o as ToolStripMenuItem;
                    if (m != null) m.Checked = m.Text == cDockSettings.BubbleStyle;
                }
            };
            return mnuStyle;
        }

        // Settings -> Show Compose Box: flips the setting, saves it and shows or hides the box at once.
        private void ToggleComposeBox() {
            bool blnShow = !cDockSettings.ShowComposeBox;
            string strProblem = null;
            try {
                cDockSettings.Save(cDockSettings.HidePaneTitleBars, cDockSettings.StartAsAdministrator, blnShow);
            } catch (Exception ex) {
                strProblem = ex.Message;
            }
            // Story 7017 (Tony: "If I check compose, then conversations should uncheck"): the two
            // are one or the other, so showing the box ends conversation panes.
            bool blnEnded = blnShow && mblnConversationPanes && EndConversationPanesForCompose();
            // Story 7095: and a single conversation, which leaves the box under the panes.
            bool blnEndedSingle = blnShow && mblnSingle;
            if (blnEndedSingle) EndSingleConversation();
            ApplyComposeBox(blnShow);
            this.tslStatus.Text = (blnShow ? "Compose box shown." : "Compose box hidden.")
                + (blnEnded ? " Conversation panes are off." : "")
                + (blnEndedSingle ? " Single conversation is off." : "")
                + (strProblem == null ? "" : " Not remembered: " + strProblem);
        }

        // Turns conversation panes off (and remembers it) because the compose box was turned on.
        private bool EndConversationPanesForCompose() {
            try { cDockSettings.SaveConversationPanes(false); } catch { /* not remembered, no harm */ }
            ApplyConversationPanes(false);
            return true;
        }

        private void ApplyComposeBox(bool ablnShow) {
            mnuShowCompose.Checked = ablnShow;
            // Conversation panes hide the dock's own box: the setting is kept for when they end.
            if (mblnConversationPanes || mblnSingle) return;
            if (mCompose.Visible == ablnShow) return;
            mCompose.SetShown(ablnShow);
            if (mPanes != null) mPanes.ReTile();
            if (ablnShow) mCompose.FocusPrompt();
        }

        private void ShowSettings() {
            bool blnWasHidden = cDockSettings.HidePaneTitleBars;
            bool blnWasAdmin  = cDockSettings.StartAsAdministrator;
            bool blnWasCompose = cDockSettings.ShowComposeBox;
            using (fSettings dlg = new fSettings(mstrBatPath)) {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
            }
            bool blnHide = cDockSettings.HidePaneTitleBars;
            if (blnHide != blnWasHidden) {
                foreach (Form f in this.MdiChildren) {
                    fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                    if (abs != null) abs.ApplyTitleBar(blnHide);
                }
                if (mPanes != null) mPanes.ReTile();
            }
            bool blnCompose = cDockSettings.ShowComposeBox;
            // Story 7017: the compose box and conversation panes are one or the other.
            if (blnCompose && !blnWasCompose && mblnConversationPanes) EndConversationPanesForCompose();
            if (blnCompose && !blnWasCompose && mblnSingle) EndSingleConversation();   // Story 7095
            if (blnCompose != blnWasCompose) ApplyComposeBox(blnCompose);
            this.tslStatus.Text = "Settings saved.";
            bool blnAdmin = cDockSettings.StartAsAdministrator;
            if (blnAdmin != blnWasAdmin) {
                ApplyAdminSetting();
                OfferRestartForAdminSetting(blnAdmin);
            }
        }

        // Settings -> Update Agent Dock (Story 6817). The exe cannot be replaced while it runs, so
        // the dock hands off to update.cmd and closes: the script waits for this process to end,
        // runs git pull, build.cmd, then starts the new dock. Open panes are released to the
        // desktop alive first, and the new dock is started with --absorb to take them back.
        private const string CNST_UPDATE_SCRIPT = "update.cmd";
        private const string CNST_RELAUNCH_ENV  = "AGENTDOCK_RELAUNCH_ARGS";

        // Update on request (Story 6826): tools\Update-RunningDock.ps1 posts this registered
        // message to the dock's window, so an agent that has just pushed a dock change can bring
        // the running dock up to date. It is the same update as the menu's, with no Yes / No.
        // Allowed through to a dock running as administrator, since the script usually is not.
        private const string CNST_UPDATE_MESSAGE = "AgentDock.UpdateNow";
        private static readonly int WM_AGENTDOCK_UPDATE = RegisterWindowMessage(CNST_UPDATE_MESSAGE);
        private const uint MSGFLT_ALLOW = 1;
        private const long CNST_UPDATE_RELEASE_ONLY = 1;

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            if (WM_AGENTDOCK_UPDATE != 0)
                ChangeWindowMessageFilterEx(this.Handle, (uint)WM_AGENTDOCK_UPDATE, MSGFLT_ALLOW, IntPtr.Zero);
        }

        protected override void WndProc(ref Message m) {
            if (WM_AGENTDOCK_UPDATE != 0 && m.Msg == WM_AGENTDOCK_UPDATE) {
                // wParam 1: release every pane to the desktop alive and close, nothing more. Sent
                // to every other dock when several run, so the one that updates takes all their
                // terminals back in. wParam 0: update (release, close, pull, build, absorb).
                // Not while a dialog of the dock's is open: the script sees the dock still
                // running and says so.
                bool blnReleaseOnly = m.WParam.ToInt64() == CNST_UPDATE_RELEASE_ONLY;
                if (this.Enabled) this.BeginInvoke(new MethodInvoker(delegate {
                    if (blnReleaseOnly) ReleaseAllPanesAndClose(); else UpdateAgentDock(false);
                }));
                return;
            }
            base.WndProc(ref m);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint msg, uint action, IntPtr pChangeFilterStruct);

        private void UpdateAgentDock() { UpdateAgentDock(true); }

        // This dock's version, as Help -> About shows it (1.0.N).
        private static string CurrentVersion() {
            Version v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "unknown" : v.ToString(3);
        }

        private void UpdateAgentDock(bool ablnAsk) {
            string strRoot   = Program.RepoRoot;
            string strScript = strRoot == null ? null : Path.Combine(strRoot, CNST_UPDATE_SCRIPT);
            if (strScript == null || !File.Exists(strScript)) {
                MessageBox.Show(this, "update.cmd was not found beside this Agent Dock, so it cannot update itself.",
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            int intPanes = (this.MdiChildren == null) ? 0 : this.MdiChildren.Length;
            DialogResult dr = !ablnAsk ? DialogResult.Yes : MessageBox.Show(this,
                "Update Agent Dock?\r\n\r\n"
                + "You are on version " + CurrentVersion() + ".\r\n\r\n"
                + "The dock closes, gets the newest version with git, builds it, and starts again. "
                + "A window shows the progress.\r\n\r\n"
                + (intPanes > 0
                    ? "Your " + intPanes + " open pane" + (intPanes == 1 ? "" : "s")
                      + " keep running: they go to the desktop and the new dock takes them back."
                    : "No panes are open."),
                "Agent Dock", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);
            if (dr != DialogResult.Yes) return;

            try {
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe",
                    "/c \"\"" + strScript + "\" " + Process.GetCurrentProcess().Id + "\"");
                psi.UseShellExecute  = false;
                psi.WorkingDirectory = strRoot;
                // Asked from outside, other docks may have released their panes for this one, so
                // the new dock always takes every terminal back in.
                psi.EnvironmentVariables[CNST_RELAUNCH_ENV] = RelaunchArgs(intPanes > 0 || !ablnAsk);
                Process.Start(psi);
            } catch (Exception ex) {
                MessageBox.Show(this, "Could not start the update:\r\n\r\n" + ex.Message,
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            ReleaseAllPanesAndClose();
        }

        // Every pane goes to the desktop alive (as Unparent All does), then the dock closes
        // without the terminate prompt -- there is nothing left to terminate.
        private void ReleaseAllPanesAndClose() {
            SaveLastPanes();
            mdicDraftsToRestore = null;   // whatever this dock has now is what goes over
            mstrDraftsWritten = null;     // write even when nothing changed, so the file is fresh
            SaveDrafts();
            List<fAgentAbsorbedTerminal> lst = new List<fAgentAbsorbedTerminal>();
            foreach (Form f in this.MdiChildren) {
                fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                if (abs != null) lst.Add(abs);
            }
            foreach (fAgentAbsorbedTerminal abs in lst) {
                abs.SuppressTerminateOnClose = true;
                abs.UnparentAndRestore();
                abs.Close();
            }
            mblnTerminateOnClose = true;
            this.Close();
        }

        // Become admin requests are always watched (Story 6817): admin panes are always available,
        // they are just never the default. Called once at load.
        private void ApplyAdminSetting() {
            if (mAdminSwap == null) {
                mAdminSwap = new cAdminSwap(this, mstrCwd, SpawnAdminResume, delegate(string s) { this.tslStatus.Text = s; });
            }
        }

        // After "Start the dock as administrator" changes: offer to restart at the new level now.
        private void OfferRestartForAdminSetting(bool ablnAdmin) {
            if (ablnAdmin == IsRunningElevated()) return;   // already running the way the setting asks
            int intPanes = (this.MdiChildren == null) ? 0 : this.MdiChildren.Length;
            DialogResult dr = MessageBox.Show(this,
                (ablnAdmin
                    ? "The dock will now start as administrator. Restart it as administrator now (Windows will ask)?"
                    : "The dock will now start with normal rights. Restart it with normal rights now?")
                + (intPanes > 0 ? "\r\n\r\nYour open panes keep running and come back into the restarted dock." : "")
                + "\r\n\r\nNo: it takes effect the next time the dock starts.",
                "Agent Dock", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (dr != DialogResult.Yes) return;
            RestartDock(ablnAdmin, null);
        }

        // Restarts the dock at the given level. Open panes go to the desktop alive; the new dock
        // waits for this one to close, then takes them back (--absorb). astrExtra: more arguments
        // for the new dock, such as --spawn-admin. False when the restart did not happen (Windows'
        // prompt declined), and this dock stays as it was.
        private bool RestartDock(bool ablnAdmin, string astrExtra) {
            int intPanes = (this.MdiChildren == null) ? 0 : this.MdiChildren.Length;
            string strArgs = (RelaunchArgs(intPanes > 0) + " --wait-pid " + Process.GetCurrentProcess().Id
                              + (String.IsNullOrEmpty(astrExtra) ? "" : " " + astrExtra)).Trim();
            try {
                // From an elevated dock a normal start goes through Explorer, so it really is normal.
                cPaneLauncher.Start(Application.ExecutablePath, strArgs, ablnAdmin);
            } catch (Exception ex) {
                MessageBox.Show(this, "The dock was not restarted:\r\n\r\n" + ex.Message,
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            ReleaseAllPanesAndClose();
            return true;
        }

        // The restarted dock gets the same --bat / --cwd this one was started with, plus
        // --absorb when panes were open.
        private static string RelaunchArgs(bool ablnAbsorb) {
            StringBuilder sb = new StringBuilder();
            string[] astr = Environment.GetCommandLineArgs();
            for (int i = 1; i < astr.Length; i++) {
                string a = astr[i];
                bool blnPair = (a == "--bat" || a == "-b" || a == "--cwd" || a == "-d");
                if (blnPair && i + 1 < astr.Length) {
                    sb.Append(a).Append(" \"").Append(astr[++i]).Append("\" ");
                }
            }
            if (ablnAbsorb) sb.Append("--absorb");
            return sb.ToString().Trim();
        }

        private void OpenConfigFolder() {
            string strFolder = cDockSettings.ConfigFolder;
            if (String.IsNullOrEmpty(strFolder)) {
                this.tslStatus.Text = "No config folder was found.";
                return;
            }
            try {
                Directory.CreateDirectory(strFolder);
                Process.Start("explorer.exe", "\"" + strFolder + "\"");
            } catch (Exception ex) {
                MessageBox.Show(this, "Could not open the config folder:\r\n\r\n" + ex.Message,
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // Story 7111 diagnostics: where an arrow, Esc or Enter pressed in the dock lands (the
        // control with the keyboard), to config\menu-log.txt.
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetFocus")]
        private static extern IntPtr GetFocusWindow();

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Up || k == Keys.Down || k == Keys.Escape || k == Keys.Enter) {
                IntPtr hFocus = GetFocusWindow();
                Control c = hFocus == IntPtr.Zero ? null : Control.FromHandle(hFocus);
                System.Text.StringBuilder sbClass = new System.Text.StringBuilder(128);
                if (hFocus != IntPtr.Zero) Win32.GetClassName(hFocus, sbClass, 128);
                cMenuLog.Write("DOCK KEY " + keyData + ", keyboard in " + (c != null ? c.GetType().Name : "window " + sbClass)
                    + (c != null && c.Parent != null ? " (in " + c.Parent.GetType().Name + ")" : ""));
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void CloseActivePane() {
            Form pane = mPanes.CurrentPane();
            if (pane == null && this.MdiChildren != null && this.MdiChildren.Length == 1)
                pane = this.MdiChildren[0];
            if (pane == null) {
                this.tslStatus.Text = (this.MdiChildren == null || this.MdiChildren.Length == 0)
                    ? "No pane to close."
                    : "Click inside a pane first, then close it.";
                return;
            }
            ClosePane(pane);
        }

        // Closes one pane after asking (Agents -> Close Active Pane, and Close pane on the compose
        // box's Send to list, Story 7111).
        private void ClosePane(Form pane) {
            if (pane == null || pane.IsDisposed) return;
            fAgentAbsorbedTerminal abs = pane as fAgentAbsorbedTerminal;
            bool blnEnds = abs == null || abs.IsOwnedSpawn;
            DialogResult dr = MessageBox.Show(this,
                "Close pane: " + pane.Text + "?\r\n\r\n"
                + (blnEnds ? "Its agent session ends. This cannot be undone."
                           : "The terminal goes back to the desktop, still running."),
                "Agent Dock", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (dr == DialogResult.Yes) pane.Close();
        }

        private void mnuAgentsCloseAndTerminate_Click(object sender, EventArgs e) {
            int intAbsorbed = 0;
            int intSpawned  = 0;
            if (this.MdiChildren != null) {
                foreach (Form f in this.MdiChildren) {
                    if (f is fAgentAbsorbedTerminal) intAbsorbed++;
                    else intSpawned++;
                }
            }
            int intTotal = intAbsorbed + intSpawned;
            if (intTotal == 0) { this.Close(); return; }

            string strMsg = "Close Agent Dock AND end every agent session?\n\n";
            if (intSpawned > 0)
                strMsg += intSpawned + " spawned pane" + (intSpawned == 1 ? "" : "s") + " will be terminated.\n";
            if (intAbsorbed > 0)
                strMsg += intAbsorbed + " absorbed terminal" + (intAbsorbed == 1 ? "" : "s")
                       + " will be closed (their sessions end).";

            if (MessageBox.Show(this, strMsg, "Agent Dock",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            mblnTerminateOnClose = true;
            this.Close();
        }

        // Release every pane back to the desktop, alive -- including owned-spawn
        // panes (we suppress their terminate-on-close so the cmd.exe + claude
        // tree survives). Then close the dock.
        private void mnuAgentsUnparentAll_Click(object sender, EventArgs e) {
            List<IntPtr> lstHwnds = new List<IntPtr>();
            if (this.MdiChildren != null) {
                List<fAgentAbsorbedTerminal> lst = new List<fAgentAbsorbedTerminal>();
                foreach (Form f in this.MdiChildren) {
                    fAgentAbsorbedTerminal abs = f as fAgentAbsorbedTerminal;
                    if (abs != null) lst.Add(abs);
                }
                foreach (fAgentAbsorbedTerminal abs in lst) {
                    lstHwnds.Add(abs.AbsorbedHwnd);
                    abs.SuppressTerminateOnClose = true;
                    abs.UnparentAndRestore();
                    abs.Close();
                }
            }
            UpdateStatus();
            if (lstHwnds.Count == 0) {
                MessageBox.Show(this, "No panes to release.",
                    "Agent Dock", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SnapToQuadrants(lstHwnds);

            // Unparent is the "I'm done" exit path. mblnTerminateOnClose tells
            // OnFormClosing to skip the confirm -- the user already committed
            // by choosing this menu item.
            mblnTerminateOnClose = true;
            this.Close();
        }

        private void SnapToQuadrants(List<IntPtr> ahwnd) {
            System.Drawing.Rectangle wa = Screen.FromControl(this).WorkingArea;
            int hw = wa.Width  / 2;
            int hh = wa.Height / 2;
            System.Drawing.Rectangle[] rects = new System.Drawing.Rectangle[] {
                new System.Drawing.Rectangle(wa.Left,      wa.Top,      hw, hh),
                new System.Drawing.Rectangle(wa.Left + hw, wa.Top,      hw, hh),
                new System.Drawing.Rectangle(wa.Left,      wa.Top + hh, hw, hh),
                new System.Drawing.Rectangle(wa.Left + hw, wa.Top + hh, hw, hh),
            };
            for (int i = 0; i < Math.Min(ahwnd.Count, 4); i++) {
                IntPtr h = ahwnd[i];
                if (h == IntPtr.Zero || !Win32.IsWindow(h)) continue;
                Win32.ShowWindow(h, Win32.SW_SHOWNORMAL);
                System.Drawing.Rectangle r = rects[i];
                Win32.SetWindowPos(h, IntPtr.Zero, r.X, r.Y, r.Width, r.Height,
                    Win32.SWP_SHOWWINDOW | Win32.SWP_NOZORDER);
                Win32.SetForegroundWindow(h);
            }
        }

        private void mnuWindowTileVertical_Click(object sender, EventArgs e) {
            mPanes.Tile(cPaneArranger.CNST_TILE_VERTICAL);
        }

        private void mnuWindowTileHorizontal_Click(object sender, EventArgs e) {
            mPanes.Tile(cPaneArranger.CNST_TILE_HORIZONTAL);
        }

        private void mnuWindowCascade_Click(object sender, EventArgs e) {
            mPanes.Tile(cPaneArranger.CNST_TILE_CASCADE);
        }

        private void mnuWindowQuadrantLayout_Click(object sender, EventArgs e) {
            mPanes.Tile(cPaneArranger.CNST_TILE_QUAD);
        }

        // -------------------------------------------------------------------
        // Help

        // Help -> Usage (Story 6817): docs\AgentDock.md in the Agent Dock folder, so the help
        // travels with the dock to any machine. It used to read a file on one machine only.
        private const string CNST_HELP_RELATIVE = @"docs\AgentDock.md";

        private static string HelpFilePath() {
            string strRoot = Program.RepoRoot;
            if (strRoot != null) return Path.Combine(strRoot, CNST_HELP_RELATIVE);
            return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), CNST_HELP_RELATIVE);
        }

        private void mnuHelpUsage_Click(object sender, EventArgs e) {
            string strFile = HelpFilePath();
            string strContent;
            try {
                if (!File.Exists(strFile)) {
                    MessageBox.Show(this,
                        "The help file was not found:\r\n\r\n" + strFile
                        + "\r\n\r\nIt comes with Agent Dock, in its docs folder. Get the newest "
                        + "version (Settings -> Update Agent Dock) or download it again.",
                        "Agent Dock - Help", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                strContent = File.ReadAllText(strFile);
            } catch (Exception ex) {
                MessageBox.Show(this,
                    "Could not read the help file:\r\n\r\n" + strFile + "\r\n\r\n" + ex.Message,
                    "Agent Dock - Help", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            using (fHelpViewer frm = new fHelpViewer("Help: Agent Dock", strContent)) {
                frm.ShowDialog(this);
            }
        }

        private void mnuHelpAbout_Click(object sender, EventArgs e) {
            System.Reflection.Assembly asm = System.Reflection.Assembly.GetExecutingAssembly();
            string strVersion = asm.GetName().Version.ToString(3);   // Major.Minor.Build -- Build rises with every commit (AssemblyInfo.cs)
            string strBuild   = "";
            try {
                strBuild = System.IO.File.GetLastWriteTime(asm.Location).ToString("yyyy-MM-dd HH:mm");
            } catch { }

            string strMsg =
                "Agent Dock\r\n"
              + "Version " + strVersion + "\r\n"
              + (strBuild.Length > 0 ? ("Built " + strBuild + "\r\n") : "")
              + "\r\n"
              + "Holds several AI agent terminals in one window.\r\n\r\n"
              + "Running now: " + (IsRunningElevated() ? "as administrator" : "with normal rights") + ".\r\n"
              + "Starts as administrator: " + (cDockSettings.StartAsAdministrator ? "yes" : "no") + " (Settings -> Agent Dock Settings).\r\n"
              + "Normal panes always start with normal rights. Admin panes say [ADMIN].\r\n\r\n"
              + ".NET Framework 4.8.\r\n\r\n"
              + "Press F1 or Help -> Usage for the menu reference.";

            MessageBox.Show(this, strMsg, "About Agent Dock",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}

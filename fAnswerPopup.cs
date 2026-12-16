using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // Popup Answer (Story 6828): the agent's most recent answer in a window of its own.
    //
    // Formatted (Story 6912, the ask: "a modal popup of the answer that is well-formatted for long
    // answers"): an answer opens drawn as a document -- headings, lists, tables, code -- by
    // cMarkdownHtml in a WebBrowser, in a reading column, with Smaller / Larger for the text size
    // (remembered). Edit Text switches to the editor you can click into, select, edit and copy
    // (see below); Formatted switches back and draws your edits. A prompt opened from
    // Run conversation opens as text, since it is usually opened to be changed and resent.
    //
    // Copy puts the selection on the clipboard, or the whole text (with any edits) when nothing is
    // selected. Nothing typed here goes anywhere else unless Resend is pressed. Closes with Close,
    // the X, or Escape. Escape asks first once the text has been changed.
    //
    // Sepia (Story 7034, Tony: "make the popup on compose pop up as a sepia modal, with a little
    // larger font by default"): the window wears Leonardo's sepia sheet (the Record View's palette:
    // paper, ink, rule, accent) whatever the Windows colors are, with a heading of what it holds,
    // and every font a step larger than the dock's own.
    //
    // Formatted text in the edit box too (asked for 2026-12-16: the popup "needs to display and resend
    // bullets as bullets, not dashes, and bold showing bold ... the modal needs to behave just as the
    // compose box and view does"): the text box is the compose box's own editor (cSpellTextBox, with
    // its formatting bar behind the "A" and spell check), loaded with SetMarkdown, and Resend sends
    // its Markdown, exactly what Send in the compose box sends. A text whose marks would not come
    // back the same (a code block, a table) loads as plain text, so nothing is ever changed by opening it.
    internal sealed class fAnswerPopup : Form {

        private const int CNST_BASE_TEXT_PX = 19;   // the page's text size at 100% and 96 dpi (was 16, Story 7034)

        // Leonardo's sepia sheet (LeonardoWeb .ed-rview / .ed-modal).
        private static readonly Color CLR_PAPER  = ColorTranslator.FromHtml("#F7F0DF");
        private static readonly Color CLR_INK    = ColorTranslator.FromHtml("#3B3323");
        private static readonly Color CLR_RULE   = ColorTranslator.FromHtml("#D8C9A6");
        private static readonly Color CLR_LABEL  = ColorTranslator.FromHtml("#6F6144");
        private static readonly Color CLR_FIELD  = ColorTranslator.FromHtml("#FFFDF7");
        private static readonly Color CLR_ACCENT = ColorTranslator.FromHtml("#9A6B2F");
        private static readonly Color CLR_BAND   = ColorTranslator.FromHtml("#F3EAD6");
        private static readonly Color CLR_HOVER  = ColorTranslator.FromHtml("#EFE4C8");

        private readonly cSpellTextBox txtAnswer = new cSpellTextBox();
        private readonly cFormatBar    barFormat;
        private readonly cFormatToggle togFormat = new cFormatToggle();
        private readonly Panel         pnlEdit   = new Panel();
        private readonly string        mstrText;   // the markdown the window was opened with
        private readonly WebBrowser wbView      = new WebBrowser();
        private readonly Button     btnCopy     = new Button();
        private readonly Button     btnClose    = new Button();
        private readonly Button     btnView     = new Button();
        private readonly Button     btnSmaller  = new Button();
        private readonly Button     btnLarger   = new Button();
        private readonly Label      lblStatus   = new Label();
        private readonly ContextMenuStrip mnuView = new ContextMenuStrip();
        private bool mblnEdited;
        private bool mblnFormatted;
        private bool mblnClosing;
        private int  mintRenders;     // guards against redrawing for ever if the page will not load
        private int  mintTextSize;    // percent

        public fAnswerPopup(string astrTitle, string astrAnswer) : this("Answer", astrTitle, astrAnswer) { }

        // astrKind heads the window: "Answer", or "Your prompt" for a prompt opened from Run
        // conversation (Story 6845). Answers open formatted, prompts as text.
        public fAnswerPopup(string astrKind, string astrTitle, string astrAnswer) {
            this.Text          = astrKind + " - " + astrTitle;
            this.StartPosition = FormStartPosition.CenterParent;
            this.MinimumSize   = new Size(420, 260);
            this.ShowInTaskbar = false;
            this.KeyPreview    = true;
            this.Icon          = null;
            this.ShowIcon      = false;
            this.BackColor     = CLR_PAPER;
            this.ForeColor     = CLR_INK;
            this.Font          = new Font("Segoe UI", 10.5F);   // a step up from the dock's 9 pt (Story 7034)

            // Long answers want room: most of the screen's height, a readable width. Sized from
            // the screen, never fixed pixels (the dock runs at 100% to 150% scaling).
            Rectangle rctWork = Screen.FromPoint(Cursor.Position).WorkingArea;
            this.Size = new Size(Math.Max(this.MinimumSize.Width, Math.Min(rctWork.Width - 40, (int)(rctWork.Width * 0.6))),
                                 Math.Max(this.MinimumSize.Height, (int)(rctWork.Height * 0.85)));

            mintTextSize  = cDockSettings.PopupTextSize;
            mblnFormatted = astrKind == "Answer";

            mstrText = (astrAnswer ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            cComposeTheme thmSepia = cComposeTheme.Named("Sepia");

            // The text goes in once the box has a window (OnShown): SetMarkdown formats only then.
            txtAnswer.Multiline     = true;
            txtAnswer.AcceptsTab    = true;
            txtAnswer.WordWrap      = true;
            txtAnswer.ScrollBars    = RichTextBoxScrollBars.Vertical;
            txtAnswer.Dock          = DockStyle.Fill;
            txtAnswer.Font          = new Font("Segoe UI", 12F);
            txtAnswer.BackColor     = CLR_FIELD;
            txtAnswer.ForeColor     = CLR_INK;
            txtAnswer.BorderStyle   = BorderStyle.None;
            txtAnswer.MenuTheme     = thmSepia;
            txtAnswer.TextChanged  += delegate { mblnEdited = true; };

            // The compose box's formatting bar, hidden until the small "A" in the lower right shows it.
            barFormat = new cFormatBar(txtAnswer);
            barFormat.ApplyTheme(thmSepia);
            togFormat.ApplyTheme(thmSepia);
            togFormat.Toggled += delegate { ShowFormatBar(!barFormat.Visible); };
            pnlEdit.Dock = DockStyle.Fill;
            pnlEdit.BackColor = CLR_FIELD;
            pnlEdit.Controls.Add(txtAnswer);
            pnlEdit.Controls.Add(barFormat);
            pnlEdit.Controls.Add(togFormat);
            pnlEdit.Resize += delegate { PlaceFormatToggle(); };

            wbView.Dock                           = DockStyle.Fill;
            wbView.AllowWebBrowserDrop            = false;
            wbView.ScriptErrorsSuppressed         = true;
            wbView.IsWebBrowserContextMenuEnabled = false;   // ours instead: no Refresh, no View Source
            wbView.WebBrowserShortcutsEnabled     = true;    // Ctrl+C, Ctrl+A, Ctrl+F
            wbView.Navigating        += OnNavigating;
            wbView.NewWindow         += delegate(object s, System.ComponentModel.CancelEventArgs e) { e.Cancel = true; };
            wbView.DocumentCompleted += OnDocumentCompleted;

            ToolStripMenuItem miCopy = new ToolStripMenuItem("&Copy");
            miCopy.Click += delegate { CopyAll(); };
            ToolStripMenuItem miSelectAll = new ToolStripMenuItem("Select &All");
            miSelectAll.Click += delegate { if (wbView.Document != null) wbView.Document.ExecCommand("SelectAll", false, null); };
            ToolStripMenuItem miEdit = new ToolStripMenuItem("&Edit Text");
            miEdit.Click += delegate { SetFormatted(false); };
            mnuView.Items.Add(miCopy);
            mnuView.Items.Add(miSelectAll);
            mnuView.Items.Add(new ToolStripSeparator());
            mnuView.Items.Add(miEdit);

            Panel pnlButtons = new Panel();
            pnlButtons.Dock      = DockStyle.Bottom;
            pnlButtons.Height    = this.Font.Height * 2 + 16;
            pnlButtons.Padding   = new Padding(8, 7, 8, 6);
            pnlButtons.BackColor = CLR_BAND;
            pnlButtons.Paint    += delegate(object s, PaintEventArgs e) {
                using (Pen pen = new Pen(CLR_RULE)) e.Graphics.DrawLine(pen, 0, 0, pnlButtons.Width, 0);
            };

            // The sheet's heading: what it holds, and from which pane, over a rule.
            Label lblHead = new Label();
            lblHead.Dock      = DockStyle.Top;
            lblHead.Text      = astrKind + ": " + astrTitle;
            lblHead.Font      = new Font("Segoe UI", 13F, FontStyle.Bold);
            lblHead.ForeColor = CLR_INK;
            lblHead.BackColor = CLR_PAPER;
            lblHead.AutoEllipsis = true;
            lblHead.TextAlign = ContentAlignment.MiddleLeft;
            lblHead.Padding   = new Padding(this.Font.Height, 0, this.Font.Height, 0);
            lblHead.Height    = lblHead.Font.Height * 2 + 4;
            lblHead.Paint    += delegate(object s, PaintEventArgs e) {
                using (Pen pen = new Pen(CLR_RULE)) e.Graphics.DrawLine(pen, 0, lblHead.Height - 1, lblHead.Width, lblHead.Height - 1);
            };

            SetUpButton(btnClose, "Close", "", delegate { this.Close(); });
            SetUpButton(btnCopy, "Copy", "Copy what is selected, or the whole text when nothing is.", delegate { CopyAll(); });

            // Resend (Story 6846, Tony: "I need to be able to modify the text and resend as a
            // prompt, so I need a resend button added to the modal"): the text as it is now, edits
            // and all, goes to the pane as a new prompt, and the window closes. Shown only when the
            // window was opened with somewhere to send to (Resend is set).
            SetUpButton(btnResend, "Resend", "Send this text, with your changes, to the pane as a new prompt.", delegate { ResendText(); });
            btnResend.Visible = false;

            SetUpButton(btnView, "Edit Text", "", delegate { SetFormatted(!mblnFormatted); });
            SetUpButton(btnSmaller, "Smaller", "Make the text smaller. Remembered for next time.", delegate { ChangeTextSize(-10); });
            SetUpButton(btnLarger, "Larger", "Make the text larger. Remembered for next time.", delegate { ChangeTextSize(10); });

            lblStatus.Dock      = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.ForeColor = CLR_LABEL;

            // Docking works from the last added inward, so the last added sits at the edge:
            // Smaller and Larger at the left, then View, Resend, Copy and Close at the right.
            btnSmaller.Dock = DockStyle.Left;
            btnLarger.Dock  = DockStyle.Left;
            pnlButtons.Controls.Add(lblStatus);
            pnlButtons.Controls.Add(btnLarger);
            pnlButtons.Controls.Add(Gap(DockStyle.Left));
            pnlButtons.Controls.Add(btnSmaller);
            pnlButtons.Controls.Add(btnView);
            pnlButtons.Controls.Add(Gap(DockStyle.Right));
            pnlButtons.Controls.Add(btnResend);
            pnlButtons.Controls.Add(Gap(DockStyle.Right));
            pnlButtons.Controls.Add(btnCopy);
            pnlButtons.Controls.Add(Gap(DockStyle.Right));
            pnlButtons.Controls.Add(btnClose);

            // The text box sits inside a margin of paper, so it reads as a field on the sheet.
            Panel pnlText = new Panel();
            pnlText.Dock      = DockStyle.Fill;
            pnlText.BackColor = CLR_PAPER;
            pnlText.Padding   = new Padding(this.Font.Height / 2);
            pnlText.Controls.Add(wbView);
            pnlText.Controls.Add(pnlEdit);

            this.Controls.Add(pnlText);
            this.Controls.Add(lblHead);
            this.Controls.Add(pnlButtons);
            this.CancelButton = null;   // Escape is handled below, so edits are not lost to it
        }

        private void SetUpButton(Button abtn, string astrText, string astrTip, EventHandler aevtClick) {
            abtn.Text  = astrText;
            abtn.Dock  = DockStyle.Right;
            abtn.Width = Math.Max(TextRenderer.MeasureText("Edit Text", this.Font).Width,
                                  TextRenderer.MeasureText(astrText, this.Font).Width) + this.Font.Height * 2;
            abtn.Click += aevtClick;
            abtn.FlatStyle = FlatStyle.Flat;
            abtn.FlatAppearance.BorderColor        = CLR_RULE;
            abtn.FlatAppearance.MouseOverBackColor = CLR_HOVER;
            abtn.FlatAppearance.MouseDownBackColor = CLR_RULE;
            abtn.BackColor = CLR_PAPER;
            abtn.ForeColor = CLR_INK;
            abtn.UseVisualStyleBackColor = false;
            if (astrTip.Length > 0) mtip.SetToolTip(abtn, astrTip);
        }

        private Panel Gap(DockStyle aeDock) {
            Panel pnl = new Panel();
            pnl.BackColor = CLR_BAND;
            pnl.Width = Math.Max(6, this.Font.Height / 2);
            pnl.Dock  = aeDock;
            return pnl;
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            txtAnswer.SetMarkdown(mstrText);
            SetFormatted(mblnFormatted);
            PlaceFormatToggle();
            mblnEdited = false;
        }

        private void ShowFormatBar(bool ablnOn) {
            barFormat.Visible = ablnOn;
            togFormat.On = ablnOn;
            PlaceFormatToggle();
            txtAnswer.Focus();
        }

        // The "A" sits in the lower right corner, left of the scroll bar, as in the compose box.
        private void PlaceFormatToggle() {
            int x = pnlEdit.ClientSize.Width - togFormat.Width - SystemInformation.VerticalScrollBarWidth - 4;
            int y = pnlEdit.ClientSize.Height - togFormat.Height - 3;
            togFormat.Location = new Point(Math.Max(0, x), Math.Max(0, y));
            barFormat.RightReserve = togFormat.Width + SystemInformation.VerticalScrollBarWidth + 8;
            togFormat.BringToFront();
        }

        // The text as the agent reads it: the marks for bold, lists and so on.
        private string MarkdownText() { return txtAnswer.Markdown; }

        // Formatted: the page. Not formatted: the text box. Switching to the page draws the text
        // as it is now, edits included.
        private void SetFormatted(bool ablnFormatted) {
            mblnFormatted = ablnFormatted;
            btnView.Text = ablnFormatted ? "Edit Text" : "Formatted";
            mtip.SetToolTip(btnView, ablnFormatted
                ? "Show the plain text, to select, change or resend it."
                : "Show the text formatted, with headings, lists and tables.");
            btnSmaller.Visible = ablnFormatted;
            btnLarger.Visible  = ablnFormatted;
            if (ablnFormatted) {
                Render();
                wbView.Visible    = true;
                pnlEdit.Visible   = false;
                wbView.Focus();
            } else {
                pnlEdit.Visible   = true;
                wbView.Visible    = false;
                txtAnswer.SelectionStart  = 0;
                txtAnswer.SelectionLength = 0;
                txtAnswer.Focus();
            }
        }

        private void Render() {
            mintRenders++;
            wbView.DocumentText = cMarkdownHtml.Page(MarkdownText(), CLR_PAPER, CLR_INK, CLR_ACCENT);
        }

        private void OnDocumentCompleted(object sender, WebBrowserDocumentCompletedEventArgs e) {
            HtmlDocument doc = wbView.Document;
            if (doc == null) return;
            // A refresh (F5) reloads an empty page: draw the answer again.
            if (doc.GetElementById("doc") == null) {
                if (mblnFormatted && mintRenders < 5) BeginInvoke((MethodInvoker)Render);
                return;
            }
            doc.ContextMenuShowing -= OnContextMenuShowing;
            doc.ContextMenuShowing += OnContextMenuShowing;
            ApplyTextSize();
        }

        private void OnContextMenuShowing(object sender, HtmlElementEventArgs e) {
            e.ReturnValue = false;
            mnuView.Show(wbView, wbView.PointToClient(Cursor.Position));
        }

        // Links open in the default browser, never inside the popup.
        private void OnNavigating(object sender, WebBrowserNavigatingEventArgs e) {
            string strUrl = e.Url == null ? "" : e.Url.ToString();
            if (strUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            if (strUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || strUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
                try { Process.Start(strUrl); }
                catch (Exception ex) { lblStatus.Text = "Could not open the link: " + ex.Message; }
            }
        }

        // The page's text size. The browser inside may or may not scale for the screen's
        // scaling (it depends on Windows and its settings), so it is measured: when the page is
        // about as wide in its own pixels as the window is in screen pixels, it is not scaling,
        // and the dock scales the text itself.
        private void ApplyTextSize() {
            HtmlDocument doc = wbView.Document;
            if (doc == null || doc.Body == null) return;
            float fltScreen = this.DeviceDpi / 96f;
            int intCssWidth = doc.Body.ClientRectangle.Width;
            bool blnBrowserScales = intCssWidth > 0 && wbView.ClientSize.Width / (float)intCssWidth > 1.15f;
            float fltScale = blnBrowserScales ? 1f : fltScreen;
            int intPx = Math.Max(8, (int)Math.Round(CNST_BASE_TEXT_PX * fltScale * mintTextSize / 100f));
            doc.Body.Style = "font-size:" + intPx + "px";
            lblStatus.Text = "Text size " + mintTextSize + "%";
        }

        private void ChangeTextSize(int aintStep) {
            mintTextSize = Math.Max(cDockSettings.CNST_POPUP_TEXT_MIN, Math.Min(cDockSettings.CNST_POPUP_TEXT_MAX, mintTextSize + aintStep));
            ApplyTextSize();
            try { cDockSettings.SavePopupTextSize(mintTextSize); }
            catch (Exception ex) { lblStatus.Text = "Text size not saved: " + ex.Message; }
            wbView.Focus();
        }

        // Escape, from the text box or the page. Keys meant for the page come through here too
        // (the browser's own key events cannot be trusted to reach the form), and Escape is
        // never passed on to the page.
        protected override bool ProcessCmdKey(ref Message amsg, Keys akeyData) {
            if (akeyData == Keys.Escape) {
                BeginInvoke((MethodInvoker)AskClose);
                return true;
            }
            return base.ProcessCmdKey(ref amsg, akeyData);
        }

        // Not modal (Story 7075, Tony: "is there a way for the popups to not be modal? ... while reading
        // the popup, also type back in the main area?"). The window belongs to the dock, so it stays in
        // front of it, but the dock and its compose box keep working while it is open. It opens where
        // the last one was this session (move or size it once and the next one follows); the first
        // one opens over the dock, kept above the compose box (aavoid) when there is room, so the box
        // stays in sight. Closing it disposes it.
        private static Rectangle mrctLast = Rectangle.Empty;

        public void ShowModeless(Form aowner, Control aavoid) {
            Rectangle rctWork = aowner != null ? Screen.FromControl(aowner).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea;
            this.StartPosition = FormStartPosition.Manual;
            if (!mrctLast.IsEmpty && rctWork.IntersectsWith(mrctLast)) {
                this.Bounds = mrctLast;
            } else {
                int intTop = rctWork.Top + 12;
                int intBottom = rctWork.Bottom - 12;
                if (aavoid != null && aavoid.Visible && aavoid.IsHandleCreated) {
                    int intAvoidTop = aavoid.PointToScreen(Point.Empty).Y - 8;
                    if (intAvoidTop - intTop >= this.MinimumSize.Height + 60) intBottom = Math.Min(intBottom, intAvoidTop);
                }
                int intHeight = Math.Max(this.MinimumSize.Height, Math.Min(this.Height, intBottom - intTop));
                Rectangle rctOwner = aowner != null ? aowner.Bounds : rctWork;
                int intLeft = rctOwner.X + (rctOwner.Width - this.Width) / 2;
                intLeft = Math.Max(rctWork.Left, Math.Min(intLeft, rctWork.Right - this.Width));
                this.Bounds = new Rectangle(intLeft, intTop, this.Width, intHeight);
            }
            this.FormClosed += delegate {
                if (this.WindowState == FormWindowState.Normal) mrctLast = this.Bounds;
            };
            if (aowner != null) this.Show(aowner); else this.Show();
        }

        private void AskClose() {
            if (mblnClosing || this.IsDisposed) return;
            mblnClosing = true;
            try {
                if (!mblnEdited || MessageBox.Show(this, "Close the answer? Your changes to it are not kept anywhere.",
                        "Agent Dock", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    this.Close();
            } finally {
                mblnClosing = false;
            }
        }

        private readonly Button  btnResend = new Button();
        private readonly ToolTip mtip      = new ToolTip();
        private Func<string, string> mfncResend;

        // Where Resend sends the text: returns null when it was sent, or why it could not be.
        // Setting it shows the Resend button.
        public Func<string, string> Resend {
            get { return mfncResend; }
            set { mfncResend = value; btnResend.Visible = value != null; }
        }

        private void ResendText() {
            if (mfncResend == null) return;
            string strText = MarkdownText().Trim();   // as the compose box's Send: the marks go too
            if (strText.Length == 0) { lblStatus.Text = "Nothing to send."; return; }
            string strProblem = mfncResend(strText);
            if (strProblem != null) { lblStatus.Text = "Not sent: " + strProblem; return; }
            mblnEdited = false;
            this.Close();
        }

        // The selection when there is one, else the whole text.
        private void CopyAll() {
            try {
                // The edit box copies as the compose box does: formatted, so it pastes formatted.
                if (!mblnFormatted) {
                    if (txtAnswer.TextLength == 0) return;
                    bool blnSel = txtAnswer.SelectionLength > 0;
                    if (txtAnswer.CopyRich(true) == null) lblStatus.Text = "Not copied: the clipboard is busy. Try again.";
                    else lblStatus.Text = blnSel ? "Copied the selection." : "Copied the whole text.";
                    txtAnswer.Focus();
                    return;
                }
                string strText = PageSelection();
                bool blnAll = String.IsNullOrEmpty(strText);
                if (blnAll) strText = MarkdownText();
                if (strText.Length == 0) return;
                Clipboard.SetText(strText);
                lblStatus.Text = blnAll ? "Copied the whole text." : "Copied the selection.";
            } catch (Exception ex) {
                lblStatus.Text = "Not copied: " + ex.Message;
            }
            if (mblnFormatted) wbView.Focus(); else txtAnswer.Focus();
        }

        // The text selected on the page, read through the browser's own document object, or ""
        // when nothing is selected.
        private string PageSelection() {
            try {
                if (wbView.Document == null) return "";
                object objDom = wbView.Document.DomDocument;
                object objSel = objDom.GetType().InvokeMember("selection", BindingFlags.GetProperty, null, objDom, null);
                if (objSel == null) return "";
                object objRange = objSel.GetType().InvokeMember("createRange", BindingFlags.InvokeMethod, null, objSel, null);
                if (objRange == null) return "";
                object objText = objRange.GetType().InvokeMember("text", BindingFlags.GetProperty, null, objRange, null);
                return objText as string ?? "";
            } catch (Exception) {
                return "";
            }
        }
    }
}

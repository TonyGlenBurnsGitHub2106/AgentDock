using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // Story 7096: the formatting toolbar of a compose box, the same set as Echo's notes: Bold, Italic,
    // Underline, Bullets, Numbers, Outdent, Indent, and </> to see the marks the agent is sent.
    // Round two (Tony: "As with notes, the formatting bar should default to hidden, but be showable when
    // needed"): like LeonardoWeb's notes (Story 6960), the bar starts hidden and a small faint "A" in the
    // text's lower right corner (cFormatToggle) shows it and hides it again. The keys work either way:
    // Ctrl+B, Ctrl+I, Ctrl+U, Ctrl+Shift+8 bullets, Ctrl+Shift+7 numbers, Tab / Shift+Tab on a list line.
    internal sealed class cFormatBar : Panel {

        // A button that never takes the keyboard from the text, so the selection stays put.
        private sealed class cBarButton : Button {
            public cBarButton() { SetStyle(ControlStyles.Selectable, false); }
        }

        private static readonly string GLYPH_BULLETS = new string((char)0x2022, 2);   // built so the source stays ASCII
        private static readonly string GLYPH_OUTDENT = ((char)0x21E4).ToString();
        private static readonly string GLYPH_INDENT  = ((char)0x21E5).ToString();

        private readonly cSpellTextBox mtxt;
        private readonly cBarButton btnBold      = new cBarButton();
        private readonly cBarButton btnItalic    = new cBarButton();
        private readonly cBarButton btnUnderline = new cBarButton();
        private readonly cBarButton btnBullets   = new cBarButton();
        private readonly cBarButton btnNumbers   = new cBarButton();
        private readonly cBarButton btnOutdent   = new cBarButton();
        private readonly cBarButton btnIndent    = new cBarButton();
        private readonly cBarButton btnMarks     = new cBarButton();
        private readonly ToolTip    tip          = new ToolTip();
        private cComposeTheme mTheme;

        // Room kept free at the right end for the "A" that shows and hides the bar.
        public int RightReserve { get; set; }

        public cFormatBar(cSpellTextBox atxt) {
            mtxt = atxt;
            this.Dock    = DockStyle.Bottom;
            this.Padding = new Padding(2, 2, 2, 2);
            this.Font    = new Font("Segoe UI", 9F);
            Add(btnBold,      "B",           "Bold (Ctrl+B)",                                      delegate { mtxt.ToggleBold(); });
            Add(btnItalic,    "I",           "Italic (Ctrl+I)",                                    delegate { mtxt.ToggleItalic(); });
            Add(btnUnderline, "U",           "Underline (Ctrl+U)",                                 delegate { mtxt.ToggleUnderline(); });
            Add(btnBullets,   GLYPH_BULLETS, "Bullets (Ctrl+Shift+8)",                             delegate { mtxt.ToggleList(cFmtPara.LIST_BULLET); });
            Add(btnNumbers,   "1.",          "Numbered list (Ctrl+Shift+7)",                       delegate { mtxt.ToggleList(cFmtPara.LIST_NUMBER); });
            Add(btnOutdent,   GLYPH_OUTDENT, "Outdent (Shift+Tab on a list line)",                 delegate { mtxt.OutdentLines(); });
            Add(btnIndent,    GLYPH_INDENT,  "Indent (Tab on a list line; a plain line becomes a bullet)", delegate { mtxt.IndentLines(); });
            Add(btnMarks,     "</>",         "Show the marks: the text exactly as the agent is sent it. Again to go back.",
                delegate { mtxt.ShowMarks = !mtxt.ShowMarks; });
            btnBold.Font      = new Font(this.Font, FontStyle.Bold);
            btnItalic.Font    = new Font("Georgia", 9F, FontStyle.Italic);
            btnUnderline.Font = new Font(this.Font, FontStyle.Underline);
            this.Height  = this.Font.Height + 10;
            this.Visible = false;                    // hidden until the "A" shows it
            mtxt.FormatChanged += Refresh2;
        }

        private void Add(cBarButton ab, string astrText, string astrTip, Action aact) {
            ab.Text        = astrText;
            ab.UseMnemonic = false;
            ab.TabStop     = false;
            ab.FlatStyle   = FlatStyle.Flat;
            ab.FlatAppearance.BorderSize = 0;
            ab.TextAlign   = ContentAlignment.MiddleCenter;
            ab.Margin      = new Padding(0);
            ab.Click      += delegate {
                if (mtxt.ReadOnly) return;
                aact();
                mtxt.Focus();
                Refresh2();
            };
            tip.SetToolTip(ab, astrTip);
            this.Controls.Add(ab);
        }

        // Laid out left to right, each as wide as its text (never fixed pixels: the dock is DPI aware).
        protected override void OnLayout(LayoutEventArgs levent) {
            base.OnLayout(levent);
            int x = this.Padding.Left;
            int h = Math.Max(10, this.ClientSize.Height - this.Padding.Vertical);
            foreach (Control c in new Control[] { btnBold, btnItalic, btnUnderline, btnBullets, btnNumbers, btnOutdent, btnIndent, btnMarks }) {
                int w = TextRenderer.MeasureText(c.Text, c.Font).Width + 14;
                w = Math.Max(w, h + 4);
                if (c == btnBullets || c == btnOutdent || c == btnMarks) x += 6;   // a little gap between the groups
                c.SetBounds(x, this.Padding.Top, w, h);
                x += w + 2;
            }
        }

        // The pressed look follows the selection: bold text shows Bold pressed, and so on.
        private void Refresh2() {
            if (this.IsDisposed || !this.Visible) return;
            bool blnMarks = mtxt.ShowMarks;
            foreach (Control c in new Control[] { btnBold, btnItalic, btnUnderline, btnBullets, btnNumbers, btnOutdent, btnIndent })
                c.Enabled = !blnMarks;
            int intList = blnMarks ? cFmtPara.LIST_NONE : mtxt.CaretList;
            Press(btnBold,      !blnMarks && mtxt.SelectionIsBold);
            Press(btnItalic,    !blnMarks && mtxt.SelectionIsItalic);
            Press(btnUnderline, !blnMarks && mtxt.SelectionIsUnderline);
            Press(btnBullets,   intList == cFmtPara.LIST_BULLET);
            Press(btnNumbers,   intList == cFmtPara.LIST_NUMBER);
            Press(btnOutdent,   false);
            Press(btnIndent,    false);
            Press(btnMarks,     blnMarks);
        }

        protected override void OnVisibleChanged(EventArgs e) {
            base.OnVisibleChanged(e);
            if (this.Visible) Refresh2();
        }

        private readonly Dictionary<Button, bool> mdicPressed = new Dictionary<Button, bool>();

        private void Press(Button ab, bool ablnOn) {
            mdicPressed[ab] = ablnOn;
            PaintButton(ab);
        }

        public void ApplyTheme(cComposeTheme aTheme) {
            mTheme = aTheme;
            bool blnSys = aTheme == null || aTheme.IsSystem;
            this.BackColor = blnSys ? SystemColors.Control : aTheme.InputBack;
            foreach (Control c in this.Controls) {
                Button b = c as Button;
                if (b != null) PaintButton(b);
            }
            Refresh2();
        }

        private void PaintButton(Button ab) {
            bool blnOn;
            mdicPressed.TryGetValue(ab, out blnOn);
            bool blnSys = mTheme == null || mTheme.IsSystem;
            Color clrBack = blnSys ? SystemColors.Control : mTheme.InputBack;
            Color clrFore = blnSys ? SystemColors.ControlText : mTheme.InputFore;
            Color clrOn   = blnSys ? SystemColors.ControlDark : Mix(mTheme.ButtonBack, mTheme.PromptEdge, 0.55);
            ab.BackColor = blnOn ? clrOn : clrBack;
            ab.ForeColor = clrFore;
            ab.FlatAppearance.MouseOverBackColor = blnSys ? SystemColors.ControlLight : Mix(clrBack, clrFore, 0.15);
            ab.FlatAppearance.MouseDownBackColor = blnSys ? SystemColors.ControlDark  : Mix(clrBack, clrFore, 0.30);
        }

        // a with w of b mixed in.
        internal static Color Mix(Color a, Color b, double w) {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * w), (int)(a.G + (b.G - a.G) * w), (int)(a.B + (b.B - a.B) * w));
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                mtxt.FormatChanged -= Refresh2;
                tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // The small faint "A" in the lower right corner of a compose box's text (LeonardoWeb's notes, Story 6960:
    // "some very small subtle icon"). A click shows the formatting bar, again hides it. It never takes the
    // keyboard, so the caret and the selection stay where they were.
    internal sealed class cFormatToggle : Control {

        private bool mblnOn, mblnHover;
        private cComposeTheme mTheme;
        private readonly ToolTip tip = new ToolTip();

        public event Action Toggled;

        public cFormatToggle() {
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            this.Font   = new Font("Segoe UI", 9F, FontStyle.Bold | FontStyle.Underline);
            int s = this.Font.Height + 4;
            this.Size   = new Size(s, s);
            this.Cursor = Cursors.Hand;
            tip.SetToolTip(this, "Show the formatting tools");
        }

        public bool On {
            get { return mblnOn; }
            set {
                mblnOn = value;
                tip.SetToolTip(this, value ? "Hide the formatting tools" : "Show the formatting tools");
                Invalidate();
            }
        }

        public void ApplyTheme(cComposeTheme aTheme) { mTheme = aTheme; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); mblnHover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); mblnHover = false; Invalidate(); }

        protected override void OnClick(EventArgs e) {
            base.OnClick(e);
            if (Toggled != null) Toggled();
        }

        protected override void OnPaint(PaintEventArgs e) {
            bool blnSys = mTheme == null || mTheme.IsSystem;
            Color clrBack = blnSys ? SystemColors.Window : mTheme.InputBack;
            Color clrFore = blnSys ? SystemColors.WindowText : mTheme.InputFore;
            bool blnStrong = mblnOn || mblnHover;
            // Faint until wanted: mixed most of the way into the background.
            Color clrText = blnStrong ? clrFore : cFormatBar.Mix(clrBack, clrFore, 0.40);
            e.Graphics.Clear(blnStrong ? cFormatBar.Mix(clrBack, clrFore, 0.10) : clrBack);
            if (blnStrong) {
                using (Pen pen = new Pen(cFormatBar.Mix(clrBack, clrFore, 0.35)))
                    e.Graphics.DrawRectangle(pen, 0, 0, this.Width - 1, this.Height - 1);
            }
            TextRenderer.DrawText(e.Graphics, "A", this.Font, this.ClientRectangle, clrText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }
    }
}

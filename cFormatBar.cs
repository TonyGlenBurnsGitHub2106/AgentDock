using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // Story 7096: the formatting toolbar over a compose box's text, the same set as Echo's notes:
    // Bold, Italic, Bullets, Numbers, Outdent, Indent, and </> to see the marks the agent is sent.
    // The keys work with or without it: Ctrl+B, Ctrl+I, Ctrl+Shift+8 bullets, Ctrl+Shift+7 numbers,
    // Tab / Shift+Tab on a list line. Settings -> Formatting Bar shows or hides it in every box.
    internal sealed class cFormatBar : Panel {

        // A button that never takes the keyboard from the text, so the selection stays put.
        private sealed class cBarButton : Button {
            public cBarButton() { SetStyle(ControlStyles.Selectable, false); }
        }

        private const string GLYPH_BULLETS = "\u2022\u2022";   // escapes keep the source ASCII
        private const string GLYPH_OUTDENT = "\u21E4";
        private const string GLYPH_INDENT  = "\u21E5";

        private readonly cSpellTextBox mtxt;
        private readonly cBarButton btnBold    = new cBarButton();
        private readonly cBarButton btnItalic  = new cBarButton();
        private readonly cBarButton btnBullets = new cBarButton();
        private readonly cBarButton btnNumbers = new cBarButton();
        private readonly cBarButton btnOutdent = new cBarButton();
        private readonly cBarButton btnIndent  = new cBarButton();
        private readonly cBarButton btnMarks   = new cBarButton();
        private readonly ToolTip    tip        = new ToolTip();
        private cComposeTheme mTheme;

        // Every bar follows Settings -> Formatting Bar at once.
        public static event Action SettingChanged;
        public static void RaiseSettingChanged() { if (SettingChanged != null) SettingChanged(); }

        // Raised with the height the bar added (or took away, negative) when the setting moved it.
        public event Action<int> HeightChanged;

        public cFormatBar(cSpellTextBox atxt) {
            mtxt = atxt;
            this.Dock    = DockStyle.Top;
            this.Padding = new Padding(2, 2, 2, 2);
            this.Font    = new Font("Segoe UI", 9F);
            Add(btnBold,    "B",           "Bold (Ctrl+B)",                                      delegate { mtxt.ToggleBold(); });
            Add(btnItalic,  "I",           "Italic (Ctrl+I)",                                    delegate { mtxt.ToggleItalic(); });
            Add(btnBullets, GLYPH_BULLETS, "Bullets (Ctrl+Shift+8)",                             delegate { mtxt.ToggleList(cFmtPara.LIST_BULLET); });
            Add(btnNumbers, "1.",          "Numbered list (Ctrl+Shift+7)",                       delegate { mtxt.ToggleList(cFmtPara.LIST_NUMBER); });
            Add(btnOutdent, GLYPH_OUTDENT, "Outdent (Shift+Tab on a list line)",                 delegate { mtxt.OutdentLines(); });
            Add(btnIndent,  GLYPH_INDENT,  "Indent (Tab on a list line; a plain line becomes a bullet)", delegate { mtxt.IndentLines(); });
            Add(btnMarks,   "</>",         "Show the marks: the text exactly as the agent is sent it. Again to go back.",
                delegate { mtxt.ShowMarks = !mtxt.ShowMarks; });
            btnBold.Font   = new Font(this.Font, FontStyle.Bold);
            btnItalic.Font = new Font("Georgia", 9F, FontStyle.Italic);
            this.Height = this.Font.Height + 10;
            mtxt.FormatChanged += Refresh2;
            SettingChanged     += ApplySetting;
            this.Visible = SettingOn();
        }

        private static bool SettingOn() {
            try { return cDockSettings.FormatBar; } catch (Exception) { return true; }
        }

        private void Add(cBarButton ab, string astrText, string astrTip, Action aact) {
            ab.Text      = astrText;
            ab.UseMnemonic = false;
            ab.TabStop   = false;
            ab.FlatStyle = FlatStyle.Flat;
            ab.FlatAppearance.BorderSize = 0;
            ab.TextAlign = ContentAlignment.MiddleCenter;
            ab.Margin    = new Padding(0);
            ab.Click    += delegate {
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
            foreach (Control c in new Control[] { btnBold, btnItalic, btnBullets, btnNumbers, btnOutdent, btnIndent, btnMarks }) {
                int w = TextRenderer.MeasureText(c.Text, c.Font).Width + 14;
                w = Math.Max(w, h + 4);
                if (c == btnBullets || c == btnOutdent || c == btnMarks) x += 6;   // a little gap between the groups
                c.SetBounds(x, this.Padding.Top, w, h);
                x += w + 2;
            }
        }

        private void ApplySetting() {
            if (this.IsDisposed) return;
            bool blnOn = SettingOn();
            if (blnOn == this.Visible) return;
            this.Visible = blnOn;
            if (HeightChanged != null) HeightChanged(blnOn ? this.Height : -this.Height);
        }

        // The pressed look follows the selection: bold text shows Bold pressed, and so on.
        private void Refresh2() {
            if (this.IsDisposed || !this.Visible) return;
            bool blnMarks = mtxt.ShowMarks;
            foreach (Control c in new Control[] { btnBold, btnItalic, btnBullets, btnNumbers, btnOutdent, btnIndent })
                c.Enabled = !blnMarks;
            int intList = blnMarks ? cFmtPara.LIST_NONE : mtxt.CaretList;
            Press(btnBold,    !blnMarks && mtxt.SelectionIsBold);
            Press(btnItalic,  !blnMarks && mtxt.SelectionIsItalic);
            Press(btnBullets, intList == cFmtPara.LIST_BULLET);
            Press(btnNumbers, intList == cFmtPara.LIST_NUMBER);
            Press(btnOutdent, false);
            Press(btnIndent,  false);
            Press(btnMarks,   blnMarks);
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
        private static Color Mix(Color a, Color b, double w) {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * w), (int)(a.G + (b.G - a.G) * w), (int)(a.B + (b.B - a.B) * w));
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                SettingChanged     -= ApplySetting;
                mtxt.FormatChanged -= Refresh2;
                tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

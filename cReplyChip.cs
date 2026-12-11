using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AgentDockStandalone {

    // The strip over the compose box's text while you reply to a message (Story 7075). It holds what
    // you are replying to, apart from what you type: an offset bubble with a bar in the speaker's
    // color, "Replying to the agent" (or "Coming back to your prompt"), two lines of the message, and
    // an X that drops the reply. A hook from its corner points down at the text box, so the two read
    // as one message. Hidden when there is no reply. Hover shows more of the message.
    internal sealed class cReplyChip : Panel {

        private string mstrQuote = "";
        private bool mblnFromAnswer;
        private cComposeTheme mTheme = cComposeTheme.Named(cComposeTheme.CNST_DEFAULT);
        private readonly Font mfntHead = new Font("Segoe UI", 8.25F, FontStyle.Bold);
        private readonly Font mfntText = new Font("Segoe UI", 9F);
        private readonly ToolTip mtip = new ToolTip();
        private Rectangle mrctX;
        private bool mblnHoverX;

        private const int CNST_INDENT = 22;   // the offset: the strip sits in from the left, past the hook
        private const int CNST_PAD    = 7;

        // Raised when the X is clicked.
        public event EventHandler Dropped;

        public cReplyChip() {
            this.DoubleBuffered = true;
            this.Visible = false;
            this.Cursor = Cursors.Default;
            mtip.InitialDelay = 400;
            mtip.AutoPopDelay = 20000;
        }

        public bool HasQuote { get { return mstrQuote.Length > 0; } }
        public string Quote { get { return mstrQuote; } }
        public bool FromAnswer { get { return mblnFromAnswer; } }

        public void SetQuote(string astrQuote, bool ablnFromAnswer) {
            mstrQuote = (astrQuote ?? "").Trim();
            mblnFromAnswer = ablnFromAnswer;
            this.Height = Measure();
            mtip.SetToolTip(this, cReplyQuote.Snippet(mstrQuote, 14, 900));
            this.Visible = mstrQuote.Length > 0;
            Invalidate();
        }

        public void ClearQuote() {
            mstrQuote = "";
            this.Visible = false;
        }

        public void ApplyTheme(cComposeTheme aTheme) {
            if (aTheme != null) mTheme = aTheme;
            this.BackColor = mTheme.IsSystem ? SystemColors.Window : mTheme.InputBack;
            Invalidate();
        }

        // The height for two lines of the message and the heading, from the fonts (never fixed
        // pixels: the dock runs at 100% to 150% scaling).
        private int Measure() {
            return 6 + CNST_PAD + mfntHead.Height + 2 + 2 * mfntText.Height + CNST_PAD + 6;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            if (mstrQuote.Length == 0) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color clrBack = this.BackColor;
            Color clrEdge = mblnFromAnswer ? mTheme.AnswerEdge : mTheme.PromptEdge;
            Color clrFill = Blend(mblnFromAnswer ? mTheme.AnswerFill : mTheme.PromptFill, clrBack, 0.70);
            Color clrText = Blend(mblnFromAnswer ? mTheme.AnswerText : mTheme.PromptText, clrFill, 0.72);
            Color clrHead = Blend(clrEdge, clrText, 0.55);

            Rectangle rc = new Rectangle(CNST_INDENT, 6, Math.Max(40, this.ClientSize.Width - CNST_INDENT - 8), this.ClientSize.Height - 10);
            // The hook: from the strip's left edge, round and down to the text box below.
            using (Pen penHook = new Pen(Blend(clrEdge, clrBack, 0.6), 2F)) {
                int xHook = 10;
                int yMid = rc.Y + rc.Height / 2;
                using (GraphicsPath gp = new GraphicsPath()) {
                    gp.AddLine(rc.X - 2, yMid, xHook + 6, yMid);
                    gp.AddArc(xHook, yMid, 12, 12, 270, -90);
                    gp.AddLine(xHook, yMid + 6, xHook, this.ClientSize.Height);
                    g.DrawPath(penHook, gp);
                }
            }
            using (GraphicsPath gp = Rounded(rc, 8))
            using (SolidBrush br = new SolidBrush(clrFill))
            using (Pen pen = new Pen(Blend(clrEdge, clrBack, 0.45)))
            {
                g.FillPath(br, gp);
                g.DrawPath(pen, gp);
            }
            using (SolidBrush brBar = new SolidBrush(clrEdge))
                g.FillRectangle(brBar, rc.X + 1, rc.Y + 5, 3, rc.Height - 10);

            int xText = rc.X + CNST_PAD + 6;
            int intX = mfntHead.Height + 4;
            mrctX = new Rectangle(rc.Right - intX - 6, rc.Y + 6, intX, intX);
            int wText = Math.Max(20, mrctX.X - 6 - xText);
            string strHead = mblnFromAnswer ? "Replying to the agent" : "Coming back to your prompt";
            TextRenderer.DrawText(g, strHead, mfntHead, new Point(xText, rc.Y + CNST_PAD - 1), clrHead, TextFormatFlags.NoPrefix);
            Rectangle rcText = new Rectangle(xText, rc.Y + CNST_PAD + mfntHead.Height + 1, wText, 2 * mfntText.Height + 2);
            TextRenderer.DrawText(g, cReplyQuote.Snippet(mstrQuote, 2, 400), mfntText, rcText, clrText,
                TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl);

            // The X: a soft circle under the pointer.
            if (mblnHoverX) using (SolidBrush brX = new SolidBrush(Blend(clrEdge, clrFill, 0.25))) g.FillEllipse(brX, mrctX);
            using (Pen penX = new Pen(mblnHoverX ? clrEdge : clrText, 1.6F)) {
                int d = mrctX.Width / 4;
                g.DrawLine(penX, mrctX.X + d, mrctX.Y + d, mrctX.Right - d, mrctX.Bottom - d);
                g.DrawLine(penX, mrctX.Right - d, mrctX.Y + d, mrctX.X + d, mrctX.Bottom - d);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            bool bln = mrctX.Contains(e.Location);
            if (bln != mblnHoverX) { mblnHoverX = bln; this.Cursor = bln ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) {
            base.OnMouseLeave(e);
            if (mblnHoverX) { mblnHoverX = false; this.Cursor = Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e) {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left && mrctX.Contains(e.Location) && Dropped != null) Dropped(this, EventArgs.Empty);
        }

        private static GraphicsPath Rounded(Rectangle r, int aintRadius) {
            GraphicsPath gp = new GraphicsPath();
            int d = Math.Max(1, Math.Min(aintRadius * 2, Math.Min(r.Width, r.Height)));
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        private static Color Blend(Color a, Color b, double aWeightOfA) {
            double w = Math.Max(0, Math.Min(1, aWeightOfA));
            return Color.FromArgb(
                (int)Math.Round(a.R * w + b.R * (1 - w)),
                (int)Math.Round(a.G * w + b.G * (1 - w)),
                (int)Math.Round(a.B * w + b.B * (1 - w)));
        }

        protected override void Dispose(bool ablnDisposing) {
            if (ablnDisposing) { mfntHead.Dispose(); mfntText.Dispose(); mtip.Dispose(); }
            base.Dispose(ablnDisposing);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Text;

namespace AgentDockStandalone {

    // A reply to an earlier message (Story 6854, reshaped by Story 7075). Tony: "when we reply, it
    // puts the text in the next message. Instead could we have a snippet of the text in some kind of
    // offset bubble linked to the next message, but still keep what we are replying to separate from
    // the response?"
    //
    // The AGENT still gets one prompt holding both, in the shape every agent reads (a line saying
    // whose words they are, each quoted line behind "> ", then the reply), because the agent needs
    // to know what you are answering. Only the dock keeps them apart: the compose box shows the
    // quote in its own strip above your typing (cReplyChip), and the conversation draws a prompt in
    // this shape as a small offset quote bubble linked to your reply (cConversationView). Prompts sent
    // with the older Reply (Story 6854) have the same shape, so they are drawn the new way too.
    internal static class cReplyQuote {

        public const string CNST_FROM_ANSWER = "Replying to this, from your earlier answer:";
        public const string CNST_FROM_PROMPT = "Coming back to this, from my earlier prompt:";

        // The prompt the agent gets: the quote, then the reply under it.
        public static string Build(string astrQuote, bool ablnFromAnswer, string astrReply) {
            string strBody = Normal(astrQuote).Trim('\n');
            StringBuilder sb = new StringBuilder();
            sb.Append(ablnFromAnswer ? CNST_FROM_ANSWER : CNST_FROM_PROMPT);
            foreach (string strLine in strBody.Split('\n')) {
                string s = strLine.TrimEnd();
                sb.Append("\r\n").Append(s.Length == 0 ? ">" : "> " + s);
            }
            sb.Append("\r\n").Append((astrReply ?? "").Trim('\r', '\n'));
            return sb.ToString();
        }

        // Splits a prompt in that shape. False (and the outs empty) for any other prompt, and for a
        // quote with nothing written under it (that one is shown whole, as it was sent).
        public static bool TrySplit(string astrText, out string astrQuote, out bool ablnFromAnswer, out string astrReply) {
            astrQuote = ""; astrReply = ""; ablnFromAnswer = false;
            string s = Normal(astrText).TrimStart('\n', ' ');
            bool blnAnswer;
            if (s.StartsWith(CNST_FROM_ANSWER, StringComparison.Ordinal)) blnAnswer = true;
            else if (s.StartsWith(CNST_FROM_PROMPT, StringComparison.Ordinal)) blnAnswer = false;
            else return false;
            string[] astrLines = s.Split('\n');
            List<string> lstQuote = new List<string>();
            int i = 1;
            for (; i < astrLines.Length; i++) {
                string strLine = astrLines[i];
                if (strLine == ">") { lstQuote.Add(""); continue; }
                if (strLine.StartsWith("> ", StringComparison.Ordinal)) { lstQuote.Add(strLine.Substring(2)); continue; }
                break;
            }
            if (lstQuote.Count == 0) return false;
            StringBuilder sbReply = new StringBuilder();
            for (int j = i; j < astrLines.Length; j++) {
                if (j > i) sbReply.Append('\n');
                sbReply.Append(astrLines[j]);
            }
            string strReply = sbReply.ToString().Trim('\n', ' ');
            if (strReply.Length == 0) return false;
            astrQuote = String.Join("\n", lstQuote.ToArray()).Trim('\n');
            astrReply = strReply;
            ablnFromAnswer = blnAnswer;
            return true;
        }

        // A short piece of the quote for a strip or a bubble: up to aintLines lines and aintChars
        // characters, with "..." when cut.
        public static string Snippet(string astrQuote, int aintLines, int aintChars) {
            string s = Normal(astrQuote).Trim('\n', ' ');
            bool blnCut = false;
            string[] astrLines = s.Split('\n');
            List<string> lst = new List<string>();
            foreach (string strLine in astrLines) {
                string t = strLine.Trim();
                if (t.Length == 0) continue;
                if (lst.Count >= aintLines) { blnCut = true; break; }
                lst.Add(t);
            }
            string strOut = String.Join("\n", lst.ToArray());
            if (strOut.Length > aintChars) { strOut = strOut.Substring(0, aintChars).TrimEnd(); blnCut = true; }
            if (blnCut) strOut += " ...";
            return strOut.Replace("\n", "\r\n");
        }

        private static string Normal(string astr) {
            return (astr ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        }
    }
}

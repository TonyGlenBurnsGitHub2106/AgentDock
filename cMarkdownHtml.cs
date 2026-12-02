using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentDockStandalone {

    // Turns an agent's answer (markdown, as Claude Code and Copilot both write) into an HTML page
    // for the formatted answer popup (Story 6912). Covers what agents actually write: headings,
    // paragraphs, bullet and numbered lists (nested by indent), tables, code blocks, quotes,
    // rules, bold, italic, inline code and links. Anything it does not know shows as plain text,
    // so nothing is ever lost. Every character above 127 goes out as a numeric entity, so the page
    // is pure ASCII whatever the answer holds. No library: C# 5, built by build.cmd.
    internal static class cMarkdownHtml {

        private const char CNST_HOLD = '\x01';   // marks a held-aside piece of inline HTML

        private static readonly Regex mrxHeading  = new Regex(@"^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$");
        private static readonly Regex mrxRule     = new Regex(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$");
        private static readonly Regex mrxFence    = new Regex(@"^\s*(```+|~~~+)\s*(\S*)");
        private static readonly Regex mrxListItem = new Regex(@"^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$");
        private static readonly Regex mrxQuote    = new Regex(@"^\s{0,3}>\s?(.*)$");
        private static readonly Regex mrxTableSep = new Regex(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$");
        private static readonly Regex mrxCode     = new Regex(@"(`+)(.+?)\1");
        private static readonly Regex mrxLink     = new Regex(@"\[([^\]\n]+)\]\((https?://[^)\s]+)\)");
        // Runs on escaped text, so a quote or bracket after the address reads &quot; / &gt;: stop there.
        private static readonly Regex mrxBareUrl  = new Regex(@"https?://(?:(?!&quot;|&lt;|&gt;)[^\s'\x01])*(?:(?!&quot;|&lt;|&gt;)[^\s'\x01.,;:!?)\]])");
        private static readonly Regex mrxBold     = new Regex(@"\*\*(?=\S)(.+?)(?<=\S)\*\*|__(?=\S)(.+?)(?<=\S)__");
        private static readonly Regex mrxItalic   = new Regex(@"(?<![*\w])\*(?=\S)([^*\n]+?)(?<=\S)\*(?![*\w])|(?<![_\w])_(?=\S)([^_\n]+?)(?<=\S)_(?![_\w])");
        private static readonly Regex mrxHold     = new Regex("\x01(\\d+)\x01");

        // The whole page: astrTitle in the head only, the answer as the body.
        public static string Page(string astrMarkdown, Color aclrBack, Color aclrText, Color aclrAccent) {
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\">");
            sb.Append("<meta charset=\"utf-8\"><style>");
            sb.Append(Css(aclrBack, aclrText, aclrAccent));
            sb.Append("</style></head><body><div class=\"doc\" id=\"doc\">");
            sb.Append(Body(astrMarkdown));
            sb.Append("</div></body></html>");
            return sb.ToString();
        }

        // The answer as an HTML fragment.
        public static string Body(string astrMarkdown) {
            string strText = (astrMarkdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
            List<string> lst = new List<string>(strText.Split('\n'));
            StringBuilder sb = new StringBuilder();
            Blocks(lst, sb);
            return sb.ToString();
        }

        // ------------------------------------------------------------------ blocks

        private static void Blocks(List<string> alstLines, StringBuilder sb) {
            List<string> lstPara = new List<string>();
            int i = 0;
            while (i < alstLines.Count) {
                string strLine = alstLines[i];
                if (strLine.Trim().Length == 0) { FlushPara(lstPara, sb); i++; continue; }

                Match m = mrxFence.Match(strLine);
                if (m.Success) {
                    FlushPara(lstPara, sb);
                    string strMark = m.Groups[1].Value;
                    StringBuilder sbCode = new StringBuilder();
                    i++;
                    while (i < alstLines.Count && !alstLines[i].Trim().StartsWith(strMark)) {
                        if (sbCode.Length > 0) sbCode.Append('\n');
                        sbCode.Append(alstLines[i]);
                        i++;
                    }
                    i++;   // the closing fence (or the end)
                    sb.Append("<pre><code>").Append(Esc(sbCode.ToString())).Append("</code></pre>\n");
                    continue;
                }

                m = mrxHeading.Match(strLine);
                if (m.Success) {
                    FlushPara(lstPara, sb);
                    string strLevel = m.Groups[1].Value.Length.ToString();
                    sb.Append("<h").Append(strLevel).Append('>').Append(Inline(m.Groups[2].Value))
                      .Append("</h").Append(strLevel).Append(">\n");
                    i++;
                    continue;
                }

                if (mrxRule.IsMatch(strLine)) {
                    FlushPara(lstPara, sb);
                    sb.Append("<hr>\n");
                    i++;
                    continue;
                }

                if (strLine.IndexOf('|') >= 0 && i + 1 < alstLines.Count && mrxTableSep.IsMatch(alstLines[i + 1])
                        && alstLines[i + 1].IndexOf('-') >= 0) {
                    FlushPara(lstPara, sb);
                    i = Table(alstLines, i, sb);
                    continue;
                }

                if (mrxQuote.IsMatch(strLine)) {
                    FlushPara(lstPara, sb);
                    List<string> lstQuote = new List<string>();
                    while (i < alstLines.Count && alstLines[i].Trim().Length > 0) {
                        Match mq = mrxQuote.Match(alstLines[i]);
                        lstQuote.Add(mq.Success ? mq.Groups[1].Value : alstLines[i]);
                        i++;
                    }
                    sb.Append("<blockquote>");
                    Blocks(lstQuote, sb);
                    sb.Append("</blockquote>\n");
                    continue;
                }

                if (mrxListItem.IsMatch(strLine)) {
                    FlushPara(lstPara, sb);
                    i = List(alstLines, i, sb);
                    continue;
                }

                lstPara.Add(strLine);
                i++;
            }
            FlushPara(lstPara, sb);
        }

        private static void FlushPara(List<string> alstPara, StringBuilder sb) {
            if (alstPara.Count == 0) return;
            StringBuilder sbText = new StringBuilder();
            for (int i = 0; i < alstPara.Count; i++) {
                string strLine = alstPara[i];
                bool blnBreak = strLine.EndsWith("  ") || strLine.EndsWith("\\");
                sbText.Append(Inline(strLine.Trim().TrimEnd('\\')));
                if (i < alstPara.Count - 1) sbText.Append(blnBreak ? "<br>\n" : "\n");
            }
            sb.Append("<p>").Append(sbText.ToString()).Append("</p>\n");
            alstPara.Clear();
        }

        // A list starting at aintStart; returns the first line after it. Items at the first item's
        // indent belong to this list; deeper lines belong to the item above them (nested lists,
        // continued text), rendered again as blocks.
        private static int List(List<string> alstLines, int aintStart, StringBuilder sb) {
            Match mFirst = mrxListItem.Match(alstLines[aintStart]);
            int intIndent = mFirst.Groups[1].Value.Length;
            bool blnOrdered = Char.IsDigit(mFirst.Groups[2].Value[0]);
            if (blnOrdered) {
                string strNum = mFirst.Groups[2].Value.TrimEnd('.', ')');
                sb.Append(strNum == "1" ? "<ol>\n" : "<ol start=\"" + Esc(strNum) + "\">\n");
            } else {
                sb.Append("<ul>\n");
            }

            int i = aintStart;
            while (i < alstLines.Count) {
                Match m = mrxListItem.Match(alstLines[i]);
                if (!m.Success || m.Groups[1].Value.Length != intIndent
                        || Char.IsDigit(m.Groups[2].Value[0]) != blnOrdered) break;

                List<string> lstItem = new List<string>();
                lstItem.Add(m.Groups[3].Value);
                int intContentIndent = m.Groups[1].Value.Length + m.Groups[2].Value.Length + 1;
                i++;
                bool blnLoose = false;
                while (i < alstLines.Count) {
                    string strLine = alstLines[i];
                    if (strLine.Trim().Length == 0) {
                        // A blank line ends the item unless more of it (indented) follows.
                        int j = i + 1;
                        while (j < alstLines.Count && alstLines[j].Trim().Length == 0) j++;
                        if (j < alstLines.Count && LeadingSpaces(alstLines[j]) > intIndent) {
                            lstItem.Add("");
                            blnLoose = true;
                            i = j;
                            continue;
                        }
                        break;
                    }
                    int intLead = LeadingSpaces(strLine);
                    if (intLead <= intIndent) {
                        // Same or lesser indent: a new item, or plain text that continues this
                        // item's line (a lazy continuation), unless it starts another block.
                        if (mrxListItem.IsMatch(strLine) || mrxHeading.IsMatch(strLine) || mrxFence.IsMatch(strLine)
                                || mrxQuote.IsMatch(strLine) || mrxRule.IsMatch(strLine)) break;
                        lstItem.Add(strLine.Trim());
                        i++;
                        continue;
                    }
                    lstItem.Add(strLine.Substring(Math.Min(intLead, Math.Max(intIndent + 1, Math.Min(intContentIndent, intLead)))));
                    i++;
                }

                sb.Append("<li>");
                if (lstItem.Count == 1 && !blnLoose) {
                    sb.Append(Inline(lstItem[0]));
                } else {
                    StringBuilder sbItem = new StringBuilder();
                    Blocks(lstItem, sbItem);
                    string strItem = sbItem.ToString();
                    // A tight item keeps its first line out of a paragraph, as browsers expect.
                    if (!blnLoose && strItem.StartsWith("<p>")) {
                        int intEnd = strItem.IndexOf("</p>\n");
                        if (intEnd > 0) strItem = strItem.Substring(3, intEnd - 3) + "\n" + strItem.Substring(intEnd + 5);
                    }
                    sb.Append(strItem);
                }
                sb.Append("</li>\n");

                // Skip blank lines between items of a loose list, but only when the list goes on.
                int k = i;
                while (k < alstLines.Count && alstLines[k].Trim().Length == 0) k++;
                if (k > i && k < alstLines.Count) {
                    Match mNext = mrxListItem.Match(alstLines[k]);
                    if (mNext.Success && mNext.Groups[1].Value.Length == intIndent
                            && Char.IsDigit(mNext.Groups[2].Value[0]) == blnOrdered) i = k;
                }
            }
            sb.Append(blnOrdered ? "</ol>\n" : "</ul>\n");
            return i;
        }

        private static int LeadingSpaces(string astr) {
            int n = 0;
            while (n < astr.Length && astr[n] == ' ') n++;
            return n;
        }

        // A pipe table starting at aintStart (header row, separator row, body rows).
        private static int Table(List<string> alstLines, int aintStart, StringBuilder sb) {
            List<string> lstHead = Cells(alstLines[aintStart]);
            List<string> lstAlign = new List<string>();
            foreach (string strSep in Cells(alstLines[aintStart + 1])) {
                string s = strSep.Trim();
                bool blnLeft = s.StartsWith(":"), blnRight = s.EndsWith(":");
                lstAlign.Add(blnLeft && blnRight ? "center" : blnRight ? "right" : "");
            }
            sb.Append("<table><thead><tr>");
            for (int c = 0; c < lstHead.Count; c++) sb.Append(Cell("th", lstHead[c], lstAlign, c));
            sb.Append("</tr></thead><tbody>\n");
            int i = aintStart + 2;
            while (i < alstLines.Count && alstLines[i].Trim().Length > 0 && alstLines[i].IndexOf('|') >= 0) {
                List<string> lstRow = Cells(alstLines[i]);
                sb.Append("<tr>");
                for (int c = 0; c < lstHead.Count; c++) sb.Append(Cell("td", c < lstRow.Count ? lstRow[c] : "", lstAlign, c));
                sb.Append("</tr>\n");
                i++;
            }
            sb.Append("</tbody></table>\n");
            return i;
        }

        private static string Cell(string astrTag, string astrText, List<string> alstAlign, int aintCol) {
            string strAlign = aintCol < alstAlign.Count ? alstAlign[aintCol] : "";
            return "<" + astrTag + (strAlign.Length > 0 ? " style=\"text-align:" + strAlign + "\"" : "") + ">"
                 + Inline(astrText.Trim()) + "</" + astrTag + ">";
        }

        // The cells of one table row. A pipe inside backticks or after a backslash is text.
        private static List<string> Cells(string astrRow) {
            string s = astrRow.Trim();
            if (s.StartsWith("|")) s = s.Substring(1);
            if (s.EndsWith("|") && !s.EndsWith("\\|")) s = s.Substring(0, s.Length - 1);
            List<string> lst = new List<string>();
            StringBuilder sbCell = new StringBuilder();
            bool blnInCode = false;
            for (int i = 0; i < s.Length; i++) {
                char ch = s[i];
                if (ch == '\\' && i + 1 < s.Length && s[i + 1] == '|') { sbCell.Append('|'); i++; continue; }
                if (ch == '`') blnInCode = !blnInCode;
                if (ch == '|' && !blnInCode) { lst.Add(sbCell.ToString()); sbCell.Length = 0; continue; }
                sbCell.Append(ch);
            }
            lst.Add(sbCell.ToString());
            return lst;
        }

        // ------------------------------------------------------------------ inline

        private static string Inline(string astrText) {
            List<string> lstHeld = new List<string>();
            string s = Esc(astrText);

            // Code first, so nothing inside it is read as bold, a link and so on.
            s = mrxCode.Replace(s, delegate(Match m) { return Hold(lstHeld, "<code>" + m.Groups[2].Value.Trim() + "</code>"); });
            s = mrxLink.Replace(s, delegate(Match m) {
                return Hold(lstHeld, "<a href=\"" + m.Groups[2].Value + "\">" + m.Groups[1].Value + "</a>");
            });
            s = mrxBareUrl.Replace(s, delegate(Match m) {
                return Hold(lstHeld, "<a href=\"" + m.Value + "\">" + m.Value + "</a>");
            });
            s = mrxBold.Replace(s, delegate(Match m) {
                return "<strong>" + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) + "</strong>";
            });
            s = mrxItalic.Replace(s, delegate(Match m) {
                return "<em>" + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) + "</em>";
            });

            // Held pieces can hold other held pieces (a link around code), so restore until none.
            for (int intPass = 0; intPass < 4 && s.IndexOf(CNST_HOLD) >= 0; intPass++)
                s = mrxHold.Replace(s, delegate(Match m) {
                    int n = Int32.Parse(m.Groups[1].Value);
                    return n < lstHeld.Count ? lstHeld[n] : "";
                });
            return s;
        }

        private static string Hold(List<string> alstHeld, string astrHtml) {
            alstHeld.Add(astrHtml);
            return CNST_HOLD + (alstHeld.Count - 1).ToString() + CNST_HOLD;
        }

        // HTML-escapes the text, and writes every character above 127 as a numeric entity.
        public static string Esc(string astrText) {
            if (String.IsNullOrEmpty(astrText)) return "";
            StringBuilder sb = new StringBuilder(astrText.Length + 16);
            for (int i = 0; i < astrText.Length; i++) {
                char ch = astrText[i];
                switch (ch) {
                    case '&': sb.Append("&amp;");  break;
                    case '<': sb.Append("&lt;");   break;
                    case '>': sb.Append("&gt;");   break;
                    case '"': sb.Append("&quot;"); break;
                    case CNST_HOLD: break;   // never let the answer forge a held piece
                    default:
                        if (ch < 128) { sb.Append(ch); break; }
                        int intCode = ch;
                        if (Char.IsHighSurrogate(ch) && i + 1 < astrText.Length && Char.IsLowSurrogate(astrText[i + 1])) {
                            intCode = Char.ConvertToUtf32(ch, astrText[i + 1]);
                            i++;
                        }
                        sb.Append("&#").Append(intCode).Append(';');
                        break;
                }
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ look

        private static string Css(Color aclrBack, Color aclrText, Color aclrAccent) {
            string strBack = Hex(aclrBack), strText = Hex(aclrText), strAccent = Hex(aclrAccent);
            bool blnDark = aclrBack.GetBrightness() < 0.45f;
            string strSoft  = Hex(Mix(aclrBack, aclrText, 0.06f));
            string strLine  = Hex(Mix(aclrBack, aclrText, 0.18f));
            string strQuiet = Hex(Mix(aclrBack, aclrText, 0.70f));
            return "html,body{margin:0;padding:0;background:" + strBack + ";color:" + strText + ";}"
                 + "body{font-family:'Segoe UI',Tahoma,sans-serif;font-size:16px;line-height:1.55;}"
                 + ".doc{max-width:46em;margin:0 auto;padding:1.2em 1.6em 2.4em 1.6em;}"
                 + "h1,h2,h3,h4,h5,h6{color:" + strAccent + ";line-height:1.25;margin:1.3em 0 .45em 0;font-weight:600;}"
                 + "h1{font-size:1.6em;border-bottom:1px solid " + strLine + ";padding-bottom:.25em;}"
                 + "h2{font-size:1.3em;}h3{font-size:1.12em;}h4,h5,h6{font-size:1em;}"
                 + ".doc>:first-child{margin-top:0;}"
                 + "p{margin:0 0 .85em 0;}"
                 + "ul,ol{margin:0 0 .85em 0;padding-left:1.6em;}li{margin:.2em 0;}li>ul,li>ol{margin:.2em 0;}"
                 + "strong{font-weight:600;}"
                 + "a{color:" + strAccent + ";}"
                 + "code{font-family:Consolas,'Courier New',monospace;font-size:.9em;background:" + strSoft
                 + ";border:1px solid " + strLine + ";border-radius:3px;padding:0 .25em;}"
                 + "pre{background:" + strSoft + ";border:1px solid " + strLine + ";border-radius:4px;padding:.7em .9em;"
                 + "overflow:auto;white-space:pre-wrap;word-wrap:break-word;margin:0 0 .9em 0;}"
                 + "pre code{background:transparent;border:0;padding:0;font-size:.88em;}"
                 + "blockquote{margin:0 0 .9em 0;padding:.1em 1em;border-left:4px solid " + strLine + ";color:" + strQuiet + ";}"
                 + "hr{border:0;border-top:1px solid " + strLine + ";margin:1.4em 0;}"
                 + "table{border-collapse:collapse;margin:0 0 1em 0;font-size:.95em;}"
                 + "th,td{border:1px solid " + strLine + ";padding:.35em .7em;vertical-align:top;}"
                 + "th{background:" + strSoft + ";font-weight:600;text-align:left;}"
                 + (blnDark ? "::selection{background:#3a5a8a;}" : "");
        }

        private static Color Mix(Color aclrA, Color aclrB, float afltB) {
            return Color.FromArgb(
                (int)(aclrA.R + (aclrB.R - aclrA.R) * afltB),
                (int)(aclrA.G + (aclrB.G - aclrA.G) * afltB),
                (int)(aclrA.B + (aclrB.B - aclrA.B) * afltB));
        }

        private static string Hex(Color aclr) {
            return "#" + aclr.R.ToString("x2") + aclr.G.ToString("x2") + aclr.B.ToString("x2");
        }
    }
}

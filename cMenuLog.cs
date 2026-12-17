using System;
using System.IO;
using System.Text;

namespace AgentDockStandalone {

    // A short diagnostic log of what the dock does after a slash command is sent (Story 7111):
    // what it read on the pane's screen, whether it found a menu there, and why it stopped
    // watching. Kept in config\menu-log.txt, cut back to its newest half past 256 KB. It holds
    // only the dock's own steps and the screen lines it read, nothing else.
    internal static class cMenuLog {

        private const string CNST_FILE = "menu-log.txt";
        private const long   CNST_MAX  = 256 * 1024;

        public static void Write(string astrLine) {
            try {
                string strFolder = cDockSettings.ConfigFolder;
                if (String.IsNullOrEmpty(strFolder) || !Directory.Exists(strFolder)) return;
                string strPath = Path.Combine(strFolder, CNST_FILE);
                File.AppendAllText(strPath, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + astrLine + "\r\n", Encoding.UTF8);
                FileInfo fi = new FileInfo(strPath);
                if (fi.Length > CNST_MAX) {
                    string strAll = File.ReadAllText(strPath, Encoding.UTF8);
                    File.WriteAllText(strPath, strAll.Substring(strAll.Length / 2), Encoding.UTF8);
                }
            } catch (Exception) { /* a log that cannot be written is no reason to stop */ }
        }

        // The screen as read, the last lines with text, each prefixed so they stand out.
        public static void Screen(string astrWhy, string[] aastrLines) {
            if (aastrLines == null) { Write(astrWhy + ": screen not readable"); return; }
            StringBuilder sb = new StringBuilder();
            sb.Append(astrWhy).Append(": screen (").Append(aastrLines.Length).Append(" lines)\r\n");
            int intShown = 0;
            for (int i = aastrLines.Length - 1; i >= 0 && intShown < 24; i--) {
                if ((aastrLines[i] ?? "").Trim().Length == 0) continue;
                intShown++;
            }
            int intStart = aastrLines.Length;
            for (int i = aastrLines.Length - 1, n = 0; i >= 0 && n < intShown; i--) {
                if ((aastrLines[i] ?? "").Trim().Length == 0) continue;
                n++; intStart = i;
            }
            for (int i = intStart; i < aastrLines.Length; i++)
                if ((aastrLines[i] ?? "").Trim().Length > 0) sb.Append("            | ").Append(aastrLines[i].TrimEnd()).Append("\r\n");
            Write(sb.ToString().TrimEnd());
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AgentDockStandalone {

    // This machine's dock settings (Story 6817), all in the git-ignored config folder:
    //   config\agentdock.ini  "Name = value" lines, "#" starts a comment. Written with every
    //                         setting at its default, and a line saying what it does, when missing.
    //   config\pane.bat       the command each new pane runs: a "cd /d <folder>" line and the
    //                         agent's command line. Settings reads and writes those two.
    // Settings (the dialog) edits both, so nobody has to open the files by hand.
    internal static class cDockSettings {

        public const string CNST_FILE     = "agentdock.ini";
        public const string CNST_PANE_BAT = "pane.bat";

        // Hide the title bar of each pane inside the dock, for one more row of terminal.
        public const string KEY_HIDE_PANE_TITLE_BARS = "HidePaneTitleBars";
        private const bool  DEFAULT_HIDE_PANE_TITLE_BARS = true;

        // Start the dock as administrator (Windows asks when it starts), so admin panes dock
        // inside it with no restart. Off by default: the dock starts with normal rights and
        // restarts as administrator only when an admin pane is asked for. Panes are never admin
        // unless one is asked for, either way.
        public const string KEY_START_AS_ADMIN = "StartAsAdministrator";
        private const bool  DEFAULT_START_AS_ADMIN = false;

        // Show the compose box under the panes (Story 6826): a Windows text box for writing
        // prompts, Enter sends to the pane last clicked. Off by default, and then not shown at all.
        public const string KEY_SHOW_COMPOSE_BOX = "ShowComposeBox";
        private const bool  DEFAULT_SHOW_COMPOSE_BOX = false;

        // The compose box's height in pixels, set by dragging the bar above it (Story 6826).
        public const string KEY_COMPOSE_BOX_HEIGHT = "ComposeBoxHeight";
        private const int   DEFAULT_COMPOSE_BOX_HEIGHT = 92;
        public const int    CNST_COMPOSE_MIN_HEIGHT    = 60;

        // The width of the Send / Send to area at the right of the compose box, set by dragging
        // the bar between it and the text (Story 6828).
        public const string KEY_COMPOSE_SEND_WIDTH = "ComposeSendWidth";
        private const int   DEFAULT_COMPOSE_SEND_WIDTH = 240;
        public const int    CNST_COMPOSE_SEND_MIN_WIDTH = 90;

        // What the compose box's Up arrow steps through (Story 6828): Prompts (your prompts, the
        // default), Conversation (prompts and answers) or Answers. Chosen in the box itself.
        public const string KEY_COMPOSE_UP_MODE = "ComposeUpMode";

        // The compose box's look (Story 6845): a theme name from cComposeTheme, picked in
        // Settings -> Compose Box Theme. Windows (the plain system look) by default.
        public const string KEY_COMPOSE_THEME = "ComposeTheme";

        // How Run conversation draws its messages (Story 6846): a style name from cBubbleStyle,
        // from Plain to Fancy, picked in Settings -> Bubble Style. Classic by default.
        public const string KEY_BUBBLE_STYLE = "BubbleStyle";

        // Conversation panes (Story 6846): every terminal hides and is replaced by its own Run
        // conversation with a text box to write in. Settings -> Conversation Panes. Off by default.
        public const string KEY_CONVERSATION_PANES = "ConversationPanes";

        // Single conversation (Story 7095, Tony: "a Conversation Pane that hides other panes. It is
        // basically a maximized compose pane"): the compose box fills the dock showing the Run
        // conversation of the pane in its Send to list; the terminals hide. Off by default.
        public const string KEY_SINGLE_CONVERSATION = "SingleConversation";

        private static readonly Dictionary<string, string> mdicValues =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static string mstrConfigFolder;

        public static string ConfigFolder { get { return mstrConfigFolder; } }

        public static string PaneBatPath {
            get { return String.IsNullOrEmpty(mstrConfigFolder) ? null : Path.Combine(mstrConfigFolder, CNST_PANE_BAT); }
        }

        public static bool HidePaneTitleBars {
            get { return ReadBool(KEY_HIDE_PANE_TITLE_BARS, DEFAULT_HIDE_PANE_TITLE_BARS); }
        }

        public static bool StartAsAdministrator {
            get { return ReadBool(KEY_START_AS_ADMIN, DEFAULT_START_AS_ADMIN); }
        }

        public static bool ShowComposeBox {
            get { return ReadBool(KEY_SHOW_COMPOSE_BOX, DEFAULT_SHOW_COMPOSE_BOX); }
        }

        public static int ComposeBoxHeight {
            get {
                string strValue; int intHeight;
                if (mdicValues.TryGetValue(KEY_COMPOSE_BOX_HEIGHT, out strValue)
                    && Int32.TryParse(strValue, out intHeight) && intHeight >= CNST_COMPOSE_MIN_HEIGHT)
                    return intHeight;
                return DEFAULT_COMPOSE_BOX_HEIGHT;
            }
        }

        public static int ComposeSendWidth {
            get {
                string strValue; int intWidth;
                if (mdicValues.TryGetValue(KEY_COMPOSE_SEND_WIDTH, out strValue)
                    && Int32.TryParse(strValue, out intWidth) && intWidth >= CNST_COMPOSE_SEND_MIN_WIDTH)
                    return intWidth;
                return DEFAULT_COMPOSE_SEND_WIDTH;
            }
        }

        public static eUpMode ComposeUpMode {
            get {
                string strValue;
                if (mdicValues.TryGetValue(KEY_COMPOSE_UP_MODE, out strValue)) {
                    if (String.Equals(strValue, "Conversation", StringComparison.OrdinalIgnoreCase)) return eUpMode.Conversation;
                    if (String.Equals(strValue, "Answers", StringComparison.OrdinalIgnoreCase)) return eUpMode.Answers;
                    if (String.Equals(strValue, "Live", StringComparison.OrdinalIgnoreCase)) return eUpMode.Live;
                }
                return eUpMode.Prompts;
            }
        }

        public static string ComposeTheme {
            get {
                string strValue;
                if (mdicValues.TryGetValue(KEY_COMPOSE_THEME, out strValue) && strValue.Length > 0)
                    return cComposeTheme.Named(strValue).Name;
                return cComposeTheme.CNST_DEFAULT;
            }
        }

        public static string BubbleStyle {
            get {
                string strValue;
                if (mdicValues.TryGetValue(KEY_BUBBLE_STYLE, out strValue) && strValue.Length > 0)
                    return cBubbleStyle.Named(strValue).Name;
                return cBubbleStyle.CNST_DEFAULT;
            }
        }

        public static void SaveBubbleStyle(string astrName) {
            mdicValues[KEY_BUBBLE_STYLE] = cBubbleStyle.Named(astrName).Name;
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        public static bool ConversationPanes {
            get { return ReadBool(KEY_CONVERSATION_PANES, false); }
        }

        public static void SaveConversationPanes(bool ablnOn) {
            mdicValues[KEY_CONVERSATION_PANES] = ablnOn ? "true" : "false";
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        public static bool SingleConversation {
            get { return ReadBool(KEY_SINGLE_CONVERSATION, false); }
        }

        public static void SaveSingleConversation(bool ablnOn) {
            mdicValues[KEY_SINGLE_CONVERSATION] = ablnOn ? "true" : "false";
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // Hide working notes (Story 6846, Tony: "Currently, we are getting working notes and
        // thoughts. Need toggle to suppress these"): the conversation shows only the agent's last
        // message of each turn, not the notes it writes along the way. Off by default.
        public const string KEY_HIDE_WORKING_NOTES = "HideWorkingNotes";

        public static bool HideWorkingNotes {
            get { return ReadBool(KEY_HIDE_WORKING_NOTES, false); }
        }

        public static void SaveHideWorkingNotes(bool ablnOn) {
            mdicValues[KEY_HIDE_WORKING_NOTES] = ablnOn ? "true" : "false";
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // The Keys window opens by itself when a pane shows a menu waiting for a pick (Story 6847:
        // /resume, /skills, /model, a question with choices, a permission prompt).
        public const string KEY_KEYS_AUTO_OPEN = "KeysOpenForMenus";

        public static bool KeysAutoOpen {
            get { return ReadBool(KEY_KEYS_AUTO_OPEN, true); }
        }

        public static void SaveKeysAutoOpen(bool ablnOn) {
            mdicValues[KEY_KEYS_AUTO_OPEN] = ablnOn ? "true" : "false";
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // Spell checking in the compose box and every conversation pane's box (Story 6911). On by
        // default. Windows' own spell checker, so nothing to install.
        public const string KEY_SPELL_CHECK = "SpellCheck";

        public static bool SpellCheck {
            get { return ReadBool(KEY_SPELL_CHECK, true); }
        }

        public static void SaveSpellCheck(bool ablnOn) {
            mdicValues[KEY_SPELL_CHECK] = ablnOn ? "true" : "false";
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // The formatting bar over every compose box (Story 7096). On by default. The formatting keys
        // (Ctrl+B, Ctrl+I, Ctrl+Shift+8 / 7, Tab on a list line) work either way.
        public const string KEY_FORMAT_BAR = "FormatBar";

        public static bool FormatBar {
            get { return ReadBool(KEY_FORMAT_BAR, true); }
        }

        public static void SaveFormatBar(bool ablnOn) {
            mdicValues[KEY_FORMAT_BAR] = ablnOn ? "true" : "false";
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // The text size of the formatted answer popup in percent (Story 6912), set with Smaller /
        // Larger in the popup.
        public const string KEY_POPUP_TEXT_SIZE = "PopupTextSize";
        public const int    CNST_POPUP_TEXT_MIN = 50;
        public const int    CNST_POPUP_TEXT_MAX = 300;

        public static int PopupTextSize {
            get {
                string strValue; int intSize;
                if (mdicValues.TryGetValue(KEY_POPUP_TEXT_SIZE, out strValue) && Int32.TryParse(strValue, out intSize)
                        && intSize >= CNST_POPUP_TEXT_MIN && intSize <= CNST_POPUP_TEXT_MAX)
                    return intSize;
                return 100;
            }
        }

        public static void SavePopupTextSize(int aintSize) {
            mdicValues[KEY_POPUP_TEXT_SIZE] = Math.Max(CNST_POPUP_TEXT_MIN, Math.Min(CNST_POPUP_TEXT_MAX, aintSize)).ToString();
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // The dock's own compose box with its Send area folded away (Story 6846, the collapse strip
        // at its right edge). Conversation panes remember theirs per place (cPaneThemes).
        public const string KEY_COMPOSE_SEND_HIDDEN = "ComposeSendHidden";

        public static bool ComposeSendHidden {
            get { return ReadBool(KEY_COMPOSE_SEND_HIDDEN, false); }
        }

        public static void SaveComposeSendHidden(bool ablnHidden) {
            mdicValues[KEY_COMPOSE_SEND_HIDDEN] = ablnHidden ? "true" : "false";
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // The conversation's font (Story 6846, more theming): a name from cConversationFont.
        public const string KEY_CONVERSATION_FONT = "ConversationFont";

        public static string ConversationFont {
            get {
                string strValue;
                if (mdicValues.TryGetValue(KEY_CONVERSATION_FONT, out strValue) && strValue.Length > 0)
                    return cConversationFont.Named(strValue).Name;
                return cConversationFont.CNST_DEFAULT;
            }
        }

        public static void SaveConversationFont(string astrName) {
            mdicValues[KEY_CONVERSATION_FONT] = cConversationFont.Named(astrName).Name;
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // The compose box's font for every pane that follows the global look (Story 7035, Ctrl +
        // wheel in the dock's own box).
        public static void SavePromptFont(string astrName) {
            mdicValues[KEY_PROMPT_FONT] = cConversationFont.Named(astrName).Name;
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // The compose box's font, where prompts are written (Story 6846, Tony: "fonts, for both
        // the prompt/compose pane and the output panes"). Consolas 10, the box's font before.
        public const string KEY_PROMPT_FONT = "PromptFont";
        public const string CNST_PROMPT_FONT_DEFAULT = "Consolas";

        public static string PromptFont {
            get {
                string strValue;
                if (mdicValues.TryGetValue(KEY_PROMPT_FONT, out strValue) && strValue.Length > 0)
                    return cConversationFont.Named(strValue).Name;
                return CNST_PROMPT_FONT_DEFAULT;
            }
        }

        // How an agent's questions are drawn (Story 6874): a style name from cQuestionStyle,
        // picked in the Palette. Card by default.
        public const string KEY_QUESTION_STYLE = "QuestionStyle";

        public static string QuestionStyle {
            get {
                string strValue;
                if (mdicValues.TryGetValue(KEY_QUESTION_STYLE, out strValue) && strValue.Length > 0)
                    return cQuestionStyle.Named(strValue).Name;
                return cQuestionStyle.CNST_DEFAULT;
            }
        }

        // Saves the look of every pane at once (the Palette's Save for All Panes).
        public static void SaveLook(string astrTheme, string astrStyle, string astrFont, string astrPromptFont, string astrQuestionStyle) {
            mdicValues[KEY_QUESTION_STYLE] = cQuestionStyle.Named(astrQuestionStyle).Name;
            mdicValues[KEY_PROMPT_FONT] = cConversationFont.Named(astrPromptFont).Name;
            mdicValues[KEY_COMPOSE_THEME]     = cComposeTheme.Named(astrTheme).Name;
            mdicValues[KEY_BUBBLE_STYLE]      = cBubbleStyle.Named(astrStyle).Name;
            mdicValues[KEY_CONVERSATION_FONT] = cConversationFont.Named(astrFont).Name;
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        public static void SaveComposeTheme(string astrName) {
            mdicValues[KEY_COMPOSE_THEME] = cComposeTheme.Named(astrName).Name;
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        public static void SaveComposeUpMode(eUpMode aeMode) {
            mdicValues[KEY_COMPOSE_UP_MODE] = aeMode.ToString();
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // Remembers the width of the Send area, keeping every other setting as it is.
        public static void SaveComposeSendWidth(int aintWidth) {
            mdicValues[KEY_COMPOSE_SEND_WIDTH] = Math.Max(CNST_COMPOSE_SEND_MIN_WIDTH, aintWidth).ToString();
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // Remembers the compose box height, keeping every other setting as it is.
        public static void SaveComposeBoxHeight(int aintHeight) {
            mdicValues[KEY_COMPOSE_BOX_HEIGHT] = Math.Max(CNST_COMPOSE_MIN_HEIGHT, aintHeight).ToString();
            Save(HidePaneTitleBars, StartAsAdministrator, ShowComposeBox);
        }

        // Reads config\agentdock.ini from the config folder, writing the defaults first when it
        // is missing. A null or unusable folder leaves every setting at its default.
        public static void Load(string astrConfigFolder) {
            mdicValues.Clear();
            mstrConfigFolder = astrConfigFolder;
            if (String.IsNullOrEmpty(astrConfigFolder)) return;
            string strFile = Path.Combine(astrConfigFolder, CNST_FILE);
            try {
                if (!File.Exists(strFile)) {
                    Directory.CreateDirectory(astrConfigFolder);
                    File.WriteAllText(strFile, FileText(DEFAULT_HIDE_PANE_TITLE_BARS, DEFAULT_START_AS_ADMIN, DEFAULT_SHOW_COMPOSE_BOX));
                }
                foreach (string strRaw in File.ReadAllLines(strFile)) {
                    string strLine = strRaw.Trim();
                    if (strLine.Length == 0 || strLine.StartsWith("#")) continue;
                    int intEq = strLine.IndexOf('=');
                    if (intEq <= 0) continue;
                    mdicValues[strLine.Substring(0, intEq).Trim()] = strLine.Substring(intEq + 1).Trim();
                }
            } catch { }
        }

        // Writes agentdock.ini with the given values. Throws when the file cannot be written.
        public static void Save(bool ablnHidePaneTitleBars, bool ablnStartAsAdmin, bool ablnShowComposeBox) {
            if (String.IsNullOrEmpty(mstrConfigFolder)) throw new InvalidOperationException("No config folder was found.");
            Directory.CreateDirectory(mstrConfigFolder);
            File.WriteAllText(Path.Combine(mstrConfigFolder, CNST_FILE),
                FileText(ablnHidePaneTitleBars, ablnStartAsAdmin, ablnShowComposeBox));
            mdicValues[KEY_HIDE_PANE_TITLE_BARS] = ablnHidePaneTitleBars ? "true" : "false";
            mdicValues[KEY_START_AS_ADMIN]       = ablnStartAsAdmin      ? "true" : "false";
            mdicValues[KEY_SHOW_COMPOSE_BOX]     = ablnShowComposeBox    ? "true" : "false";
        }

        // ---------------------------------------------------------------- pane.bat

        // The start folder and agent command from pane.bat. The folder is the first
        // "cd /d <folder>" line; the command is the last line that is not @echo, rem or cd.
        // ablnPlain is false when the file holds anything else (extra commands), which a save
        // from Settings would replace.
        public static void ReadPaneBat(out string astrFolder, out string astrCommand, out bool ablnPlain) {
            astrFolder = ""; astrCommand = ""; ablnPlain = true;
            string strPath = PaneBatPath;
            if (strPath == null || !File.Exists(strPath)) return;
            int intCommands = 0;
            foreach (string strRaw in File.ReadAllLines(strPath)) {
                string strLine = strRaw.Trim();
                string strLower = strLine.ToLowerInvariant();
                if (strLine.Length == 0 || strLower.StartsWith("@echo") || strLower.StartsWith("rem ")
                    || strLower == "rem" || strLower.StartsWith("::")) continue;
                if (strLower.StartsWith("cd ") || strLower.StartsWith("cd/") || strLower.StartsWith("pushd ")) {
                    if (astrFolder.Length == 0) astrFolder = FolderFromCd(strLine);
                    else ablnPlain = false;
                    continue;
                }
                astrCommand = strLine;
                intCommands++;
            }
            if (intCommands > 1) ablnPlain = false;
        }

        // Writes pane.bat as a start folder and one agent command. Throws on failure.
        public static void WritePaneBat(string astrFolder, string astrCommand) {
            string strPath = PaneBatPath;
            if (strPath == null) throw new InvalidOperationException("No config folder was found.");
            Directory.CreateDirectory(mstrConfigFolder);
            StringBuilder sb = new StringBuilder();
            sb.Append("@echo off\r\n");
            sb.Append("rem The command each new Agent Dock pane runs. Written by Settings in the dock;\r\n");
            sb.Append("rem change it there (Settings -> Agent Dock Settings), or edit this file by hand.\r\n");
            sb.Append("cd /d \"").Append(astrFolder).Append("\"\r\n");
            sb.Append(astrCommand).Append("\r\n");
            File.WriteAllText(strPath, sb.ToString());
        }

        // "cd /d C:\x", "cd /d "C:\x y"", "pushd C:\x" -> the folder.
        private static string FolderFromCd(string astrLine) {
            string s = astrLine.Trim();
            int intSpace = s.IndexOf(' ');
            s = intSpace < 0 ? "" : s.Substring(intSpace + 1).Trim();
            if (s.StartsWith("/d ", StringComparison.OrdinalIgnoreCase) || s.StartsWith("/D ")) s = s.Substring(3).Trim();
            // %USERPROFILE% and friends become the real folder (samples\Copilot.bat uses one).
            return Environment.ExpandEnvironmentVariables(s.Trim('"'));
        }

        // ---------------------------------------------------------------- ini helpers

        private static bool ReadBool(string astrKey, bool ablnDefault) {
            string strValue;
            if (!mdicValues.TryGetValue(astrKey, out strValue)) return ablnDefault;
            string v = strValue.ToLowerInvariant();
            if (v == "true"  || v == "yes" || v == "1" || v == "on")  return true;
            if (v == "false" || v == "no"  || v == "0" || v == "off") return false;
            return ablnDefault;
        }

        private static string FileText(bool ablnHidePaneTitleBars, bool ablnStartAsAdmin, bool ablnShowComposeBox) {
            return "# Agent Dock settings for this machine. Lines are Name = value; # starts a comment.\r\n"
                 + "# Easiest: change them in the dock with Settings -> Agent Dock Settings.\r\n"
                 + "# The command a new pane runs, and its start folder, are in pane.bat beside this file.\r\n"
                 + "\r\n"
                 + "# true: panes inside the dock have no title bar, which gives the terminal one more row.\r\n"
                 + "#   Close a pane with Agents -> Close Active Pane, pop it out with Unparent Active Pane.\r\n"
                 + "# false: each pane keeps its own title bar (close button, Undock on its menu).\r\n"
                 + KEY_HIDE_PANE_TITLE_BARS + " = " + (ablnHidePaneTitleBars ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# false (the default): the dock starts with normal rights. Asking for an admin pane offers\r\n"
                 + "#   to restart the dock as administrator first. Panes are never admin unless you ask.\r\n"
                 + "# true: the dock starts as administrator (Windows asks), so admin panes open with no restart.\r\n"
                 + KEY_START_AS_ADMIN + " = " + (ablnStartAsAdmin ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# true: a compose box under the panes, for writing prompts like in any Windows text box.\r\n"
                 + "#   Enter sends to the pane you last clicked, Shift+Enter is a new line, Up brings back earlier prompts.\r\n"
                 + "# false (the default): no compose box. You type in the terminals as usual.\r\n"
                 + KEY_SHOW_COMPOSE_BOX + " = " + (ablnShowComposeBox ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# The compose box height in pixels. Set it by dragging the bar above the box.\r\n"
                 + KEY_COMPOSE_BOX_HEIGHT + " = " + ComposeBoxHeight + "\r\n"
                 + "\r\n"
                 + "# The width in pixels of the Send area at the right of the compose box. Set it by dragging\r\n"
                 + "#   the bar between the text and the Send button.\r\n"
                 + KEY_COMPOSE_SEND_WIDTH + " = " + ComposeSendWidth + "\r\n"
                 + "\r\n"
                 + "# What Up steps through in the compose box: Prompts (yours, the default), Conversation\r\n"
                 + "#   (your prompts and the agent's answers), Answers, or Live (Run conversation:\r\n"
                 + "#   the conversation as bubbles above the text). Chosen in the compose box.\r\n"
                 + KEY_COMPOSE_UP_MODE + " = " + ComposeUpMode + "\r\n"
                 + "\r\n"
                 + "# The compose box's look. Picked in the dock with Settings -> Compose Box Theme.\r\n"
                 + KEY_COMPOSE_THEME + " = " + ComposeTheme + "\r\n"
                 + "\r\n"
                 + "# How the conversation's messages are drawn, from Plain to Fancy. Picked in the dock\r\n"
                 + "#   with Settings -> Bubble Style. A pane can have its own (Settings -> Pane Theme).\r\n"
                 + KEY_BUBBLE_STYLE + " = " + BubbleStyle + "\r\n"
                 + "\r\n"
                 + "# true: every terminal hides and is replaced by its conversation with a box to write in.\r\n"
                 + "#   The terminals keep running. Settings -> Conversation Panes switches it.\r\n"
                 + KEY_CONVERSATION_PANES + " = " + (ConversationPanes ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# true: one conversation fills the dock, the pane picked in its Send to list; the other\r\n"
                 + "#   panes and the terminals hide and keep running. Settings -> Single Conversation.\r\n"
                 + KEY_SINGLE_CONVERSATION + " = " + (SingleConversation ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# true: the conversation shows only the agent's last message of each turn, not the\r\n"
                 + "#   working notes it writes along the way. Settings -> Hide Working Notes.\r\n"
                 + KEY_HIDE_WORKING_NOTES + " = " + (HideWorkingNotes ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# The conversation's font. Picked in Settings -> Theme Viewer.\r\n"
                 + KEY_CONVERSATION_FONT + " = " + ConversationFont + "\r\n"
                 + "\r\n"
                 + "# The compose box font, where prompts are written. Picked in Settings -> Palette.\r\n"
                 + KEY_PROMPT_FONT + " = " + PromptFont + "\r\n"
                 + "\r\n"
                 + "# How an agent's questions are drawn in the conversation: Text, Card, Buttons, Callout,\r\n"
                 + "#   Form or Banner. Picked in Settings -> Palette. A pane can have its own.\r\n"
                 + KEY_QUESTION_STYLE + " = " + QuestionStyle + "\r\n"
                 + "\r\n"
                 + "# true: the compose box's Send area is folded away (the > strip at its right edge).\r\n"
                 + KEY_COMPOSE_SEND_HIDDEN + " = " + (ComposeSendHidden ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# true: the Keys window opens by itself when a pane shows a menu to pick from\r\n"
                 + "#   (/resume, /skills, a question with choices). A check box in the Keys window.\r\n"
                 + KEY_KEYS_AUTO_OPEN + " = " + (KeysAutoOpen ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# true: misspelled words in the compose box get a red wavy underline, with suggestions\r\n"
                 + "#   on right-click (Windows' own spell checker). Settings -> Check Spelling.\r\n"
                 + KEY_SPELL_CHECK + " = " + (SpellCheck ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# true: a bar of formatting buttons (bold, italic, lists) over every compose box.\r\n"
                 + "#   The formatting keys work either way. Settings -> Formatting Bar.\r\n"
                 + KEY_FORMAT_BAR + " = " + (FormatBar ? "true" : "false") + "\r\n"
                 + "\r\n"
                 + "# The text size of the formatted answer popup, in percent. Set with Smaller and Larger\r\n"
                 + "#   in the popup itself.\r\n"
                 + KEY_POPUP_TEXT_SIZE + " = " + PopupTextSize + "\r\n";
        }
    }
}

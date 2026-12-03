using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace AgentDockStandalone {

    // One spelling problem found in a piece of text (Story 6911).
    internal sealed class cSpellIssue {
        public int    Start;
        public int    Length;
        // What Windows proposes: 1 = look at the suggestions, 2 = replace with Replacement,
        // 3 = delete (a word written twice, "the the").
        public int    Action;
        public string Replacement;
    }

    // Windows' own spell checker (Story 6911): the ISpellChecker COM API in Windows 8 and later,
    // the same one Edge, Notepad and Mail use. Nothing to install, and its user dictionary
    // (Add to dictionary) is the one every Windows app shares. One per process, made on first use
    // on the window thread. If Windows has no spell checker for the language, Available is false
    // and the compose box simply does not check.
    internal static class cSpellChecker {

        public const int CNST_ACTION_SUGGEST = 1;
        public const int CNST_ACTION_REPLACE = 2;
        public const int CNST_ACTION_DELETE  = 3;

        private static bool          mblnTried;
        private static ISpellChecker mChecker;
        // Words ignored for this run of the dock (Ignore on the right-click menu).
        private static readonly HashSet<string> mhshIgnored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Raised when a word is added or ignored, so every box checks its text again.
        public static event Action Changed;

        public static bool Available {
            get { return Checker() != null; }
        }

        private static ISpellChecker Checker() {
            if (mblnTried) return mChecker;
            mblnTried = true;
            try {
                ISpellCheckerFactory factory = (ISpellCheckerFactory) new SpellCheckerFactoryClass();
                string strLang = CultureInfo.CurrentUICulture.Name;
                int intSupported = 0;
                if (String.IsNullOrEmpty(strLang)) strLang = "en-US";
                factory.IsSupported(strLang, out intSupported);
                if (intSupported == 0) {
                    strLang = "en-US";
                    factory.IsSupported(strLang, out intSupported);
                }
                if (intSupported == 0) return null;
                ISpellChecker checker;
                factory.CreateSpellChecker(strLang, out checker);
                mChecker = checker;
            } catch (Exception) {
                mChecker = null;      // Windows 7, or the API is missing: no spell checking
            }
            return mChecker;
        }

        // Every problem in the text, in order. Never throws: a failure is an empty list.
        public static List<cSpellIssue> Check(string astrText) {
            List<cSpellIssue> lst = new List<cSpellIssue>();
            ISpellChecker checker = Checker();
            if (checker == null || String.IsNullOrEmpty(astrText)) return lst;
            IEnumSpellingError errors = null;
            try {
                checker.Check(astrText, out errors);
                if (errors == null) return lst;
                while (true) {
                    ISpellingError err;
                    int hr = errors.Next(out err);
                    if (hr != 0 || err == null) break;
                    uint uStart, uLength;
                    int intAction;
                    string strReplace = null;
                    err.get_StartIndex(out uStart);
                    err.get_Length(out uLength);
                    err.get_CorrectiveAction(out intAction);
                    if (intAction == CNST_ACTION_REPLACE) {
                        try { err.get_Replacement(out strReplace); } catch (Exception) { strReplace = null; }
                    }
                    Marshal.ReleaseComObject(err);
                    cSpellIssue issue = new cSpellIssue();
                    issue.Start       = (int) uStart;
                    issue.Length      = (int) uLength;
                    issue.Action      = intAction;
                    issue.Replacement = strReplace;
                    if (issue.Start < 0 || issue.Length <= 0 || issue.Start + issue.Length > astrText.Length) continue;
                    if (mhshIgnored.Contains(astrText.Substring(issue.Start, issue.Length))) continue;
                    lst.Add(issue);
                }
            } catch (Exception) {
                // A bad moment for the checker: show nothing rather than fail the box.
            } finally {
                if (errors != null) Marshal.ReleaseComObject(errors);
            }
            return lst;
        }

        // Windows' suggestions for one word, best first, at most amax.
        public static List<string> Suggest(string astrWord, int amax) {
            List<string> lst = new List<string>();
            ISpellChecker checker = Checker();
            if (checker == null || String.IsNullOrEmpty(astrWord)) return lst;
            IEnumString words = null;
            try {
                checker.Suggest(astrWord, out words);
                if (words == null) return lst;
                string[] arr = new string[1];
                while (lst.Count < amax) {
                    if (words.Next(1, arr, IntPtr.Zero) != 0) break;
                    if (!String.IsNullOrEmpty(arr[0])) lst.Add(arr[0]);
                }
            } catch (Exception) {
            } finally {
                if (words != null) Marshal.ReleaseComObject(words);
            }
            return lst;
        }

        // Add to dictionary: Windows' user dictionary, shared with every app that uses it.
        public static void Add(string astrWord) {
            ISpellChecker checker = Checker();
            if (checker == null || String.IsNullOrEmpty(astrWord)) return;
            try { checker.Add(astrWord); } catch (Exception) { mhshIgnored.Add(astrWord); }
            RaiseChanged();
        }

        // Ignore: only until the dock closes.
        public static void Ignore(string astrWord) {
            if (String.IsNullOrEmpty(astrWord)) return;
            mhshIgnored.Add(astrWord);
            RaiseChanged();
        }

        public static void RaiseChanged() {
            Action act = Changed;
            if (act != null) act();
        }

        // ---- COM definitions (spellcheck.h, Windows 8 and later) ----

        [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
        private class SpellCheckerFactoryClass { }

        [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISpellCheckerFactory {
            void get_SupportedLanguages(out IEnumString value);
            void IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag, out int value);
            void CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag, out ISpellChecker value);
        }

        [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISpellChecker {
            void get_LanguageTag([MarshalAs(UnmanagedType.LPWStr)] out string value);
            void Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError value);
            void Suggest([MarshalAs(UnmanagedType.LPWStr)] string word, out IEnumString value);
            void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
            void Ignore([MarshalAs(UnmanagedType.LPWStr)] string word);
            void AutoCorrect([MarshalAs(UnmanagedType.LPWStr)] string from, [MarshalAs(UnmanagedType.LPWStr)] string to);
            // The rest of the interface (options, events, ComprehensiveCheck) is not used.
        }

        [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumSpellingError {
            [PreserveSig] int Next(out ISpellingError value);
        }

        [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISpellingError {
            void get_StartIndex(out uint value);
            void get_Length(out uint value);
            void get_CorrectiveAction(out int value);
            void get_Replacement([MarshalAs(UnmanagedType.LPWStr)] out string value);
        }
    }
}

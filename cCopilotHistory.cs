using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AgentDockStandalone {

    // The prompts sent in a pane running GitHub Copilot CLI (Story 6828), for the compose box's Up
    // arrow, as cAgentHistory does for Claude Code.
    //
    // Copilot keeps each session in ~\.copilot\session-state\<session id>\events.jsonl, one JSON
    // event per line, and a prompt is {"type":"user.message","data":{"content":"..."}}. Older
    // versions kept one flat file per session, session-state\<session id>.jsonl, same lines.
    //
    // Which session a pane runs is not written down in any documented place, so this tries, for
    // each process on the pane's console:
    //   1. a file in a session folder whose name holds the process id (a lock or marker file),
    //   2. Copilot's own log for that process, ~\.copilot\logs\process-<time>-<pid>.log: every
    //      session id it names that has a session folder, in the order named, so a new session
    //      started in the same pane comes after the one before it.
    // Not tested against a live Copilot when written (it is not installed on the machine this was
    // built on). If Up shows nothing on a Copilot pane, look at those folders on that machine.
    // COPILOT_HOME moves the folder.
    internal static class cCopilotHistory {

        private const int CNST_LOG_TAIL_SESSIONS = 20;
        private static readonly Regex RX_GUID = new Regex(
            @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

        // The pane's Copilot prompts, oldest first, at most aintMax of them. Null when no Copilot
        // session is found for any of these processes.
        public static List<string> ForPids(List<uint> alstPids, int aintMax) {
            try {
                string strDir = CopilotDir();
                if (strDir == null || alstPids == null || alstPids.Count == 0) return null;
                string strStates = Path.Combine(strDir, "session-state");
                if (!Directory.Exists(strStates)) return null;
                foreach (uint intPid in alstPids) {
                    List<string> lstSessions = SessionsOf(strDir, strStates, intPid);
                    if (lstSessions.Count == 0) continue;
                    List<string> lst = new List<string>();
                    foreach (string strSession in lstSessions) ReadPrompts(strStates, strSession, lst);
                    if (lst.Count == 0) continue;
                    if (lst.Count > aintMax) lst.RemoveRange(0, lst.Count - aintMax);
                    return lst;
                }
                return null;
            } catch (Exception) {
                return null;
            }
        }

        // The pane's most recent Copilot answer (Story 6828, Popup Answer): the last
        // assistant.message with text in its newest session. Null when none is found.
        public static string LastAnswerForPids(List<uint> alstPids) {
            try {
                string strDir = CopilotDir();
                if (strDir == null || alstPids == null) return null;
                string strStates = Path.Combine(strDir, "session-state");
                if (!Directory.Exists(strStates)) return null;
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = Int32.MaxValue;
                foreach (uint intPid in alstPids) {
                    List<string> lstSessions = SessionsOf(strDir, strStates, intPid);
                    for (int i = lstSessions.Count - 1; i >= 0; i--) {
                        string strFile = Path.Combine(Path.Combine(strStates, lstSessions[i]), "events.jsonl");
                        if (!File.Exists(strFile)) strFile = Path.Combine(strStates, lstSessions[i] + ".jsonl");
                        if (!File.Exists(strFile)) continue;
                        string strLast = null;
                        foreach (string strLine in cAgentHistory.ReadTailLines(strFile)) {
                            if (strLine.IndexOf("task_complete", StringComparison.Ordinal) >= 0) {   // an answer in the tool
                                string strDone = TaskCompleteText(js, strLine);
                                if (strDone != null) { strLast = strDone; continue; }
                            }
                            if (strLine.IndexOf("assistant.message", StringComparison.Ordinal) < 0) continue;
                            Dictionary<string, object> row;
                            try { row = js.DeserializeObject(strLine) as Dictionary<string, object>; } catch (Exception) { continue; }
                            if (row == null || !"assistant.message".Equals(row.ContainsKey("type") ? row["type"] as string : null)) continue;
                            Dictionary<string, object> data = row.ContainsKey("data") ? row["data"] as Dictionary<string, object> : null;
                            string strText = data != null && data.ContainsKey("content") ? data["content"] as string : null;
                            if (!String.IsNullOrEmpty(strText) && strText.Trim().Length > 0) strLast = strText;
                        }
                        if (strLast != null) return strLast;
                    }
                }
                return null;
            } catch (Exception) {
                return null;
            }
        }

        // The pane's Copilot conversation, oldest first (Story 6828): user.message and
        // assistant.message lines in order, or only the answers. Null when no session is found.
        public static List<cHistoryEntry> ConversationForPids(List<uint> alstPids, bool ablnAnswersOnly) {
            return ConversationForPids(alstPids, ablnAnswersOnly, false);
        }

        // ablnStopAtClear (Story 6846, Run conversation): only what was said since the last clear,
        // as for Claude Code. Copilot's /clear is not documented, so both likely shapes are
        // handled: a new session (only the newest session is read), or a mark in the same file
        // (an event whose type names a clear, or a "/clear" prompt), which empties what came before.
        public static List<cHistoryEntry> ConversationForPids(List<uint> alstPids, bool ablnAnswersOnly, bool ablnStopAtClear) {
            try {
                string strDir = CopilotDir();
                if (strDir == null || alstPids == null) return null;
                string strStates = Path.Combine(strDir, "session-state");
                if (!Directory.Exists(strStates)) return null;
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = Int32.MaxValue;
                foreach (uint intPid in alstPids) {
                    List<string> lstSessions = SessionsOf(strDir, strStates, intPid);
                    if (lstSessions.Count == 0) continue;
                    if (ablnStopAtClear && lstSessions.Count > 1) lstSessions.RemoveRange(0, lstSessions.Count - 1);
                    List<cHistoryEntry> lst = new List<cHistoryEntry>();
                    bool blnFound = false;
                    foreach (string strSession in lstSessions) {
                        string strFile = EventsFile(strStates, strSession);
                        if (strFile == null) continue;
                        blnFound = true;
                        HashSet<string> setAsk = new HashSet<string>();   // tool call ids of its questions
                        foreach (string strLine in cAgentHistory.ReadTailLines(strFile)) {
                            if (ablnStopAtClear && IsClearLine(strLine)) { lst.Clear(); continue; }
                            // A question it asked you, and your answer (Story 6873).
                            cHistoryEntry ask = AskEntry(js, strLine, setAsk, ablnAnswersOnly);
                            if (ask != null) { lst.Add(ask); continue; }
                            if (strLine.IndexOf("task_complete", StringComparison.Ordinal) >= 0) {   // its answer rides in the tool
                                string strDone = TaskCompleteText(js, strLine);
                                if (strDone != null) {
                                    if (lst.Count == 0 || !lst[lst.Count - 1].IsAnswer || lst[lst.Count - 1].Text != strDone)
                                        lst.Add(new cHistoryEntry(strDone, true));
                                    continue;
                                }
                            }
                            // Story 7111: an interruption (Esc) shows, as a note where it happened.
                            if (!ablnAnswersOnly && strLine.IndexOf("\"abort\"", StringComparison.Ordinal) >= 0) {
                                Dictionary<string, object> rowAbort = null;
                                try { rowAbort = js.DeserializeObject(strLine) as Dictionary<string, object>; } catch (Exception) { }
                                if (rowAbort != null && "abort".Equals(rowAbort.ContainsKey("type") ? rowAbort["type"] as string : null)) {
                                    if (lst.Count == 0 || !lst[lst.Count - 1].IsNote) lst.Add(cHistoryEntry.Interrupted());
                                    continue;
                                }
                            }
                            if (strLine.IndexOf(".message", StringComparison.Ordinal) < 0) continue;
                            Dictionary<string, object> row;
                            try { row = js.DeserializeObject(strLine) as Dictionary<string, object>; } catch (Exception) { continue; }
                            string strType = row != null && row.ContainsKey("type") ? row["type"] as string : null;
                            bool blnAnswer = "assistant.message".Equals(strType);
                            if (!blnAnswer && (ablnAnswersOnly || !"user.message".Equals(strType))) continue;
                            Dictionary<string, object> data = row.ContainsKey("data") ? row["data"] as Dictionary<string, object> : null;
                            string strText = data != null && data.ContainsKey("content") ? data["content"] as string : null;
                            if (String.IsNullOrEmpty(strText) || strText.Trim().Length == 0) continue;
                            lst.Add(new cHistoryEntry(strText, blnAnswer));
                        }
                    }
                    // A session just cleared is an empty conversation, not "no Copilot here".
                    if (lst.Count > 0 || (ablnStopAtClear && blnFound)) return lst;
                }
                return null;
            } catch (Exception) {
                return null;
            }
        }

        private static string EventsFile(string astrStates, string astrSession) {
            string strFile = Path.Combine(Path.Combine(astrStates, astrSession), "events.jsonl");
            if (File.Exists(strFile)) return strFile;
            strFile = Path.Combine(astrStates, astrSession + ".jsonl");
            return File.Exists(strFile) ? strFile : null;
        }

        private static readonly Regex RX_TYPE = new Regex(@"""type""\s*:\s*""([^""]+)""");

        // The event's type, read without parsing the whole line (lines carrying tool output are long).
        private static string TypeOf(string astrLine) {
            Match m = RX_TYPE.Match(astrLine);
            return m.Success ? m.Groups[1].Value : null;
        }

        // An event marking a clear: a type that names one (session.clear, ...cleared), or a prompt
        // that is exactly "/clear" or "/new".
        private static bool IsClearLine(string astrLine) {
            string strType = TypeOf(astrLine);
            if (strType == null) return false;
            if (strType.IndexOf("clear", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (strType != "user.message") return false;
            return Regex.IsMatch(astrLine, @"""content""\s*:\s*""\s*/(clear|new)\s*""");
        }

        // The newest events file of the pane's Copilot session, or null when there is none.
        private static string NewestEventsFile(List<uint> alstPids) {
            string strDir = CopilotDir();
            if (strDir == null || alstPids == null) return null;
            string strStates = Path.Combine(strDir, "session-state");
            if (!Directory.Exists(strStates)) return null;
            foreach (uint intPid in alstPids) {
                List<string> lstSessions = SessionsOf(strDir, strStates, intPid);
                if (lstSessions.Count == 0) continue;
                string strFile = EventsFile(strStates, lstSessions[lstSessions.Count - 1]);
                if (strFile != null) return strFile;
            }
            return null;
        }

        // A cheap sign of whether the conversation changed: the events file's size and write time.
        public static string Stamp(List<uint> alstPids) {
            try {
                string strFile = NewestEventsFile(alstPids);
                if (strFile == null) return null;
                FileInfo fi = new FileInfo(strFile);
                return strFile + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            } catch (Exception) {
                return null;
            }
        }

        // Whether Copilot is working on a prompt (1) or waiting for you (0), -1 when unknown
        // (Story 6846, Tony: "Right now everything needs to work for both copilot and claude code").
        // Copilot writes no "done" to its record (its session.idle is never saved, and turn_end
        // also falls between tool rounds), so it is read from the last events:
        //   task complete, shutdown, abort or an error -> idle;
        //   a prompt, a turn starting, a tool running or finished, a message being written -> working;
        //   a turn that ended without running a tool -> idle (that was the answer);
        //   a turn that ended after running tools -> working, as another turn follows, unless nothing
        //   has been written for two minutes (an interrupted turn).
        private const int CNST_TURN_GRACE_SECONDS = 120;

        public static int AgentState(List<uint> alstPids) {
            try {
                string strFile = NewestEventsFile(alstPids);
                if (strFile == null) return -1;
                List<string> lstLines = new List<string>(cAgentHistory.ReadTailLines(strFile, 2 * 1024 * 1024));
                bool blnSawTurnEnd = false;
                for (int i = lstLines.Count - 1; i >= 0; i--) {
                    string strType = TypeOf(lstLines[i]);
                    if (strType == null) continue;
                    // The turn ended with the task_complete tool: done, whatever follows it.
                    if (IsTaskComplete(strType, lstLines[i])) return 0;
                    if (!blnSawTurnEnd) {
                        // A question to you that has no answer yet (Story 6873): waiting on you.
                        if (IsAskStart(strType, lstLines[i])) return cAgentHistory.CNST_ASKING;
                        if (strType == "session.task_complete" || strType == "session.shutdown" || strType == "abort"
                            || strType.EndsWith(".abort") || strType == "session.error") return 0;
                        if (strType == "assistant.turn_end") { blnSawTurnEnd = true; continue; }
                        if (strType == "user.message" || strType == "assistant.turn_start" || strType == "assistant.message"
                            || strType == "human_response.recorded"
                            || strType.StartsWith("tool.") || strType.StartsWith("subagent.")
                            || strType == "session.compaction_start") return 1;
                        continue;
                    }
                    // After the last turn_end, looking back through that turn.
                    if (strType.StartsWith("tool.")) {
                        // A turn whose tools included task_complete is the end, not a pause between rounds.
                        for (int j = i; j >= 0; j--) {
                            string strBack = TypeOf(lstLines[j]);
                            if (strBack == "assistant.turn_start" || strBack == "user.message") break;
                            if (strBack != null && IsTaskComplete(strBack, lstLines[j])) return 0;
                        }
                        double dblQuiet = (DateTime.UtcNow - File.GetLastWriteTimeUtc(strFile)).TotalSeconds;
                        return dblQuiet > CNST_TURN_GRACE_SECONDS ? 0 : 1;
                    }
                    if (strType == "assistant.turn_start" || strType == "user.message") return 0;   // a turn with no tools
                }
                return blnSawTurnEnd ? 0 : -1;
            } catch (Exception) {
                return -1;
            }
        }

        // Questions Copilot asks you (Story 6873, Tony: "copilot needed infomration and asked me a
        // question. However, the question was only in the terminal, so it appeared to be thinking
        // indefitely"). Copilot asks with a tool, ask_user, so its record has a
        // tool.execution_start naming that tool, with the question and any choices in its
        // arguments, and later a tool.execution_complete with the same toolCallId holding your
        // answer in its result. That shape is read from third-party descriptions, not yet seen in
        // a real record, so the names are matched loosely: a tool whose name says it asks the
        // user, or an event whose type names user input or an elicitation being requested and
        // then completed. Arguments may be an object or a JSON string.
        private static readonly Regex RX_TOOL_NAME = new Regex(@"""toolName""\s*:\s*""([^""]+)""");
        private static readonly Regex RX_CALL_ID   = new Regex(@"""toolCallId""\s*:\s*""([^""]+)""");

        private static bool IsAskTool(string astrName) {
            if (String.IsNullOrEmpty(astrName)) return false;
            string s = astrName.ToLowerInvariant().Replace("-", "_");
            return s.Contains("ask_user") || s.Contains("askuser") || s == "ask" || s.Contains("user_input")
                || s.Contains("elicit") || s.Contains("ask_question") || s.Contains("askquestion");
        }

        // An event of the user-input kind: "request" (a question) or "answer", else null.
        private static string InputEventKind(string astrType) {
            if (astrType == null) return null;
            string s = astrType.ToLowerInvariant();
            if (!(s.Contains("user_input") || s.Contains("userinput") || s.Contains("elicitation"))) return null;
            if (s.Contains("request") || s.Contains("start") || s.Contains("ask")) return "request";
            if (s.Contains("complet") || s.Contains("respon") || s.Contains("result") || s.Contains("answer")) return "answer";
            return null;
        }

        private static bool IsAskStart(string astrType, string astrLine) {
            if (astrType == "tool.execution_start") {
                Match m = RX_TOOL_NAME.Match(astrLine);
                return m.Success && IsAskTool(m.Groups[1].Value);
            }
            return InputEventKind(astrType) == "request";
        }

        // Copilot can end a turn with its task_complete tool and put the ANSWER in that tool's
        // arguments instead of an assistant.message (Tony, 2026-12-01: "The answer never appeared on
        // the form where I compose, and it locked at thinking in copilot"; the terminal showed "Task
        // complete" and then the answer). True when the line is that tool starting, or the
        // session.task_complete event.
        private static bool IsTaskComplete(string astrType, string astrLine) {
            if (astrType == "session.task_complete") return true;
            if (astrType != "tool.execution_start" && astrType != "tool.execution_complete") return false;
            Match m = RX_TOOL_NAME.Match(astrLine);
            if (!m.Success) return false;
            string s = m.Groups[1].Value.ToLowerInvariant().Replace("-", "_");
            return s == "task_complete" || s == "taskcomplete" || s.EndsWith(".task_complete");
        }

        private static readonly string[] TASK_TEXT_KEYS = { "summary", "message", "result", "content", "text", "answer" };

        // The answer a task_complete tool carries in its arguments: the first text under a known
        // key, else any text. Null when it holds none.
        private static string TaskCompleteText(JavaScriptSerializer ajs, string astrLine) {
            string strType = TypeOf(astrLine);
            // Only the tool carries the answer. session.task_complete holds a short summary ("done")
            // that would show as a second, empty-looking answer.
            if (strType != "tool.execution_start" || !IsTaskComplete(strType, astrLine)) return null;
            Dictionary<string, object> row;
            try { row = ajs.DeserializeObject(astrLine) as Dictionary<string, object>; } catch (Exception) { return null; }
            Dictionary<string, object> data = row != null && row.ContainsKey("data") ? row["data"] as Dictionary<string, object> : null;
            if (data == null) return null;
            Dictionary<string, object> src = strType == "tool.execution_start" ? ArgsOf(ajs, data) : data;
            if (src == null) return null;
            foreach (string strKey in TASK_TEXT_KEYS) {
                string strText = src.ContainsKey(strKey) ? TextOf(src[strKey]) : null;
                if (!String.IsNullOrEmpty(strText) && strText.Trim().Length > 0) return strText;
            }
            foreach (KeyValuePair<string, object> kv in src) {
                string strText = kv.Value as string;
                if (!String.IsNullOrEmpty(strText) && strText.Trim().Length > 0) return strText;
            }
            return null;
        }

        // The conversation entry for a question or answer line, or null when the line is neither.
        private static cHistoryEntry AskEntry(JavaScriptSerializer ajs, string astrLine, HashSet<string> asetAsk, bool ablnAnswersOnly) {
            string strType = TypeOf(astrLine);
            if (strType == null) return null;
            bool blnStart = strType == "tool.execution_start", blnDone = strType == "tool.execution_complete";
            string strKind = InputEventKind(strType);
            // Your answer to an ask_user form (Story 6886, a real record from work): its own event,
            // between the tool's start and its completion.
            if (strType == "human_response.recorded") return HumanResponse(ajs, astrLine, asetAsk, ablnAnswersOnly);
            if (!blnStart && !blnDone && strKind == null) return null;
            if (blnStart) {
                Match m = RX_TOOL_NAME.Match(astrLine);
                if (!m.Success || !IsAskTool(m.Groups[1].Value)) return null;
            }
            if (blnDone) {
                Match m = RX_CALL_ID.Match(astrLine);
                if (!m.Success || !asetAsk.Contains(m.Groups[1].Value)) return null;
            }
            Dictionary<string, object> row;
            try { row = ajs.DeserializeObject(astrLine) as Dictionary<string, object>; } catch (Exception) { return null; }
            Dictionary<string, object> data = row != null && row.ContainsKey("data") ? row["data"] as Dictionary<string, object> : null;
            if (data == null) return null;
            if (blnStart || strKind == "request") {
                string strId = data.ContainsKey("toolCallId") ? data["toolCallId"] as string : null;
                if (strId != null) asetAsk.Add(strId);
                Dictionary<string, object> args = ArgsOf(ajs, data);
                List<cQuestionItem> lstItems = SchemaQuestions(args);
                if (lstItems == null) {
                    lstItems = new List<cQuestionItem>();
                    lstItems.Add(QuestionOf(args ?? data));
                }
                return cAgentHistory.QuestionEntry(lstItems);
            }
            if (ablnAnswersOnly) return null;
            object oResult = data.ContainsKey("result") ? data["result"] : (data.ContainsKey("response") ? data["response"] : null);
            string strAnswer = TextOf(oResult);
            if (String.IsNullOrEmpty(strAnswer)) strAnswer = TextOf(data.ContainsKey("answer") ? data["answer"] : null);
            if (strAnswer != null && strAnswer.StartsWith(CNST_RESPONDED, StringComparison.OrdinalIgnoreCase))
                strAnswer = strAnswer.Substring(CNST_RESPONDED.Length).Trim();
            return cAgentHistory.AnswerEntry(strAnswer);
        }

        private const string CNST_RESPONDED = "User responded:";

        // Copilot's ask_user arguments are a form (Story 6886, from a real record Rex captured at
        // work, 2026-11-30): {message, requestedSchema: {properties: {<field>: {...}}}}. Each
        // field is one question. Its choices: enum (strings), oneOf / anyOf ({const, title}),
        // type array with items.enum or items.anyOf (pick several), boolean (yes or no). A field
        // with none of those is free text. Key order inside a field varies, so it is read by name.
        // Null when the arguments are not a form.
        private static List<cQuestionItem> SchemaQuestions(Dictionary<string, object> aargs) {
            Dictionary<string, object> props = PropsOf(aargs);
            if (props == null || props.Count == 0) return null;
            string strMessage = aargs.ContainsKey("message") ? aargs["message"] as string : null;
            List<cQuestionItem> lst = new List<cQuestionItem>();
            foreach (KeyValuePair<string, object> kv in props) {
                Dictionary<string, object> p = kv.Value as Dictionary<string, object>;
                if (p == null) continue;
                string strTitle = SchemaStr(p, "title"), strDesc = SchemaStr(p, "description");
                cQuestionItem it = new cQuestionItem();
                if (lst.Count == 0 && !String.IsNullOrEmpty(strMessage)) {
                    it.Text = strMessage;
                    it.Header = strTitle ?? "";
                } else {
                    it.Text = strTitle ?? strDesc ?? kv.Key;
                }
                string strType = SchemaStr(p, "type");
                Dictionary<string, object> items = p.ContainsKey("items") ? p["items"] as Dictionary<string, object> : null;
                if (strType == "array" && items != null) {
                    it.Multi = true;
                    AddSchemaChoices(it, items);
                } else if (strType == "boolean") {
                    it.Choices.Add(new cQuestionChoice("Yes", null));
                    it.Choices.Add(new cQuestionChoice("No", null));
                } else {
                    AddSchemaChoices(it, p);
                }
                lst.Add(it);
            }
            return lst.Count == 0 ? null : lst;
        }

        private static Dictionary<string, object> PropsOf(Dictionary<string, object> aargs) {
            if (aargs == null || !aargs.ContainsKey("requestedSchema")) return null;
            Dictionary<string, object> schema = aargs["requestedSchema"] as Dictionary<string, object>;
            return schema != null && schema.ContainsKey("properties") ? schema["properties"] as Dictionary<string, object> : null;
        }

        private static string SchemaStr(Dictionary<string, object> ad, string astrKey) {
            string s = ad.ContainsKey(astrKey) ? ad[astrKey] as string : null;
            return String.IsNullOrEmpty(s) ? null : s;
        }

        // enum strings, or oneOf / anyOf entries labeled by their title (their const when untitled).
        private static void AddSchemaChoices(cQuestionItem ait, Dictionary<string, object> ad) {
            object[] a = ad.ContainsKey("enum") ? ad["enum"] as object[] : null;
            if (a != null) {
                foreach (object o in a) { string s = Convert.ToString(o); if (!String.IsNullOrEmpty(s)) ait.Choices.Add(new cQuestionChoice(s, null)); }
                return;
            }
            foreach (string strKey in new string[] { "oneOf", "anyOf" }) {
                a = ad.ContainsKey(strKey) ? ad[strKey] as object[] : null;
                if (a == null) continue;
                foreach (object o in a) {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    string s = SchemaStr(d, "title") ?? Convert.ToString(d.ContainsKey("const") ? d["const"] : null);
                    if (!String.IsNullOrEmpty(s)) ait.Choices.Add(new cQuestionChoice(s, SchemaStr(d, "description")));
                }
                return;
            }
        }

        // human_response.recorded: data.response.content holds your answer keyed by field name.
        // A oneOf / anyOf value is its const, shown by its title so the choice is marked; several
        // picks are joined with commas, one line per field. The tool's completion that follows
        // says the same thing, so its call id is dropped to keep the answer from showing twice.
        private static cHistoryEntry HumanResponse(JavaScriptSerializer ajs, string astrLine, HashSet<string> asetAsk, bool ablnAnswersOnly) {
            Dictionary<string, object> row;
            try { row = ajs.DeserializeObject(astrLine) as Dictionary<string, object>; } catch (Exception) { return null; }
            Dictionary<string, object> data = row != null && row.ContainsKey("data") ? row["data"] as Dictionary<string, object> : null;
            if (data == null) return null;
            string strId = data.ContainsKey("toolCallId") ? data["toolCallId"] as string : null;
            if (strId != null) asetAsk.Remove(strId);
            if (ablnAnswersOnly) return null;
            Dictionary<string, object> resp = data.ContainsKey("response") ? data["response"] as Dictionary<string, object> : null;
            Dictionary<string, object> content = resp != null && resp.ContainsKey("content") ? resp["content"] as Dictionary<string, object> : null;
            if (content == null) return cAgentHistory.AnswerEntry(TextOf(resp));
            Dictionary<string, object> props = PropsOf(resp);
            List<string> lst = new List<string>();
            foreach (KeyValuePair<string, object> kv in content) {
                Dictionary<string, object> p = props != null && props.ContainsKey(kv.Key) ? props[kv.Key] as Dictionary<string, object> : null;
                Dictionary<string, object> items = p != null && p.ContainsKey("items") ? p["items"] as Dictionary<string, object> : null;
                object[] a = kv.Value as object[];
                List<string> lstVals = new List<string>();
                if (a != null) { foreach (object o in a) lstVals.Add(TitleOf(items ?? p, o)); }
                else if (kv.Value is bool) lstVals.Add((bool)kv.Value ? "Yes" : "No");
                else lstVals.Add(TitleOf(p, kv.Value));
                string s = String.Join(", ", lstVals.ToArray()).Trim();
                if (s.Length > 0) lst.Add(s);
            }
            return cAgentHistory.AnswerEntry(String.Join("\n", lst.ToArray()));
        }

        private static string TitleOf(Dictionary<string, object> ap, object aoValue) {
            string strValue = Convert.ToString(aoValue);
            if (ap == null) return strValue;
            foreach (string strKey in new string[] { "oneOf", "anyOf" }) {
                object[] a = ap.ContainsKey(strKey) ? ap[strKey] as object[] : null;
                if (a == null) continue;
                foreach (object o in a) {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d != null && d.ContainsKey("const") && Convert.ToString(d["const"]) == strValue)
                        return SchemaStr(d, "title") ?? strValue;
                }
            }
            return strValue;
        }

        private static Dictionary<string, object> ArgsOf(JavaScriptSerializer ajs, Dictionary<string, object> adata) {
            foreach (string strKey in new string[] { "arguments", "args", "input", "params", "parameters" }) {
                if (!adata.ContainsKey(strKey)) continue;
                Dictionary<string, object> d = adata[strKey] as Dictionary<string, object>;
                if (d != null) return d;
                string s = adata[strKey] as string;
                if (s != null) { try { d = ajs.DeserializeObject(s) as Dictionary<string, object>; } catch (Exception) { d = null; } }
                if (d != null) return d;
            }
            return null;
        }

        private static cQuestionItem QuestionOf(Dictionary<string, object> aargs) {
            cQuestionItem it = new cQuestionItem();
            foreach (string strKey in new string[] { "question", "prompt", "message", "text", "title" }) {
                string s = aargs.ContainsKey(strKey) ? aargs[strKey] as string : null;
                if (!String.IsNullOrEmpty(s)) { it.Text = s; break; }
            }
            string strHeader = aargs.ContainsKey("header") ? aargs["header"] as string : null;
            if (!String.IsNullOrEmpty(strHeader)) it.Header = strHeader;
            // The choices: under a name we know, else the first list among the arguments (Story
            // 6886: at work the question showed but its choices did not).
            List<string> lstKeys = new List<string>(new string[] { "choices", "options", "answers", "suggestions", "suggested_answers", "enum", "items" });
            foreach (KeyValuePair<string, object> kv in aargs) if (!lstKeys.Contains(kv.Key) && kv.Value is object[]) lstKeys.Add(kv.Key);
            foreach (string strKey in lstKeys) {
                object[] a = aargs.ContainsKey(strKey) ? aargs[strKey] as object[] : null;
                if (a == null || a.Length == 0) continue;
                foreach (object o in a) {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    string strLabel = d == null ? TextOf(o) : (TextOf(d.ContainsKey("label") ? d["label"] : null) ?? TextOf(d));
                    string strDesc  = d != null && d.ContainsKey("description") ? d["description"] as string : null;
                    if (!String.IsNullOrEmpty(strLabel)) it.Choices.Add(new cQuestionChoice(strLabel, strDesc));
                }
                break;
            }
            if (it.Text.Length == 0) it.Text = "(The question is in the terminal.)";
            return it;
        }

        // Text out of a string, or an object's label / content / text / value, or an array of those.
        private static string TextOf(object ao) {
            if (ao == null) return null;
            string s = ao as string;
            if (s != null) return s;
            Dictionary<string, object> d = ao as Dictionary<string, object>;
            if (d != null) {
                foreach (string strKey in new string[] { "label", "content", "text", "value", "answer", "title", "name" }) {
                    string t = d.ContainsKey(strKey) ? TextOf(d[strKey]) : null;
                    if (!String.IsNullOrEmpty(t)) {
                        string strDesc = strKey == "label" && d.ContainsKey("description") ? d["description"] as string : null;
                        return String.IsNullOrEmpty(strDesc) ? t : t + ": " + strDesc;
                    }
                }
                return null;
            }
            object[] a = ao as object[];
            if (a != null) {
                List<string> lst = new List<string>();
                foreach (object o in a) { string t = TextOf(o); if (!String.IsNullOrEmpty(t)) lst.Add(t); }
                return lst.Count == 0 ? null : String.Join("\n", lst.ToArray());
            }
            return Convert.ToString(ao);
        }

        private static string CopilotDir() {
            string strDir = Environment.GetEnvironmentVariable("COPILOT_HOME");
            if (String.IsNullOrEmpty(strDir)) {
                string strProfile = Environment.GetEnvironmentVariable("USERPROFILE");
                if (String.IsNullOrEmpty(strProfile)) return null;
                strDir = Path.Combine(strProfile, ".copilot");
            }
            return Directory.Exists(strDir) ? strDir : null;
        }

        // Finding a pane's sessions is remembered for a few seconds (Story 6848, Tony: "when I
        // load conversation at work, my cursor becomes very sluggish"). It used to list every
        // session folder and every file in each, for every process in the pane, several times a
        // second for each pane. A Copilot that has been used for months keeps hundreds of session
        // folders: about 120 ms a check with 400 of them. Now one walk of the folders serves
        // every pane and process for CNST_SESSION_CACHE_MS, and each process's answer is kept
        // as long. A new session (a new Copilot, or after /clear) shows up within that time.
        private const int CNST_SESSION_CACHE_MS = 10000;
        private static readonly object moCacheLock = new object();
        private static readonly Dictionary<string, List<string>> mdicPidSessions = new Dictionary<string, List<string>>();
        private static readonly Dictionary<string, DateTime> mdicPidSessionsAt = new Dictionary<string, DateTime>();
        private static Dictionary<string, List<string>> mdicMarkers;     // pid digits -> session folders, oldest first
        private static string   mstrMarkersOf;
        private static DateTime mdtMarkers = DateTime.MinValue;
        private static readonly Regex RX_DIGITS = new Regex(@"[0-9]+");

        // The sessions of process aintPid, the one written to last at the end (remembered, see
        // above). Last written, not last made (Story 6849, Tony: "I had resumed on a pane, and that
        // pane is not functioning in conversation mode"): a resumed session is an old folder, and
        // the process's own fresh session from its start sits beside it, newer but empty. The
        // session Copilot is using now is the one whose record it writes.
        private static List<string> SessionsOf(string astrDir, string astrStates, uint aintPid) {
            string strKey = astrStates + "|" + aintPid;
            List<string> lst = null;
            lock (moCacheLock) {
                List<string> lstHit;
                DateTime dtAt;
                if (mdicPidSessions.TryGetValue(strKey, out lstHit) && mdicPidSessionsAt.TryGetValue(strKey, out dtAt)
                    && (DateTime.UtcNow - dtAt).TotalMilliseconds < CNST_SESSION_CACHE_MS)
                    lst = new List<string>(lstHit);
            }
            if (lst == null) {
                lst = FindSessionsOf(astrDir, astrStates, aintPid);
                lock (moCacheLock) {
                    if (mdicPidSessions.Count > 500) { mdicPidSessions.Clear(); mdicPidSessionsAt.Clear(); }
                    mdicPidSessions[strKey]   = new List<string>(lst);
                    mdicPidSessionsAt[strKey] = DateTime.UtcNow;
                }
            }
            return ByLastWrite(astrStates, lst);
        }

        // The sessions ordered by when their record was last written, oldest first.
        private static List<string> ByLastWrite(string astrStates, List<string> alst) {
            if (alst.Count < 2) return alst;
            List<KeyValuePair<DateTime, string>> lstTimed = new List<KeyValuePair<DateTime, string>>();
            foreach (string strSession in alst) lstTimed.Add(new KeyValuePair<DateTime, string>(LastWrite(astrStates, strSession), strSession));
            // A stable sort: sessions written at the same moment keep their order.
            List<string> lstOut = new List<string>();
            while (lstTimed.Count > 0) {
                int intOldest = 0;
                for (int i = 1; i < lstTimed.Count; i++) if (lstTimed[i].Key < lstTimed[intOldest].Key) intOldest = i;
                lstOut.Add(lstTimed[intOldest].Value);
                lstTimed.RemoveAt(intOldest);
            }
            return lstOut;
        }

        private static DateTime LastWrite(string astrStates, string astrSession) {
            try {
                string strFile = EventsFile(astrStates, astrSession);
                if (strFile != null) return File.GetLastWriteTimeUtc(strFile);
                string strFolder = Path.Combine(astrStates, astrSession);
                if (Directory.Exists(strFolder)) return Directory.GetLastWriteTimeUtc(strFolder);
            } catch (Exception) { }
            return DateTime.MinValue;
        }

        // Every session folder with a marker file carrying a pid (inuse.<pid>.lock and the like),
        // by pid. One walk of the folders, remembered for CNST_SESSION_CACHE_MS.
        private static Dictionary<string, List<string>> MarkerMap(string astrStates) {
            lock (moCacheLock) {
                if (mdicMarkers != null && mstrMarkersOf == astrStates
                    && (DateTime.UtcNow - mdtMarkers).TotalMilliseconds < CNST_SESSION_CACHE_MS)
                    return mdicMarkers;
            }
            Dictionary<string, List<DirectoryInfo>> dicFound = new Dictionary<string, List<DirectoryInfo>>();
            foreach (DirectoryInfo diFolder in new DirectoryInfo(astrStates).GetDirectories()) {
                FileInfo[] afiles;
                try { afiles = diFolder.GetFiles(); } catch (Exception) { continue; }
                foreach (FileInfo fi in afiles) {
                    string strLower = fi.Name.ToLowerInvariant();
                    if (!(strLower.Contains("lock") || strLower.Contains("inuse") || strLower.Contains("pid"))) continue;
                    foreach (Match m in RX_DIGITS.Matches(fi.Name)) {
                        List<DirectoryInfo> lstFor;
                        if (!dicFound.TryGetValue(m.Value, out lstFor)) { lstFor = new List<DirectoryInfo>(); dicFound[m.Value] = lstFor; }
                        if (!lstFor.Contains(diFolder)) lstFor.Add(diFolder);
                    }
                }
            }
            Dictionary<string, List<string>> dicMap = new Dictionary<string, List<string>>();
            foreach (KeyValuePair<string, List<DirectoryInfo>> kv in dicFound) {
                kv.Value.Sort(delegate(DirectoryInfo a, DirectoryInfo b) { return a.CreationTimeUtc.CompareTo(b.CreationTimeUtc); });
                List<string> lstNames = new List<string>();
                foreach (DirectoryInfo di in kv.Value) lstNames.Add(di.Name);
                dicMap[kv.Key] = lstNames;
            }
            lock (moCacheLock) {
                mdicMarkers   = dicMap;
                mstrMarkersOf = astrStates;
                mdtMarkers    = DateTime.UtcNow;
            }
            return dicMap;
        }

        private static List<string> FindSessionsOf(string astrDir, string astrStates, uint aintPid) {
            List<string> lst = new List<string>();
            string strPid = aintPid.ToString();

            // 1. A marker file carrying the pid in a session folder.
            List<string> lstMarked;
            if (MarkerMap(astrStates).TryGetValue(strPid, out lstMarked)) lst.AddRange(lstMarked);
            if (lst.Count > 0) return lst;

            // 2. The process's own log names its sessions.
            string strLogs = Path.Combine(astrDir, "logs");
            if (!Directory.Exists(strLogs)) return lst;
            foreach (string strLog in Directory.GetFiles(strLogs, "process-*-" + strPid + ".log")) {
                foreach (string strLine in cAgentHistory.ReadTailLines(strLog)) {
                    foreach (Match m in RX_GUID.Matches(strLine)) {
                        string strId = m.Value;
                        if (lst.Contains(strId)) continue;
                        if (Directory.Exists(Path.Combine(astrStates, strId))
                            || File.Exists(Path.Combine(astrStates, strId + ".jsonl"))) lst.Add(strId);
                    }
                }
            }
            if (lst.Count > CNST_LOG_TAIL_SESSIONS) lst.RemoveRange(0, lst.Count - CNST_LOG_TAIL_SESSIONS);
            return lst;
        }

        private static void ReadPrompts(string astrStates, string astrSession, List<string> alst) {
            string strFile = Path.Combine(Path.Combine(astrStates, astrSession), "events.jsonl");
            if (!File.Exists(strFile)) strFile = Path.Combine(astrStates, astrSession + ".jsonl");
            if (!File.Exists(strFile)) return;
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = Int32.MaxValue;
            foreach (string strLine in cAgentHistory.ReadTailLines(strFile)) {
                if (strLine.IndexOf("user.message", StringComparison.Ordinal) < 0) continue;
                Dictionary<string, object> row;
                try { row = js.DeserializeObject(strLine) as Dictionary<string, object>; } catch (Exception) { continue; }
                if (row == null || !"user.message".Equals(row.ContainsKey("type") ? row["type"] as string : null)) continue;
                Dictionary<string, object> data = row.ContainsKey("data") ? row["data"] as Dictionary<string, object> : null;
                string strText = data != null && data.ContainsKey("content") ? data["content"] as string : null;
                if (String.IsNullOrEmpty(strText)) continue;
                if (alst.Count > 0 && alst[alst.Count - 1] == strText) continue;
                alst.Add(strText);
            }
        }
    }
}

using System.Collections.Generic;

namespace AgentDockStandalone {

    // One entry the compose box's Up arrow steps through (Story 6828): a prompt you sent, or one
    // of the agent's answers.
    internal sealed class cHistoryEntry {
        public string Text;
        public readonly bool IsAnswer;

        // A question the agent asked (Story 6873/6874): its questions and choices, drawn in the
        // chosen question style. Text still holds it all as plain text (Copy, Reply, Popup).
        public List<cQuestionItem> Questions;

        // Your answer to a question, alone, when this entry is one (null otherwise).
        public string Answer;

        public cHistoryEntry(string astrText, bool ablnIsAnswer) { Text = astrText; IsAnswer = ablnIsAnswer; }
    }

    // What Up steps through, chosen in the compose box and remembered (ComposeUpMode).
    // Live (Story 6845, "Run conversation"): the conversation shows as bubbles above the text box
    // and stays current, and Up steps through your prompts.
    internal enum eUpMode { Prompts = 0, Conversation = 1, Answers = 2, Live = 3 }
}

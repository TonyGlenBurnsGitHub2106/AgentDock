using System;
using System.Collections.Generic;

namespace AgentDockStandalone {

    // How a question from the agent is drawn in the conversation (Story 6874, Tony: "there are
    // very nice bubbled and such, but ugly question presentation. Can you add to the themes
    // pallette, nice options for how questions are presented and then pick the one you like
    // that best as the default"). Picked in the Palette beside the bubbles, saved globally or per
    // pane like them. Each style draws the question and its choices from cQuestionItem, in the
    // theme's answer colors. Your answer is drawn as your own bubble with a check mark, in every
    // style but Text.
    internal enum eQuestionKind { Text, Card, Buttons, Callout, Form, Banner }

    internal sealed class cQuestionStyle {

        public string        Name;
        public string        Description;
        public eQuestionKind Kind;

        // Felix's pick (2026-11-30): Card. It reads as a question at a glance (the band across
        // its top says so), each choice stands apart with its number, and it sits well beside
        // every bubble style, plain or fancy.
        public const string CNST_DEFAULT = "Card";

        private static readonly cQuestionStyle[] maAll = new cQuestionStyle[] {
            new cQuestionStyle { Name = "Text", Kind = eQuestionKind.Text,
                                 Description = "As plain text in an answer bubble, choices numbered under it." },
            new cQuestionStyle { Name = "Card", Kind = eQuestionKind.Card,
                                 Description = "A card with a Question band across its top and each choice in its own numbered box." },
            new cQuestionStyle { Name = "Buttons", Kind = eQuestionKind.Buttons,
                                 Description = "The question in bold, each choice a rounded button under it." },
            new cQuestionStyle { Name = "Callout", Kind = eQuestionKind.Callout,
                                 Description = "A box with a bar of color down its side and a numbered list of choices." },
            new cQuestionStyle { Name = "Form", Kind = eQuestionKind.Form,
                                 Description = "Like a form: a round option button beside each choice." },
            new cQuestionStyle { Name = "Banner", Kind = eQuestionKind.Banner,
                                 Description = "Across the whole width, centered, with the choices as chips in a row." },
        };

        public static IEnumerable<cQuestionStyle> All { get { return maAll; } }

        // The style of that name, or Card when the name is unknown.
        public static cQuestionStyle Named(string astrName) {
            foreach (cQuestionStyle s in maAll)
                if (String.Equals(s.Name, astrName, StringComparison.OrdinalIgnoreCase)) return s;
            foreach (cQuestionStyle s in maAll)
                if (s.Name == CNST_DEFAULT) return s;
            return maAll[0];
        }

        public static bool Exists(string astrName) {
            foreach (cQuestionStyle s in maAll)
                if (String.Equals(s.Name, astrName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    // One question the agent asked (Story 6873): an optional short header ("Color"), the
    // question, and its choices.
    internal sealed class cQuestionItem {
        public string Header = "";
        public string Text = "";
        // Story 7111: a slash command's menu is drawn as a question. Its band says the command
        // ("/RESUME") instead of "QUESTION", and its mark is "/" instead of "?".
        public string Badge = "QUESTION";
        public string Mark  = "?";
        public bool Multi;      // more than one choice may be picked (Story 6886)
        public readonly List<cQuestionChoice> Choices = new List<cQuestionChoice>();
    }

    internal sealed class cQuestionChoice {
        public string Label = "";
        public string Description = "";
        public cQuestionChoice(string astrLabel, string astrDescription) {
            Label = (astrLabel ?? "").Trim();
            Description = (astrDescription ?? "").Trim();
        }
    }
}

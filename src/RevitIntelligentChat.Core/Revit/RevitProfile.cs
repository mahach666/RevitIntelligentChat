using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Everything that distinguishes the chat inside Autodesk Revit from the same chat in another application: the data folder name, UI texts,
    /// and the part of the system prompt about Revit tools. The window, agent, history and modules are shared (the NetIntelligentChat package).
    /// </summary>
    public static class RevitProfile
    {
        /// <summary>Data folder in %LocalAppData% and the encryption salt.</summary>
        public const string ProductId = "RevitIntelligentChat";

        public static ChatProfile Create(string languageCode = null)
        {
            // UI texts are written in English (they are keys) and translated to Russian via the RevitRussian table; the chat chooses the UI language itself.
            Loc.Register(LanguageCodes.Russian, RevitRussian.Entries);
            return CreateProfile(RevitUiText.ChatTitle(languageCode));
        }

        private static ChatProfile CreateProfile(string title) => new ChatProfile
        {
            ProductId = ProductId,
            AppName = "Revit",
            Title = title,
            Version = typeof(RevitProfile).Assembly.GetName().Version.ToString(3),
            ToolServerName = "revit",
            ProvidesExternalCodeMode = true,
            AutomationPrefix = "RevitChat",
            SecretEnvironmentPrefixes = new string[0],
            // “No confirmations” is available only if the user explicitly enabled it in settings; deletion, purging, saving, file writes and export still use a card.
            OfferUnattendedWrites = true,
            // Cards write element ids as #392205; a colour of decimal digits only is written as #FF000000.
            HashNumbersAreIds = true,
            ToolGroups = RevitToolGroups.Declared,
            SystemPrompt = RevitPrompt.System,
            Branding = new ChatBranding
            {
                InputPlaceholder = "Ask the agent about your Revit model…",
                ThemeFollowName = "Revit",
                LanguageFollowName = "Revit",
                WelcomeTitle = "How can I help in Revit?",
                WelcomeSubtitle = "The agent works with the active Revit document: it finds elements, reads and changes parameters, creates views, sheets and schedules. Changes happen only after your confirmation.",
                ContextLabel = "Model",
                ContextFallback = "Revit model",
                AccessHostName = "Revit",
                AccessHostLine = "The agent sees and changes the active Revit model on your behalf.",
                WriteOnNotice = "Writing is on: the agent can change the Revit model. Every change is confirmed with a card; deletion, file writes, saving of files and export are always confirmed.",
                WriteOffNotice = "“Read only” mode: the agent has no tools that change the model.",
                WriteConfirmationNote = "Any change to the Revit model happens only after your confirmation.",
                AllowedContextLabel = "Revit models where the chat is allowed (names separated by commas; empty: any model)",
                BuiltInEngineLabel = "Built-in agent (inside Revit, no external programs)",
                ContextDisabledFormat = "The chat is disabled for model “{0}”. Allowed models: {1}",
                Suggestions = new[]
                {
                    new ChatSuggestion("What is in the model?", "Elements by category, levels and warnings", "Show the main element counts by category and the model warnings", true),
                    new ChatSuggestion("Selected elements", "Parameters of what is selected now", "Show the parameters of the selected elements", true),
                    new ChatSuggestion("Check the model", "Health, parameter completeness and duplicates", "Check the model health, parameter fill and duplicate marks", true),
                    new ChatSuggestion("Find elements", "Search by category and parameters", "Find all ", false),
                },
            },
        };
    }
}

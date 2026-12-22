using NetIntelligentChat.Core.Localization;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Captions of the Revit add-in UI (ribbon button, dockable pane title) in the interface language:
    /// Russian for Russian, English for other languages. The language code is a culture name ("ru-RU", "en-US") or a chat language code ("ru", "en").
    /// </summary>
    public static class RevitUiText
    {
        public static string ChatTitle(string languageCode) =>
            IsRussian(languageCode) ? "Чат с ИИ" : "Chat with AI";

        public static string ButtonToolTip(string languageCode) =>
            IsRussian(languageCode)
                ? "Открыть чат с ИИ-агентом внутри Revit"
                : "Open the chat with the AI agent inside Revit";

        public static string ButtonDescription(string languageCode) =>
            IsRussian(languageCode)
                ? "Агент работает с активной моделью Revit: находит элементы, читает и меняет параметры, создаёт виды, листы и таблицы — только после вашего подтверждения."
                : "The agent works with the active Revit model: finds elements, reads and changes parameters, creates views, sheets and schedules — only after your confirmation.";

        /// <summary>Shown in the pane until the chat is opened there.</summary>
        public static string EmptyPane(string languageCode) =>
            IsRussian(languageCode)
                ? "Откройте модель, чтобы начать чат. Если он не появится, нажмите «Чат с ИИ» на ленте."
                : "Open a model to start the chat. If it does not appear, click \"Chat with AI\" on the ribbon.";

        public static bool IsRussian(string languageCode) =>
            LanguageCodes.FromCulture(languageCode) == LanguageCodes.Russian;
    }
}

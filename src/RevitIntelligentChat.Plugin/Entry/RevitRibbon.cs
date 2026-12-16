using System;
using System.Reflection;
using Autodesk.Revit.UI;
using RevitIntelligentChat.Core.Revit;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>
    /// Панель и кнопка «Чат с ИИ» / «Chat with AI» на ленте Revit. Подписи обновляются при смене языка чата.
    /// Внутреннее имя кнопки RevitIntelligentChat_OpenChat не меняется: по нему ищут UI-тесты.
    /// </summary>
    internal static class RevitRibbon
    {
        private static PushButton _button;

        public static void Build(UIControlledApplication application, string languageCode)
        {
            RibbonPanel panel;
            try
            {
                panel = application.CreateRibbonPanel("RevitIntelligentChat");
            }
            catch (Exception)
            {
                panel = application.CreateRibbonPanel(Tab.AddIns, "RevitIntelligentChat");
            }
            var assembly = Assembly.GetExecutingAssembly().Location;
            var button = new PushButtonData(
                "RevitIntelligentChat_OpenChat",
                RevitUiText.ChatTitle(languageCode),
                assembly,
                "RevitIntelligentChat.Plugin.Entry.OpenChatCommand")
            {
                ToolTip = RevitUiText.ButtonToolTip(languageCode),
                LongDescription = RevitUiText.ButtonDescription(languageCode),
            };
            _button = panel.AddItem(button) as PushButton;
        }

        public static void ApplyLanguage(string languageCode)
        {
            var button = _button;
            if (button == null)
                return;
            try
            {
                button.ItemText = RevitUiText.ChatTitle(languageCode);
                button.ToolTip = RevitUiText.ButtonToolTip(languageCode);
                button.LongDescription = RevitUiText.ButtonDescription(languageCode);
            }
            catch (Exception)
            {
                // Лента Revit ещё не готова или уже закрыта — подпись останется прежней до следующего обновления.
            }
        }
    }
}

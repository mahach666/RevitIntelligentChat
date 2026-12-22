using System;
using System.Reflection;
using Autodesk.Revit.UI;
using RevitIntelligentChat.Core.Revit;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>
    /// Ribbon panel and "Chat with AI" button on the Revit ribbon. Labels are updated when the chat language changes.
    /// The internal button name RevitIntelligentChat_OpenChat does not change: UI tests look it up by that name.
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
                LargeImage = RevitRibbonIcon.Create(32),
                Image = RevitRibbonIcon.Create(16),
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
                // The Revit ribbon is not ready yet or is already closed — the label stays unchanged until the next update.
            }
        }
    }
}

using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// First-run settings for the chat in Revit. The chat opens in “Ask first” mode: write tools are available to the model immediately,
    /// and every change is confirmed with a card. Applied only while the user has no settings file.
    /// </summary>
    public static class RevitDefaults
    {
        public static ChatSettings FirstRun() => new ChatSettings { DefaultWriteMode = WriteMode.ReadWrite };
    }
}

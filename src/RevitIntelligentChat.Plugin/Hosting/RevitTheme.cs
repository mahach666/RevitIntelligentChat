using System;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Revit UI theme for the "match Revit" mode: true — dark, false — light, null — unknown (the Windows theme is used then).
    /// Revit 2024+ has a UI Theme; in Revit 2020–2023 the interface is light only.
    /// </summary>
    internal static class RevitTheme
    {
        public static bool? PrefersDark()
        {
#if REVIT2024_OR_LATER
            try
            {
                return Autodesk.Revit.UI.UIThemeManager.CurrentTheme == Autodesk.Revit.UI.UITheme.Dark;
            }
            catch (Exception)
            {
                return null;
            }
#else
            return false;
#endif
        }
    }
}

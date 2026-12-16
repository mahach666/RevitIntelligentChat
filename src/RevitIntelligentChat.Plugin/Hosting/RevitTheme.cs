using System;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Тема оформления Revit для режима «как в Revit»: true — тёмная, false — светлая, null — неизвестно (тогда берётся тема Windows).
    /// В Revit 2024+ есть UI Theme; в Revit 2020–2023 интерфейс только светлый.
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

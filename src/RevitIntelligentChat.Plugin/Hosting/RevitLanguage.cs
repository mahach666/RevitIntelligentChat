using System;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.UI;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Язык интерфейса Revit (Application.Language / ControlledApplication.Language) в виде имени культуры.
    /// Нужен для режима «как в Revit»: чат и подписи ленты берут язык из Revit, а не из Windows.
    /// </summary>
    internal static class RevitLanguage
    {
        private static string _last;

        public static string Last => _last;

        /// <summary>Культура языка Revit из UIApplication (на UI-потоке); null, если определить не удалось.</summary>
        public static string Current(UIApplication uiApp)
        {
            string culture;
            try
            {
                culture = Culture(uiApp?.Application?.Language ?? LanguageType.Unknown);
            }
            catch (Exception)
            {
                return null;
            }
            _last = culture;
            return culture;
        }

        /// <summary>Культура языка Revit на старте приложения (UIControlledApplication, до появления документа).</summary>
        public static string Current(UIControlledApplication application)
        {
            string culture;
            try
            {
                culture = Culture(application?.ControlledApplication?.Language ?? LanguageType.Unknown);
            }
            catch (Exception)
            {
                return null;
            }
            _last = culture;
            return culture;
        }

        public static string Culture(LanguageType language)
        {
            switch (language)
            {
                case LanguageType.English_USA: return "en-US";
                case LanguageType.English_GB: return "en-GB";
                case LanguageType.German: return "de-DE";
                case LanguageType.Spanish: return "es-ES";
                case LanguageType.French: return "fr-FR";
                case LanguageType.Italian: return "it-IT";
                case LanguageType.Dutch: return "nl-NL";
                case LanguageType.Chinese_Simplified: return "zh-CN";
                case LanguageType.Chinese_Traditional: return "zh-TW";
                case LanguageType.Japanese: return "ja-JP";
                case LanguageType.Korean: return "ko-KR";
                case LanguageType.Russian: return "ru-RU";
                case LanguageType.Czech: return "cs-CZ";
                case LanguageType.Polish: return "pl-PL";
                case LanguageType.Hungarian: return "hu-HU";
                case LanguageType.Brazilian_Portuguese: return "pt-BR";
                default: return null;
            }
        }
    }
}

using System;
using Autodesk.Revit.UI;
using RevitIntelligentChat.Core.Revit;
using RevitIntelligentChat.Plugin.Hosting;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>
    /// Точка входа надстройки Revit: создаёт вкладку <RevitIntelligentChat> и кнопку «Чат с ИИ» / «Chat with AI», затем поднимает чат по требованию.
    /// Устанавливает EmbeddedLibraries, чтобы Newtonsoft.Json 13 брался из нужной папки, а не подменялся версией Revit.
    /// </summary>
    public sealed class RevitApp : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            EmbeddedLibraries.Install();
            var language = RevitLanguage.Current(application);
            try
            {
                application.RegisterDockablePane(RevitPaneProvider.PaneId, RevitUiText.ChatTitle(language), new RevitPaneProvider());
            }
            catch (Exception ex)
            {
                WriteFailure("register-pane", ex);
            }
            try
            {
                RevitRibbon.Build(application, language);
            }
            catch (Exception ex)
            {
                WriteFailure("ribbon", ex);
            }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                RevitChatHost.Current?.Dispose();
            }
            catch (Exception ex)
            {
                WriteFailure("shutdown", ex);
            }
            return Result.Succeeded;
        }

        private static void WriteFailure(string stage, Exception ex)
        {
            try
            {
                var directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RevitProfile.ProductId);
                System.IO.Directory.CreateDirectory(directory);
                System.IO.File.AppendAllText(System.IO.Path.Combine(directory, "startup-failure.txt"),
                    DateTime.Now.ToString("s") + " " + stage + " " + ex + Environment.NewLine);
            }
            catch (Exception)
            {
                // Записать некуда — причина остаётся в журнале Revit
            }
        }
    }
}

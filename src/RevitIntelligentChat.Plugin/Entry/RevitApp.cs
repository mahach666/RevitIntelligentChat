using System;
using Autodesk.Revit.UI;
using RevitIntelligentChat.Core.Revit;
using RevitIntelligentChat.Plugin.Hosting;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>
    /// Revit add-in entry point: creates the &lt;RevitIntelligentChat&gt; tab and the "Chat with AI" button, then starts the chat on demand.
    /// Installs EmbeddedLibraries so that Newtonsoft.Json 13 is loaded from the right folder instead of being replaced by Revit's version.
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
                // Nowhere to write — the cause remains in the Revit journal
            }
        }
    }
}

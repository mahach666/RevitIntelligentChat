using System;
using System.IO;
using System.Reflection;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NetIntelligentChat.Core.Settings;
using Newtonsoft.Json;
using RevitIntelligentChat.Core.Revit;
using RevitIntelligentChat.Plugin.Hosting;

namespace RevitIntelligentChat.Plugin.Entry
{
    /// <summary>
    /// Revit add-in entry point: creates the &lt;RevitIntelligentChat&gt; tab and the "Chat with AI" button, then starts the chat on demand.
    /// When the External MCP server is switched on in the saved settings, the chat host is created at startup so external agents can connect
    /// without opening the panel first. Installs EmbeddedLibraries so that Newtonsoft.Json 13, Jint and Acornima are loaded from the embedded resources instead of being
    /// replaced by Revit's or another add-in's versions.
    /// </summary>
    public sealed class RevitApp : IExternalApplication
    {
        internal static readonly FamilyEditRevision FamilyRevision = new FamilyEditRevision();

        private static void OnFamilyRevisionChanged(object sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs args) =>
            FamilyRevision.MarkChanged();

        public Result OnStartup(UIControlledApplication application)
        {
            EmbeddedLibraries.Install();
            var language = RevitLanguage.Current(application);
            try
            {
                application.RegisterDockablePane(RevitPaneProvider.PaneId, RevitUiText.ChatTitle(language), new RevitPaneProvider(language));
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
            application.ControlledApplication.DocumentChanged += OnFamilyRevisionChanged;
            FamilyRevision.Start();
            application.Idling += RefreshChatContext;
            StartExternalMcpIfConfigured(application);
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                FamilyRevision.Stop();
                application.ControlledApplication.DocumentChanged -= OnFamilyRevisionChanged;
                application.Idling -= RefreshChatContext;
                RevitChatHost.Shutdown();
            }
            catch (Exception ex)
            {
                WriteFailure("shutdown", ex);
            }
            return Result.Succeeded;
        }

        private static void RefreshChatContext(object sender, IdlingEventArgs args)
        {
            if (!(sender is UIApplication uiApp)) return;
            var restore = uiApp.ActiveUIDocument != null && RevitPaneProvider.Current?.TakeRestoreRequest() == true;
            if (!restore && RevitChatHost.Current == null) return;
            try
            {
                RevitChatHost.EnsureStarted(uiApp);
                if (restore && RevitPaneProvider.Current.Root.Children.Count == 0)
                    RevitChatHost.Current?.OpenChat();
            }
            catch (Exception ex)
            {
                WriteFailure("refresh-pane", ex);
            }
        }

        /// <summary>
        /// The chat host starts the External MCP endpoint from the saved setting when it is built. Create the host at startup only when the
        /// setting is on; the switch itself is in Settings -> Extensions -> External MCP and is off by default.
        /// </summary>
        private static void StartExternalMcpIfConfigured(UIControlledApplication application)
        {
            if (!ExternalMcpEnabledInSettings())
                return;
            try
            {
                var uiApp = TryGetUiApplication(application);
                if (uiApp == null)
                {
                    WriteFailure("external-mcp", new InvalidOperationException("UIApplication is not available from UIControlledApplication at startup."));
                    return;
                }
                RevitChatHost.EnsureStarted(uiApp);
            }
            catch (Exception ex)
            {
                WriteFailure("external-mcp", ex);
            }
        }

        private static bool ExternalMcpEnabledInSettings()
        {
            try
            {
                var paths = ChatPaths.ForLocalAppData(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RevitProfile.ProductId);
                if (!File.Exists(paths.SettingsFile))
                    return false;
                var settings = JsonConvert.DeserializeObject<ChatSettings>(File.ReadAllText(paths.SettingsFile));
                return settings?.ExternalMcp != null && settings.ExternalMcp.Enabled;
            }
            catch (Exception)
            {
                // Missing, damaged or unreadable settings leave the endpoint off until the user opens the chat and saves settings.
                return false;
            }
        }

        /// <summary>
        /// Revit exposes only UIControlledApplication to IExternalApplication.OnStartup; the UIApplication lives in its non-public field
        /// (m_uiapplication). Look it up without depending on the field name so the add-in works across Revit 2020-2027.
        /// </summary>
        private static UIApplication TryGetUiApplication(UIControlledApplication application)
        {
            try
            {
                foreach (var field in typeof(UIControlledApplication).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!typeof(UIApplication).IsAssignableFrom(field.FieldType))
                        continue;
                    try
                    {
                        var value = field.GetValue(application) as UIApplication;
                        if (value != null)
                            return value;
                    }
                    catch (Exception)
                    {
                    }
                }
                foreach (var property in typeof(UIControlledApplication).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!typeof(UIApplication).IsAssignableFrom(property.PropertyType) || property.GetIndexParameters().Length != 0)
                        continue;
                    try
                    {
                        var value = property.GetValue(application, null) as UIApplication;
                        if (value != null)
                            return value;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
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
                // Nowhere to write - the cause remains in the Revit journal
            }
        }
    }
}

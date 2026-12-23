using System;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Wpf.Hosting;
using RevitIntelligentChat.Core.Revit;
using RevitIntelligentChat.Plugin.Entry;
using RevitIntelligentChat.Plugin.Revit;
#if NIC_ENGINES
using NetIntelligentChat.Wpf.Modules;
#endif

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// The module's single object per Revit session: assembles the shared chat (NetIntelligentChat) from Revit parts — profile, Revit tools,
    /// dockable pane, active model context. When the active document changes, the chat is recreated (history and settings on disk are preserved).
    /// </summary>
    internal sealed class RevitChatHost : IDisposable
    {
        private static readonly object StartGate = new object();
        private static RevitChatHost _current;
        private static RevitApiExecutor _executor;

        private readonly UIApplication _uiApp;
        private readonly Document _document;
        private readonly string _documentPath;
        private readonly string _documentTitle;
        private readonly RevitChatSurface _surface;
        private bool _disposed;
#if REVIT2024_OR_LATER
        private EventHandler<Autodesk.Revit.UI.Events.ThemeChangedEventArgs> _themeChanged;
#endif

        public static RevitChatHost Current => _current;

        /// <summary>Starts or refreshes the active model's chat from a Revit command or Idling callback.</summary>
        public static void EnsureStarted(UIApplication uiApp)
        {
            if (uiApp == null)
                throw new ArgumentNullException(nameof(uiApp));
            lock (StartGate)
            {
                try
                {
                    var document = uiApp.ActiveUIDocument?.Document;
                    var path = document?.PathName;
                    var title = document?.Title;
                    if (_current != null && (_current._document == null || _current._document.IsValidObject) &&
                        Equals(_current._document, document) &&
                        _current._documentPath == path && _current._documentTitle == title)
                        return;
                    // Recreating the chat would close the settings window and lose what was typed there. The next Idling after it closes gets here again.
                    if (_current?.Chat.SettingsOpen == true)
                        return;

                    var wasOpen = _current?._surface.IsOpen(_current.Chat.Title) == true;
                    var previous = _current;
                    _current = null;
                    previous?.Dispose();
                    if (_executor == null)
                        _executor = RevitApiExecutor.CreateOnUiThread();
                    _current = new RevitChatHost(uiApp, document, path, title);
                    if (wasOpen)
                        _current.OpenChat();
                }
                catch (Exception ex)
                {
                    // A module failure must not prevent Revit from starting: write the reason next to the settings and continue without the chat.
                    ChatHost.TryWriteStartupFailure(RevitProfile.ProductId, ex);
                }
            }
        }

        public static void Shutdown()
        {
            lock (StartGate)
            {
                try
                {
                    _current?.Dispose();
                }
                finally
                {
                    _current = null;
                    var executor = _executor;
                    _executor = null;
                    executor?.Dispose();
                }
            }
        }

        private RevitChatHost(UIApplication uiApp, Document document, string path, string title)
        {
            _uiApp = uiApp;
            _document = document;
            _documentPath = path;
            _documentTitle = title;
            var ui = Dispatcher.CurrentDispatcher;
            _surface = new RevitChatSurface(uiApp);
            EmbeddedLibraries.Install((name, version) => Chat?.Log.Write("embedded-library", new { name, version }));
            var context = document == null
                ? new ChatContext("No document", "Revit has no document open")
                : new ChatContext(title ?? "Revit model", string.IsNullOrWhiteSpace(path) ? "Model is not saved to a file" : path);

            var updates = new RevitUpdates(uiApp.Application.VersionNumber);
            var builder = new ChatHostBuilder(RevitProfile.Create(RevitLanguage.Current(uiApp)), ui)
                .Updates(updates.CheckAsync)
                .Context(context)
                .Surface(_surface)
                .SettingsOwner(uiApp.MainWindowHandle)
                .HostTheme(RevitTheme.PrefersDark)
                .HostLanguage(() => RevitLanguage.Current(uiApp))
                .Tools(services => new RevitCodeModeToolProvider(new RevitTools(
                    new RevitGateway(_executor, document),
                    services.Confirmations,
                    services.Mode,
                    services.Log,
                    null,
                    services.IsToolGroupEnabled,
                    services.FilePolicy)))
                .Defaults(RevitDefaults.FirstRun)
                .StandardModules()
                .Module(new RevitCodeModeModule())
                .UseCodeMode(RevitCodeModeToolProvider.Options())
                .ModuleCalls(new RevitModuleCalls(_executor, document, (name, data) => Chat?.Log.Write(name, data)))
                .EngineTools((application, modules) => ((RevitCodeModeToolProvider)application).With(modules));
#if NIC_ENGINES
            builder.Module(new ExternalEnginesModule());
#endif
            Chat = builder.Build();
            updates.RemoveFinishedDownloads(message => Chat.Log.Write("update-cleanup-failed", new { message }));
            try
            {
                Chat.Log.Write("host-theme", new { dark = RevitTheme.PrefersDark() });
            }
            catch (Exception)
            {
                // the log is unavailable — do not block chat startup
            }
            ApplyLanguage();
            Loc.Changed += OnLanguageChanged;
#if REVIT2024_OR_LATER
            try
            {
                _themeChanged = (sender, args) =>
                {
                    try
                    {
                        ui.BeginInvoke(new Action(RefreshTheme));
                    }
                    catch (Exception)
                    {
                        // The dispatcher is already stopped while Revit is closing.
                    }
                };
                uiApp.ThemeChanged += _themeChanged;
            }
            catch (Exception)
            {
                // The theme event is unavailable: the theme will be applied the next time the chat opens.
            }
#endif
        }

        /// <summary>Shared chat: window, agent, history, settings.</summary>
        public ChatHost Chat { get; }

        public void OpenChat() => Chat.OpenChat();

        private void ApplyLanguage()
        {
            try
            {
                var chat = Chat;
                if (chat == null)
                    return;
                chat.Profile.Title = RevitUiText.ChatTitle(Loc.Language);
                RevitRibbon.ApplyLanguage(Loc.Language);
            }
            catch (Exception ex)
            {
                Chat?.Log.Write("ribbon-language-failed", new { ex.Message });
            }
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (_disposed)
                return;
            ApplyLanguage();
        }

#if REVIT2024_OR_LATER
        private void RefreshTheme()
        {
            if (_disposed)
                return;
            try
            {
                var chat = Chat;
                if (chat != null)
                    chat.SetTheme(chat.Settings.Theme);
            }
            catch (Exception ex)
            {
                Chat?.Log.Write("host-theme-failed", new { ex.Message });
            }
        }
#endif

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try
            {
                Loc.Changed -= OnLanguageChanged;
            }
            catch (Exception)
            {
                // the subscription is already unavailable
            }
#if REVIT2024_OR_LATER
            try
            {
                if (_uiApp != null && _themeChanged != null)
                    _uiApp.ThemeChanged -= _themeChanged;
            }
            catch (Exception)
            {
                // must not interfere with closing Revit
            }
            _themeChanged = null;
#endif
            try
            {
                Chat?.Dispose();
            }
            catch (Exception)
            {
                // closing the chat must not interfere with closing Revit
            }
            _surface.Dispose();
        }
    }
}

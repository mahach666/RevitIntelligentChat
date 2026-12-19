using System;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Tools;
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
        private readonly string _documentKey;
        private readonly RevitChatSurface _surface;
        private bool _disposed;
#if REVIT2024_OR_LATER
        private EventHandler<Autodesk.Revit.UI.Events.ThemeChangedEventArgs> _themeChanged;
#endif

        public static RevitChatHost Current => _current;

        /// <summary>Starts the chat for the active document. Called from the Revit UI thread (from the ribbon command).</summary>
        public static void EnsureStarted(UIApplication uiApp)
        {
            if (uiApp == null)
                throw new ArgumentNullException(nameof(uiApp));
            lock (StartGate)
            {
                var document = uiApp.ActiveUIDocument?.Document;
                var key = document == null ? "<no-document>" : (document.PathName ?? "") + "|" + document.Title;
                if (_current != null && _current._documentKey == key)
                    return;
                if (_current != null)
                {
                    _current.Dispose();
                    _current = null;
                }
                try
                {
                    if (_executor == null)
                        _executor = RevitApiExecutor.CreateOnUiThread();
                    _current = new RevitChatHost(uiApp, key);
                }
                catch (Exception ex)
                {
                    // A module failure must not prevent Revit from starting: write the reason next to the settings and continue without the chat.
                    ChatHost.TryWriteStartupFailure(RevitProfile.ProductId, ex);
                }
            }
        }

        private RevitChatHost(UIApplication uiApp, string documentKey)
        {
            _uiApp = uiApp;
            _documentKey = documentKey;
            var ui = Dispatcher.CurrentDispatcher;
            _surface = new RevitChatSurface(uiApp);
            EmbedLibraries(ui);
            var document = uiApp.ActiveUIDocument?.Document;
            var context = document == null
                ? new ChatContext("No document", "Revit has no document open")
                : new ChatContext(document.Title ?? "Revit model", string.IsNullOrWhiteSpace(document.PathName) ? "Model is not saved to a file" : document.PathName);

            var builder = new ChatHostBuilder(RevitProfile.Create(RevitLanguage.Current(uiApp)), ui)
                .Context(context)
                .Surface(_surface)
                .HostTheme(RevitTheme.PrefersDark)
                .HostLanguage(() => RevitLanguage.Current(uiApp))
                .Tools(services => new CodeModeToolProvider(new RevitTools(
                    new RevitGateway(_executor),
                    services.Confirmations,
                    services.Mode,
                    services.Log,
                    null,
                    services.IsToolGroupEnabled,
                    services.FilePolicy)))
                .Defaults(RevitDefaults.FirstRun)
                .StandardModules();
#if NIC_ENGINES
            builder.Module(new ExternalEnginesModule());
#endif
            Chat = builder.Build();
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

        private void EmbedLibraries(Dispatcher ui)
        {
            EmbeddedLibraries.Install((name, version) => Chat?.Log.Write("embedded-library", new { name, version }));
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
        }
    }
}

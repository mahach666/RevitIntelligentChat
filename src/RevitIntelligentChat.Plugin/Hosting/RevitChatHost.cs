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
    /// dockable pane, active model context. When the active document changes, the conversation goes on: only the context in the header changes, and <see cref="DocumentGate{T}"/> protects the documents.
    /// </summary>
    internal sealed class RevitChatHost : IDisposable
    {
        private static readonly object StartGate = new object();
        private static RevitChatHost _current;
        private static RevitApiExecutor _executor;

        private readonly UIApplication _uiApp;
        private readonly bool _madeWithoutDocument;
        private readonly RevitChatSurface _surface;
        private bool _disposed;
#if REVIT2024_OR_LATER
        private EventHandler<Autodesk.Revit.UI.Events.ThemeChangedEventArgs> _themeChanged;
#endif

        public static RevitChatHost Current => _current;

        /// <summary>Starts the chat or tells it the active model, from a Revit command or Idling callback.</summary>
        public static void EnsureStarted(UIApplication uiApp)
        {
            if (uiApp == null)
                throw new ArgumentNullException(nameof(uiApp));
            lock (StartGate)
            {
                try
                {
                    var document = uiApp.ActiveUIDocument?.Document;
                    // A host made for External MCP while Revit was starting is replaced once: the main window may not have existed yet.
                    // Not if the chat was shown meanwhile, by a confirmation card for example: a conversation may have begun.
                    if (_current != null && !(_current._madeWithoutDocument && document != null && !_current._surface.WasShown))
                    {
                        _current.Chat.SetContext(ContextOf(document));
                        return;
                    }

                    var previous = _current;
                    _current = null;
                    previous?.Dispose();
                    if (_executor == null)
                        _executor = RevitApiExecutor.CreateOnUiThread();
                    _current = new RevitChatHost(uiApp, document);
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

        private static ChatContext ContextOf(Document document) => document == null
            ? new ChatContext("No document", "Revit has no document open")
            : new ChatContext(NameOf(document), string.IsNullOrWhiteSpace(document.PathName) ? "Model is not saved to a file" : document.PathName);

        private static string NameOf(Document document) => document.Title ?? "Revit model";

        private RevitChatHost(UIApplication uiApp, Document document)
        {
            _uiApp = uiApp;
            _madeWithoutDocument = document == null;
            var ui = Dispatcher.CurrentDispatcher;
            _surface = new RevitChatSurface(uiApp);
            EmbeddedLibraries.Install((name, version) => Chat?.Log.Write("embedded-library", new { name, version }));
            DocumentGate<Document> Gate() => new DocumentGate<Document>(d => d.IsValidObject, NameOf, name => Chat?.Settings.IsDatabaseAllowed(name) != false,
                () => Chat?.Settings.IsToolGroupEnabled(Chat.Profile, RevitToolGroups.Read) != false);
            var documents = Gate();

            var updates = new RevitUpdates(uiApp.Application.VersionNumber);
            var builder = new ChatHostBuilder(RevitProfile.Create(RevitLanguage.Current(uiApp)), ui)
                .Updates(updates.CheckAsync)
                .Context(ContextOf(document))
                .Surface(_surface)
                .SettingsOwner(uiApp.MainWindowHandle)
                .HostTheme(RevitTheme.PrefersDark)
                .HostLanguage(() => RevitLanguage.Current(uiApp))
                .Tools(services =>
                {
                    RevitTools ToolsIn(DocumentGate<Document> gate) => new RevitTools(
                        new RevitGateway(_executor, gate),
                        services.Confirmations,
                        services.Mode,
                        services.Log,
                        null,
                        services.IsToolGroupEnabled,
                        services.FilePolicy);
                    // Clients of External MCP have a gate of their own: a document they have looked at is still unknown to the chat's agent.
                    return new RevitCodeModeToolProvider(ToolsIn(documents), external: ToolsIn(Gate()));
                })
                .Defaults(RevitDefaults.FirstRun)
                .StandardModules()
                .Module(new RevitCodeModeModule())
                .UseCodeMode(RevitCodeModeToolProvider.Options())
                .ModuleCalls(new RevitModuleCalls(_executor, documents, (name, data) => Chat?.Log.Write(name, data)))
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

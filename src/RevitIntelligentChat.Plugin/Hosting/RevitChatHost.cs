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
    /// Единственный объект модуля в сеансе Revit: собирает общий чат (NetIntelligentChat) из частей Revit — профиль, инструменты Revit,
    /// стыкуемая панель, контекст активной модели. При смене активного документа чат пересоздаётся (история и настройки на диске остаются).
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

        /// <summary>Поднимает чат для активного документа. Вызывается с UI-потока Revit (из команды ленты).</summary>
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
                    // Сбой модуля не должен мешать запуску Revit: пишем причину рядом с настройками и продолжаем без чата.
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
                ? new ChatContext("Без документа", "Revit не открыл документ")
                : new ChatContext(document.Title ?? "Модель Revit", string.IsNullOrWhiteSpace(document.PathName) ? "Модель не сохранена в файл" : document.PathName);

            var builder = new ChatHostBuilder(RevitProfile.Create(RevitLanguage.Current(uiApp)), ui)
                .Context(context)
                .Surface(_surface)
                .HostTheme(RevitTheme.PrefersDark)
                .HostLanguage(() => RevitLanguage.Current(uiApp))
                .Tools(services => new RevitTools(
                    new RevitGateway(_executor),
                    services.Confirmations,
                    services.Mode,
                    services.Log,
                    null,
                    services.IsToolGroupEnabled,
                    services.FilePolicy))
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
                // журнал недоступен — не мешаем запуску чата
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
                        // Диспетчер уже остановлен при закрытии Revit.
                    }
                };
                uiApp.ThemeChanged += _themeChanged;
            }
            catch (Exception)
            {
                // Событие темы недоступно: тема применится при следующем открытии чата.
            }
#endif
        }

        private void EmbedLibraries(Dispatcher ui)
        {
            EmbeddedLibraries.Install((name, version) => Chat?.Log.Write("embedded-library", new { name, version }));
        }

        /// <summary>Общий чат: окно, агент, история, настройки.</summary>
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
                // подписка уже недоступна
            }
#if REVIT2024_OR_LATER
            try
            {
                if (_uiApp != null && _themeChanged != null)
                    _uiApp.ThemeChanged -= _themeChanged;
            }
            catch (Exception)
            {
                // закрытие Revit не должно мешать
            }
            _themeChanged = null;
#endif
            try
            {
                Chat?.Dispose();
            }
            catch (Exception)
            {
                // закрытие чата не должно мешать закрытию Revit
            }
        }
    }
}

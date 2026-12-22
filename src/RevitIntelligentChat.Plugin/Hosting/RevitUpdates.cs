using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using RevitIntelligentChat.Core.Updates;

namespace RevitIntelligentChat.Plugin.Hosting
{
    internal sealed class RevitUpdates
    {
        private static readonly Lazy<HttpClient> Client = new Lazy<HttpClient>(() =>
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromMinutes(4) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RevitIntelligentChat-Updater");
            return client;
        });

        private readonly int _year;
        private static readonly Assembly Plugin = typeof(RevitUpdates).Assembly;
        private static readonly Version Running = Plugin.GetName().Version;
        private static DateTime _nextCheck;
        private static bool _pending;

        internal RevitUpdates(string year) => int.TryParse(year, out _year);

        private static string Text(string english, string russian) => Loc.Language == LanguageCodes.Russian ? russian : english;
        private static bool Disabled => string.Equals(Environment.GetEnvironmentVariable("REVITINTELLIGENTCHAT_UPDATE"), "off", StringComparison.OrdinalIgnoreCase);

        private bool Installed()
        {
            if (!RevitRelease.IsReleaseBuild(_year, Plugin.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration))
                return false;
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Autodesk", "Revit", "Addins", _year.ToString(), "RevitIntelligentChat", "RevitIntelligentChat.dll");
            if (!string.Equals(installed, Plugin.Location, StringComparison.OrdinalIgnoreCase) ||
                AssemblyName.GetAssemblyName(installed).Version != Running) return false;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\mahach666\RevitIntelligentChat\" + _year))
                return Equals(key?.GetValue("PluginDll"), 1);
        }

        public async Task<ChatUpdate> CheckAsync(bool manual, CancellationToken token)
        {
            if (Disabled) return new ChatUpdate(Text("Updates disabled by policy.", "Обновления отключены политикой."));
            if (_pending) return Pending();
            if (!Installed()) return new ChatUpdate(Text("Updates require a per-user MSI installation.",
                "Обновление доступно только для установки из MSI текущего пользователя."));
            if (!manual && DateTime.UtcNow < _nextCheck)
                return new ChatUpdate(Text("Use Check for updates to refresh.", "Нажмите «Проверить обновления» для повторной проверки."));
            _nextCheck = DateTime.UtcNow.AddHours(1);
            var release = await RevitRelease.CheckAsync(Client.Value, _year, token);
            if (release.Version <= Running)
                return new ChatUpdate(Text("No newer release.", "Новых версий нет."));
            return new ChatUpdate(Text($"Available for Revit {_year}: {release.Version}", $"Для Revit {_year} доступна версия {release.Version}"),
                Text($"Download {release.Name} from GitHub and open Windows Installer after Revit exits? Save your work and close Revit yourself.",
                    $"Скачать {release.Name} с GitHub и открыть установщик после выхода из Revit? Сохраните работу и закройте Revit самостоятельно."),
                ct => StageAsync(release, ct));
        }

        private static ChatUpdate Pending() => new ChatUpdate(Text(
            "Update staged. Save your work, close all instances of this Revit version and follow Windows Installer.",
            "Обновление подготовлено. Сохраните работу, закройте все окна Revit этого года и следуйте указаниям установщика."));

        private async Task<string> StageAsync(RevitRelease release, CancellationToken token)
        {
            var bytes = await release.DownloadAsync(Client.Value, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (_pending || Disabled || !Installed()) throw new InvalidOperationException("Check the installed version again.");
            const string helper = "RevitIntelligentChat.Updater.exe";
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RevitIntelligentChat", "Updates", _year.ToString(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var msi = Path.Combine(directory, release.Name);
            var program = Path.Combine(directory, helper);
            using (var dest = new FileStream(msi, FileMode.CreateNew, FileAccess.Write))
                dest.Write(bytes, 0, bytes.Length);
            using (var src = Plugin.GetManifestResourceStream(helper) ?? throw new InvalidDataException(helper))
            using (var dest = new FileStream(program, FileMode.CreateNew, FileAccess.Write))
                src.CopyTo(dest);

            var common = $"{_year} {release.Version} {release.Digest}";
            using (var check = Process.Start(new ProcessStartInfo(program, $"--verify {common} \"{msi}\"") { UseShellExecute = false }))
            {
                if (!check.WaitForExit(30000) || check.ExitCode != 0)
                    throw new InvalidDataException(Text("MSI verification failed.", "Проверка установщика не пройдена."));
            }
            token.ThrowIfCancellationRequested();
            using (var parent = Process.GetCurrentProcess())
            using (var updater = Process.Start(new ProcessStartInfo(program,
                $"{parent.Id} {common} {Running} {parent.StartTime.ToUniversalTime().Ticks}") { UseShellExecute = false }))
            {
                if (updater == null) throw new InvalidOperationException("Updater did not start.");
                _pending = true;
            }
            return Pending().Message;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Достаёт вшитые в сборку библиотеки (Newtonsoft.Json 13, ProtectedData), если среда не дала подходящую версию.
    /// В Revit 2020–2022 лежит Newtonsoft.Json 9–11, а чату нужна 13.x; ресурс подхватывается при промахе загрузчика.
    /// </summary>
    internal static class EmbeddedLibraries
    {
        private const string Prefix = "RevitIntelligentChat.Libs.";
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Assembly> Loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private static bool _installed;
        private static Action<string, string> _trace;

        public static void Install(Action<string, string> trace = null)
        {
            lock (Gate)
            {
                if (trace != null)
                    _trace = trace;
                if (_installed)
                    return;
                _installed = true;
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            }
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string simpleName;
            try
            {
                simpleName = new AssemblyName(args.Name).Name;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FileLoadException)
            {
                return null;
            }

            lock (Gate)
            {
                if (Loaded.TryGetValue(simpleName, out var cached))
                    return cached;
                using (var stream = typeof(EmbeddedLibraries).Assembly.GetManifestResourceStream(Prefix + simpleName + ".dll"))
                {
                    if (stream == null)
                        return null;
                    var bytes = new byte[stream.Length];
                    var read = 0;
                    while (read < bytes.Length)
                    {
                        var n = stream.Read(bytes, read, bytes.Length - read);
                        if (n <= 0)
                            break;
                        read += n;
                    }
                    var assembly = Loaded[simpleName] = Assembly.Load(bytes);
                    try
                    {
                        _trace?.Invoke(simpleName, assembly.GetName().Version?.ToString());
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        // запись в журнал не должна ломать загрузку библиотеки
                    }
                    return assembly;
                }
            }
        }
    }
}

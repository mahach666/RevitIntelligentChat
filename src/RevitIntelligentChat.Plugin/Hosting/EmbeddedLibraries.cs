using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Loads the libraries embedded in the assembly (Newtonsoft.Json 13, Jint + Acornima for Code Mode, ProtectedData) when the environment does not provide a suitable version.
    /// Revit 2020-2022 ships with Newtonsoft.Json 9-11, while the chat needs 13.x; the resource is picked up when the loader misses.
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
                        // logging must not break library loading
                    }
                    return assembly;
                }
            }
        }
    }
}

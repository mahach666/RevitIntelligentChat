using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Xunit;

namespace RevitIntelligentChat.Isolation.Tests
{
    /// <summary>
    /// Revit 2020-2024 loads an old Unsafe, and another add-in answers AssemblyResolve by simple name before we do.
    /// Each test gets its own AppDomain whose base folder plays the role of the Revit folder.
    /// </summary>
    public sealed class EmbeddedLibrariesTests : IDisposable
    {
        private readonly AppDomain _domain;
        private readonly RevitProcess _revit;

        public EmbeddedLibrariesTests()
        {
            var output = AppDomain.CurrentDomain.BaseDirectory;
            var host = Path.Combine(output, "host");
            // An explicit (absent) config: otherwise the domain inherits the binding redirects of testhost.
            _domain = AppDomain.CreateDomain("Revit", null, new AppDomainSetup { ApplicationBase = host, ConfigurationFile = Path.Combine(host, "Revit.exe.config") });
            _revit = (RevitProcess)_domain.CreateInstanceFromAndUnwrap(typeof(RevitProcess).Assembly.Location, typeof(RevitProcess).FullName);
            _revit.Start(Path.Combine(output, "plugin", "RevitIntelligentChat.dll"));
        }

        public void Dispose() => AppDomain.Unload(_domain);

        [Fact]
        public void Setup_ReproducesTheConflict() =>
            Assert.Equal("4.0.4.1", _revit.ResolveVersion("System.Runtime.CompilerServices.Unsafe, Version=6.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"));

        [Fact]
        public void EmbeddedLibraries_ReferenceOnlyIsolatedCopies() => Assert.Empty(_revit.FindSharedReferences());

        [Fact]
        public void Jint_RunsScripts() => Assert.Equal("{\"a\":1}2,3", _revit.RunScript("JSON.stringify({a:1}) + [1,2].map(x => x + 1)"));

        [Fact]
        public void Parquet_RoundTripsRows() => Assert.Equal("2000 rows, last: 1999 name1999", _revit.RoundTripParquet());

        [Fact]
        public void PdfPig_ReadsText() => Assert.Equal("Hello", _revit.ReadPdf());
    }

    /// <summary>Runs inside the simulated Revit domain, so it must not use xunit types.</summary>
    public sealed class RevitProcess : MarshalByRefObject
    {
        private const string Prefix = "RevitIntelligentChat.";
        private const string Resources = "RevitIntelligentChat.Libs.";
        private Assembly _plugin;

        public void Start(string pluginPath)
        {
            Assembly.Load("System.Runtime.CompilerServices.Unsafe");
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == new AssemblyName(e.Name).Name);
            _plugin = Assembly.LoadFrom(pluginPath);
            _plugin.GetType("RevitIntelligentChat.Plugin.Hosting.EmbeddedLibraries", true).GetMethod("Install").Invoke(null, new object[] { null });
        }

        public string ResolveVersion(string name) => Assembly.Load(name).GetName().Version.ToString();

        /// <summary>References of the add-in and its libraries to an embedded library under its public name.</summary>
        public string[] FindSharedReferences()
        {
            var embedded = _plugin.GetManifestResourceNames()
                .Where(n => n.StartsWith(Resources + Prefix, StringComparison.Ordinal))
                .Select(n => n.Substring(Resources.Length, n.Length - Resources.Length - ".dll".Length)).ToList();
            if (!embedded.Contains(Prefix + "Jint"))
                return new[] { "Jint is not embedded as an isolated library" };
            var shared = new HashSet<string>(embedded.Select(n => n.Substring(Prefix.Length)), StringComparer.OrdinalIgnoreCase);
            var problems = new List<string>();
            foreach (var assembly in embedded.Select(Assembly.Load).Concat(new[] { _plugin }))
                foreach (var reference in assembly.GetReferencedAssemblies())
                    if (shared.Contains(reference.Name))
                        problems.Add(assembly.GetName().Name + " -> " + reference.FullName);
            return problems.ToArray();
        }

        public string RunScript(string script)
        {
            var type = Library("Jint").GetType("Jint.Engine", true);
            var evaluate = type.GetMethod("Evaluate", new[] { typeof(string), typeof(string) });
            return evaluate.Invoke(Activator.CreateInstance(type), new object[] { script, null }).ToString();
        }

        public string RoundTripParquet()
        {
            var rows = Enumerable.Range(0, 2000).Select(i => new object[] { (long)i, "name" + i }).ToList();
            var create = _plugin.GetType("RevitIntelligentChat.Core.Revit.RevitParquetPages", true)
                .GetMethod("Create", BindingFlags.NonPublic | BindingFlags.Static);
            var pages = create.Invoke(null, new object[] { new[] { "id", "name" }, rows });
            var read = (List<object[]>)pages.GetType().GetMethod("Read").Invoke(pages, new object[] { 0, 5000, null });
            return $"{read.Count} rows, last: {read.Last()[0]} {read.Last()[1]}";
        }

        public string ReadPdf()
        {
            const string content = "BT /F1 24 Tf 72 700 Td (Hello) Tj ET";
            var objects = new[]
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
                $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            };
            var pdf = new StringBuilder("%PDF-1.4\n");
            var offsets = new List<int>();
            for (var i = 0; i < objects.Length; i++)
            {
                offsets.Add(pdf.Length);
                pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
            }
            var xref = pdf.Length;
            pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
            foreach (var offset in offsets)
                pdf.Append($"{offset:D10} 00000 n \n");
            pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");

            var open = Library("UglyToad.PdfPig").GetType("UglyToad.PdfPig.PdfDocument", true).GetMethods()
                .Single(m => m.Name == "Open" && m.GetParameters()[0].ParameterType == typeof(byte[]));
            using (var document = (IDisposable)open.Invoke(null, new object[] { Encoding.ASCII.GetBytes(pdf.ToString()), null }))
            {
                var page = document.GetType().GetMethods()
                    .Single(m => m.Name == "GetPage" && !m.IsGenericMethod).Invoke(document, new object[] { 1 });
                return (string)page.GetType().GetProperty("Text").GetValue(page);
            }
        }

        // Loads the library exactly as the compiled add-in references it.
        private Assembly Library(string name) =>
            Assembly.Load(_plugin.GetReferencedAssemblies().Single(r => r.Name == name || r.Name == Prefix + name));
    }
}

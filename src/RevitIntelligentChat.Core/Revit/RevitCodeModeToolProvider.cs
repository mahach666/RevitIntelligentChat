using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    // External MCP is stateless. Each script owns its sets and subscriptions, even on refusal or cancellation.
    internal sealed class RevitCodeModeToolProvider : IMcpToolProvider, IPromptNoteSource, IToolDescriber
    {
        /// <summary>The tools for the chat's own agents.</summary>
        internal RevitTools Tools { get; }
        private readonly RevitTools _served;
        private readonly CodeModeOptions _options;
        private readonly IMcpToolProvider _modules;

        // Family definitions can carry up to 1.5 MB of JSON.
        internal const int MaxToolChars = 2_000_000;
        internal static CodeModeOptions Options() => new CodeModeOptions { MaxToolResultChars = MaxToolChars };

        /// <param name="external">What clients of External MCP work with; null: the same tools as the chat.</param>
        public RevitCodeModeToolProvider(RevitTools tools, CodeModeOptions options = null, RevitTools external = null) : this(tools, external ?? tools, options, null)
        {
        }

        private RevitCodeModeToolProvider(RevitTools tools, RevitTools served, CodeModeOptions options, IMcpToolProvider modules)
        {
            Tools = tools;
            _served = served;
            _options = options ?? Options();
            _modules = modules;
        }

        /// <summary>The same catalog with the tools of other add-ins, for the external engines of the chat. External MCP clients do not get them.</summary>
        public RevitCodeModeToolProvider With(IMcpToolProvider modules) => new RevitCodeModeToolProvider(Tools, Tools, _options, modules);

        public event EventHandler ToolsChanged
        {
            add
            {
                Tools.ToolsChanged += value;
                if (_modules != null)
                    _modules.ToolsChanged += value;
            }
            remove
            {
                Tools.ToolsChanged -= value;
                if (_modules != null)
                    _modules.ToolsChanged -= value;
            }
        }

        private CodeModeToolProvider Open()
        {
            var store = new DataSetStore { PageFactory = RevitParquetPages.Create };
            var providers = new List<IMcpToolProvider>
            {
                new RevitScriptResults(_served),
                new RevitScriptResults(_served.CreateScriptSetTools(store)),
            };
            if (_modules != null)
                providers.Add(_modules);
            return new CompositeToolProvider(providers, dataSets: store).UseCodeMode(_options);
        }

        public IReadOnlyList<McpToolDefinition> ListTools()
        {
            using var session = Open();
            return session.ListTools().Select(t => t.Name == _options.ExecuteToolName
                ? new McpToolDefinition(t.Name, t.Description +
                    " Use set_view and set_transform in the same execute call as the query. Sets expire when it returns. Pass decimal-string IDs back unchanged.",
                    t.InputSchema, t.ReadOnly)
                : t).ToArray();
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            using var session = Open();
            return await session.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
        }

        public string Describe(string toolName, JObject arguments)
        {
            using var session = Open();
            return session.Describe(toolName, arguments);
        }

        public string PromptNotes()
        {
            using var session = Open();
            return session.PromptNotes() + " External sets live only for one execute call.";
        }
    }

    // ChatHost uses its original Tools for external clients. The built-in session needs the underlying
    // Revit tools alongside the other modules so UseCodeMode wraps the complete catalog exactly once.
    internal sealed class RevitCodeModeModule : IToolModule
    {
        public string Id => "revit-code-mode";

        public void ContributeTools(ToolModuleContext context)
        {
            if (context.DataSets != null)
                context.DataSets.PageFactory = RevitParquetPages.Create;

            for (var i = 0; i < context.Providers.Count; i++)
            {
                var provider = context.Providers[i];
                if (provider is RevitCodeModeToolProvider external)
                    context.Providers[i] = new RevitScriptResults(external.Tools);
                else if (provider is ToolSet sets && sets.AllTools.Any(t => t.Name == "set_view"))
                    context.Providers[i] = new RevitScriptResults(sets);
            }
        }
    }

    // Normalize at the JS boundary only. The original set and native write arguments retain their Int64 values.
    internal sealed class RevitScriptResults : IMcpToolProvider, IToolDescriber, IPromptNoteSource
    {
        private readonly IMcpToolProvider _source;

        public RevitScriptResults(IMcpToolProvider source) => _source = source;

        public event EventHandler ToolsChanged
        {
            add => _source.ToolsChanged += value;
            remove => _source.ToolsChanged -= value;
        }

        public IReadOnlyList<McpToolDefinition> ListTools() => _source.ListTools();

        public string Describe(string toolName, JObject arguments) =>
            (_source as IToolDescriber)?.Describe(toolName, arguments);

        public string PromptNotes() => _source is RevitTools
            ? "Pass large decimal-string IDs back unchanged. Tables have columns, rows and named items. Use set_view with offset: nextOffset for more rows."
            : null;

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var result = await _source.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
            if (result.IsError || string.IsNullOrEmpty(result.Text) || result.Text.Length > RevitCodeModeToolProvider.MaxToolChars)
                return result;

            JToken json;
            try
            {
                using var reader = new JsonTextReader(new StringReader(result.Text)) { DateParseHandling = DateParseHandling.None };
                json = JToken.ReadFrom(reader);
                if (reader.Read())
                    return result;
            }
            catch (JsonException)
            {
                // Plain text (including tool help) is a valid MCP result.
                return result;
            }

            if (json is JObject page && page["set"]?.Type == JTokenType.String &&
                page["rows"] is JArray rows && page["columns"] is JArray columns && page["total"]?.Type == JTokenType.Integer)
            {
                var offset = (int?)page["offset"] ?? 0;
                var next = offset + rows.Count;
                page["nextOffset"] = next < (int)page["total"] && rows.Count > 0 ? new JValue(next) : JValue.CreateNull();
                var names = columns.Values<string>().ToArray();
                if (page["items"] == null && names.All(n => !string.IsNullOrEmpty(n)) &&
                    names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Length)
                {
                    // DataSetPublisher abbreviates long strings for display. Scripts need the complete values.
                    if (rows.Children<JArray>().SelectMany(r => r).Any(t => t.Type == JTokenType.String &&
                        ((string)t).Length > DataSetPublisher.MaxCellChars))
                    {
                        var set = DataSetScope.Current.Get((string)page["set"]);
                        var full = set.ReadPage(offset, rows.Count, names);
                        for (var r = 0; r < full.Count; r++)
                            for (var c = 0; c < names.Length; c++)
                                if (full[r][c] is string value)
                                    rows[r][c] = value;
                    }
                    page["items"] = new JArray(rows.Select(row => new JObject(names.Select((key, i) => new JProperty(key, row[i])))));
                }
            }
            else
                return result;
            var text = json.ToString(Formatting.None);
            return result.Images.Count == 0 ? McpToolResult.Ok(text) : McpToolResult.OkWithImages(text, result.Images);
        }
    }
}

// Adapted from NetIntelligentChat.Core 0.1.13, CodeModeToolProvider.cs.
// Copyright 2026 mahach666. Licensed under Apache-2.0, see LICENSE.
// Revit changes preserve structured results, 64-bit identifiers, and declined tool status.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Code Mode gateway: wraps an existing <see cref="IMcpToolProvider"/> and exposes only two tools to the model,
    /// <c>search</c> (discover tool names, descriptions and TypeScript-like signatures) and <c>execute</c> (run a JavaScript
    /// async arrow function against the wrapped tools). Scripts run in an isolated Jint interpreter without file, network,
    /// environment or CLR access; every upstream call goes through the wrapped provider and therefore keeps its access mode,
    /// confirmation cards, file policy, logging and result sets.
    /// </summary>
    internal sealed class RevitCodeModeToolProvider : IMcpToolProvider, IPromptNoteSource, IToolDescriber
    {
        private const int MaxSearchLimit = 100;

        private readonly IMcpToolProvider _source;
        private readonly CodeModeOptions _options;
        private readonly SemaphoreSlim _callGate = new SemaphoreSlim(1, 1);

        public RevitCodeModeToolProvider(IMcpToolProvider source, CodeModeOptions options = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            // A family definition can carry up to 1.5 MB of JSON from the gateway.
            _options = options ?? new CodeModeOptions { MaxToolResultChars = 2_000_000 };
            if (string.IsNullOrWhiteSpace(_options.SearchToolName))
                throw new ArgumentException("SearchToolName must not be empty.", nameof(options));
            if (string.IsNullOrWhiteSpace(_options.ExecuteToolName))
                throw new ArgumentException("ExecuteToolName must not be empty.", nameof(options));
            if (string.Equals(_options.SearchToolName, _options.ExecuteToolName, StringComparison.Ordinal))
                throw new ArgumentException("SearchToolName and ExecuteToolName must differ.", nameof(options));
            _source.ToolsChanged += OnSourceToolsChanged;
        }

        public event EventHandler ToolsChanged;

        private void OnSourceToolsChanged(object sender, EventArgs e) => ToolsChanged?.Invoke(this, EventArgs.Empty);

        public IReadOnlyList<McpToolDefinition> ListTools()
        {
            var available = SafeListTools(_source);
            var hasWrite = available.Any(t => !t.ReadOnly);
            return new[]
            {
                new McpToolDefinition(_options.SearchToolName, SearchDescription(), CodeSchema(), true),
                new McpToolDefinition(_options.ExecuteToolName, ExecuteDescription(), CodeSchema(), !hasWrite),
            };
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            if (string.Equals(name, _options.SearchToolName, StringComparison.Ordinal))
                return await RunSearchAsync(arguments, cancellation).ConfigureAwait(false);
            if (string.Equals(name, _options.ExecuteToolName, StringComparison.Ordinal))
                return await RunExecuteAsync(arguments, cancellation).ConfigureAwait(false);
            return McpToolResult.Error("Unknown tool: " + name + ". Code Mode exposes only " + _options.SearchToolName + " and " + _options.ExecuteToolName + ".");
        }

        public string Describe(string toolName, JObject arguments)
        {
            if (string.Equals(toolName, _options.SearchToolName, StringComparison.Ordinal))
                return "Code Mode: search tools";
            if (string.Equals(toolName, _options.ExecuteToolName, StringComparison.Ordinal))
                return "Code Mode: execute script";
            return null;
        }

        public string PromptNotes()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Code Mode is active for the application's tools: only two tools are exposed to you, `" + _options.SearchToolName + "` and `" + _options.ExecuteToolName + "`.");
            sb.AppendLine("Tool names mentioned in the host instructions above are NOT direct tools in this chat: call them from JavaScript inside `" + _options.ExecuteToolName + "` as `await tools.<tool_name>(argsObject)`.");
            sb.AppendLine("First call `" + _options.SearchToolName + "` with an async arrow function such as `async () => search(\"wall\")`; `search(query, limit?)` returns ranked `{name, summary, readOnly}` rows and `describe(name)` returns `{name, description, readOnly, signature, inputSchema}`. Use `describe` to get exact names, signatures and parameters.");
            sb.AppendLine("Then call `" + _options.ExecuteToolName + "` with an async arrow function such as `async () => { const levels = await tools.list_levels({}); return levels; }`. Tools return parsed JSON objects when their text is JSON and strings otherwise; errors and declined confirmations reject the promise with an Error (use try/catch when an error is recoverable). Return only concise JSON-serializable data (objects are serialized, strings are returned as-is).");
            sb.AppendLine("All tool calls keep the same read/write mode, confirmation cards, file policy, result sets and logging as direct calls; writes still need the user's confirmation. The sandbox has no file system, network, environment, process or CLR access. Use `search`/`describe` inside execute too if needed; the limits are " + _options.MaxToolCalls.ToString(CultureInfo.InvariantCulture) + " tool calls and " + _options.MaxStatements.ToString(CultureInfo.InvariantCulture) + " script statements per call; tool calls are serialized and un-awaited calls are cancelled before execute returns.");
            sb.AppendLine("After writes verify the result with read tools and report any remaining tool errors or data honestly.");
            sb.AppendLine("JSON integers outside JavaScript's safe integer range arrive as decimal strings. Pass those identifiers back unchanged.");
            return sb.ToString();
        }

        private static JObject CodeSchema() => ToolArgs.Schema(new JObject
        {
            ["code"] = ToolArgs.Str("JavaScript async arrow function, for example async () => { ... }"),
        }, "code");

        private string SearchDescription()
        {
            return "Code Mode search: discover tools without loading the full catalog into context. `code` is a JavaScript async arrow function. " +
                "Inside it call `search(query, limit?)` to get ranked matches `[{name, summary, readOnly}]` and `describe(name)` to get full `{name, description, readOnly, signature, inputSchema}`. " +
                "Return only the fields or names you need; a returned string is returned as-is, any other value is JSON-serialized. No application tool is called by search.";
        }

        private string ExecuteDescription()
        {
            var readOnly = !SafeListTools(_source).Any(t => !t.ReadOnly);
            return "Code Mode execute: run JavaScript against the application's tools. `code` is a JavaScript async arrow function, for example `async () => { const levels = await tools.list_levels({}); return levels; }`. " +
                "Inside it call any available tool as `await tools.<tool_name>(argsObject)` or `await tools.call(name, argsObject)`; use the `" + _options.SearchToolName + "` tool first to discover names and signatures (`search(query)` and `describe(name)` helpers are also available here). " +
                "Upstream objects are parsed from JSON; errors and declined confirmations reject the promise with an Error. Return a concise JSON-serializable value; objects are serialized and strings returned as-is. " +
                "Tool calls keep the same access mode, confirmation cards, file policy, result sets and logging as direct calls" + (readOnly ? " (the wrapped tools are currently read-only)." : "; writes still ask the user for confirmation.") +
                " Sandbox limits: " + _options.MaxToolCalls.ToString(CultureInfo.InvariantCulture) + " tool calls, " + _options.MaxStatements.ToString(CultureInfo.InvariantCulture) + " statements, " + _options.MaxArraySize.ToString(CultureInfo.InvariantCulture) + " array elements, " + _options.MaxStringLength.ToString(CultureInfo.InvariantCulture) + " characters per repeat/pad string; tool calls are serialized; no filesystem, network, environment or CLR access.";
        }

        private static IReadOnlyList<McpToolDefinition> SafeListTools(IMcpToolProvider provider)
        {
            try
            {
                return provider.ListTools() ?? new McpToolDefinition[0];
            }
            catch (Exception)
            {
                return new McpToolDefinition[0];
            }
        }

        private async Task<McpToolResult> RunSearchAsync(JObject arguments, CancellationToken cancellation)
        {
            var code = arguments != null ? (string)arguments["code"] : null;
            if (string.IsNullOrWhiteSpace(code))
                return McpToolResult.Error("Code Mode search requires a non-empty `code` argument (an async arrow function).");
            var tools = SafeListTools(_source);
            var catalog = tools.Select(t => new ToolMeta(t)).ToList();
            try
            {
                var engine = CreateEngine();
                engine.SetValue("__search", new Func<string, double, string>((query, limit) => SearchJson(catalog, query, limit)));
                engine.SetValue("__describe", new Func<string, string>(name => DescribeJson(catalog, name)));
                InstallStringGuards(engine);
                await engine.ExecuteAsync(SearchBootstrap, cancellationToken: cancellation).ConfigureAwait(false);
                var result = await engine.EvaluateAsync(WrapScript(code), cancellationToken: cancellation).ConfigureAwait(false);
                return McpToolResult.Ok(FormatFinalValue(result, _options.MaxResultChars));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResult.Error("Code Mode search failed: " + DescribeException(ex));
            }
        }

        private async Task<McpToolResult> RunExecuteAsync(JObject arguments, CancellationToken cancellation)
        {
            var code = arguments != null ? (string)arguments["code"] : null;
            if (string.IsNullOrWhiteSpace(code))
                return McpToolResult.Error("Code Mode execute requires a non-empty `code` argument (an async arrow function).");
            var available = SafeListTools(_source);
            var catalog = available.Select(t => new ToolMeta(t)).ToList();
            var names = new HashSet<string>(catalog.Select(m => m.Definition.Name), StringComparer.Ordinal);
            var images = new List<ToolImage>();
            var imageLock = new object();
            var pending = new List<Task>();
            var pendingLock = new object();
            var calls = 0;
            using (var callCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                var callToken = callCts.Token;
                McpToolResult outcome = null;
                try
                {
                    var engine = CreateEngine();
                    Func<string, string, Task<string>> invoke = async (name, argsJson) =>
                    {
                        var callNumber = Interlocked.Increment(ref calls);
                        if (callNumber > Math.Max(1, _options.MaxToolCalls))
                            return ToolEnvelopeError("Code Mode tool call budget exceeded (" + _options.MaxToolCalls.ToString(CultureInfo.InvariantCulture) + " calls per execute). Return a smaller result or split the task.", false);
                        if (string.IsNullOrEmpty(name) || !names.Contains(name))
                            return ToolEnvelopeError("Unknown or unavailable tool in this access mode: " + (name ?? "") + ". Use search/describe to find available tools.", false);
                        JObject toolArgs;
                        try
                        {
                            toolArgs = string.IsNullOrWhiteSpace(argsJson) ? new JObject() : JObject.Parse(argsJson);
                        }
                        catch (Exception ex)
                        {
                            return ToolEnvelopeError("Arguments for tool " + name + " must be a JSON object: " + ex.Message, false);
                        }
                        await _callGate.WaitAsync(callToken).ConfigureAwait(false);
                        try
                        {
                            var result = await _source.CallAsync(name, toolArgs, callToken).ConfigureAwait(false);
                            if (result == null)
                                return ToolEnvelopeError("Tool " + name + " returned no result.", false);
                            if (result.Images != null && result.Images.Count > 0)
                            {
                                lock (imageLock)
                                {
                                    foreach (var image in result.Images)
                                    {
                                        if (images.Count >= Math.Max(0, _options.MaxImages)) break;
                                        images.Add(image);
                                    }
                                }
                            }
                            if (result.IsError || result.IsDeclined)
                                return ToolEnvelopeError(string.IsNullOrEmpty(result.Text) ? (result.IsDeclined ? "The user declined the action." : "Tool " + name + " failed.") : result.Text, result.IsDeclined);
                            var text = result.Text ?? "";
                            if (ExceedsLimit(text, _options.MaxToolResultChars))
                                return ToolEnvelopeError("Tool " + name + " returned more than " + _options.MaxToolResultChars +
                                    " characters. Request a smaller result using tool filters or a summary.", false);
                            text = PreserveWideIntegers(text);
                            if (ExceedsLimit(text, _options.MaxToolResultChars))
                                return ToolEnvelopeError("Tool " + name + " returned too much data to pass to JavaScript. Request a smaller result.", false);
                            return ToolEnvelopeOk(text);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            return ToolEnvelopeError("Tool " + name + " failed: " + DescribeException(ex), false);
                        }
                        finally
                        {
                            _callGate.Release();
                        }
                    };
                    engine.SetValue("__invoke", new Func<string, string, Task<string>>((name, argsJson) =>
                    {
                        var call = invoke(name, argsJson);
                        lock (pendingLock)
                            pending.Add(call);
                        return call;
                    }));
                    engine.SetValue("__search", new Func<string, double, string>((query, limit) => SearchJson(catalog, query, limit)));
                    engine.SetValue("__describe", new Func<string, string>(name => DescribeJson(catalog, name)));
                    engine.SetValue("__toolNames", new JArray(catalog.Select(m => m.Definition.Name)).ToString(Formatting.None));
                    InstallStringGuards(engine);
                    await engine.ExecuteAsync(ExecuteBootstrap, cancellationToken: cancellation).ConfigureAwait(false);
                    var result = await engine.EvaluateAsync(WrapScript(code), cancellationToken: cancellation).ConfigureAwait(false);
                    var text = FormatFinalValue(result, _options.MaxResultChars);
                    List<ToolImage> attached;
                    lock (imageLock)
                        attached = images.Count == 0 ? null : images.ToList();
                    outcome = attached == null ? McpToolResult.Ok(text) : McpToolResult.OkWithImages(text, attached);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    outcome = WasDeclined(ex)
                        ? McpToolResult.Refused(DescribeException(ex))
                        : McpToolResult.Error("Code Mode execute failed: " + DescribeException(ex));
                }
                finally
                {
                    // Do not let an un-awaited upstream call outlive execute: cancel it and wait for every started call to settle
                    // before returning the result or the error.
                    callCts.Cancel();
                    Task[] remaining;
                    lock (pendingLock)
                        remaining = pending.ToArray();
                    if (remaining.Length > 0)
                    {
                        try
                        {
                            await Task.WhenAll(remaining).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                return outcome;
            }
        }

        private Engine CreateEngine()
        {
            var options = _options;
            var engine = new Engine(opts =>
            {
                opts.ExperimentalFeatures = ExperimentalFeature.TaskInterop;
                opts.AgentCanSuspend = false;
                opts.MaxStatements(Math.Max(1, options.MaxStatements));
                // Do not set TimeoutInterval: Jint counts wall-clock time including awaited confirmations; a slow user card would fail an already-applied write.
                // Busy loops are bounded by MaxStatements, regexes by RegexTimeout and allocations by the memory/allocation guards.
                opts.LimitMemory(Math.Max(1024 * 1024, options.MemoryLimitBytes));
                opts.Constraints.MaxRecursionDepth = Math.Max(1, options.MaxRecursionDepth);
                opts.Constraints.MaxArraySize = (uint)Math.Max(1, options.MaxArraySize);
                opts.Constraints.RegexTimeout = options.RegexTimeout > TimeSpan.Zero ? options.RegexTimeout : TimeSpan.FromSeconds(2);
                opts.Constraints.PromiseTimeout = options.ToolAwaitTimeout > TimeSpan.Zero ? options.ToolAwaitTimeout : TimeSpan.FromMinutes(15);
                opts.Host.StringCompilationAllowed = false;
            });
            return engine;
        }

        private void InstallStringGuards(Engine engine)
        {
            engine.SetValue("__maxStringLength", (double)Math.Max(1024, _options.MaxStringLength));
            engine.Execute(StringGuardsBootstrap);
        }

        private const string StringGuardsBootstrap = @"(function () {
  const max = globalThis.__maxStringLength;
  delete globalThis.__maxStringLength;
  const repeat = String.prototype.repeat;
  String.prototype.repeat = function (count) {
    const n = Number(count);
    if (Number.isFinite(n) && n > 0 && this.length > 0 && Math.trunc(n) > Math.floor(max / this.length)) {
      throw new RangeError('Code Mode: string length limit exceeded');
    }
    return repeat.call(this, count);
  };
  for (const method of ['padStart', 'padEnd']) {
    const original = String.prototype[method];
    String.prototype[method] = function (targetLength, padString) {
      const n = Number(targetLength);
      if (Number.isFinite(n) && n > max) throw new RangeError('Code Mode: string length limit exceeded');
      return original.call(this, targetLength, padString);
    };
  }
})();";

        private const string SearchBootstrap = @"(function () {
  const rawSearch = globalThis.__search;
  const rawDescribe = globalThis.__describe;
  delete globalThis.__search;
  delete globalThis.__describe;
  globalThis.search = function (query, limit) {
    const raw = rawSearch(query === undefined || query === null ? '' : String(query), limit === undefined || limit === null ? 0 : Number(limit));
    return JSON.parse(raw);
  };
  globalThis.describe = function (name) {
    const raw = rawDescribe(name === undefined || name === null ? '' : String(name));
    return JSON.parse(raw);
  };
})();";

        private const string ExecuteBootstrap = @"(function () {
  const rawInvoke = globalThis.__invoke;
  const rawSearch = globalThis.__search;
  const rawDescribe = globalThis.__describe;
  const rawNames = globalThis.__toolNames;
  delete globalThis.__invoke;
  delete globalThis.__search;
  delete globalThis.__describe;
  delete globalThis.__toolNames;
  globalThis.search = function (query, limit) {
    const raw = rawSearch(query === undefined || query === null ? '' : String(query), limit === undefined || limit === null ? 0 : Number(limit));
    return JSON.parse(raw);
  };
  globalThis.describe = function (name) {
    const raw = rawDescribe(name === undefined || name === null ? '' : String(name));
    return JSON.parse(raw);
  };
  const names = rawNames ? JSON.parse(rawNames) : [];
  const call = async function (name, args) {
    const payload = args === undefined || args === null ? '{}' : JSON.stringify(args);
    const env = JSON.parse(await rawInvoke(String(name), payload));
    if (!env.ok) {
      const err = new Error(env.message || (env.declined ? 'The user declined the action.' : 'Tool call failed'));
      err.declined = !!env.declined;
      throw err;
    }
    const text = env.text || '';
    try { return JSON.parse(text); } catch (_) { return text; }
  };
  const tools = Object.create(null);
  tools.call = call;
  for (const name of names) {
    if (name === 'call') continue;
    tools[name] = async function (args) { return call(name, args); };
  }
  Object.defineProperty(globalThis, 'tools', { value: tools, enumerable: true, configurable: false, writable: false });
})();";

        private static string WrapScript(string code)
        {
            var trimmed = (code ?? "").Trim();
            while (trimmed.EndsWith(";", StringComparison.Ordinal))
                trimmed = trimmed.Substring(0, trimmed.Length - 1).TrimEnd();
            return "(async () => {\n  const __fn = (\n" + trimmed + "\n  );\n  const __value = await __fn();\n  if (typeof __value === 'string') return __value;\n  return JSON.stringify(__value === undefined ? null : __value);\n})()";
        }

        private static string FormatFinalValue(JsValue value, int maxChars)
        {
            if (value == null || value.IsUndefined() || value.IsNull())
                return "null";
            var text = value.IsString() ? value.AsString() : value.ToString();
            if (ExceedsLimit(text, maxChars))
                throw new InvalidOperationException("Script result exceeds " + maxChars +
                    " characters. Return only the fields or summary needed.");
            return text ?? "";
        }

        private static string ToolEnvelopeOk(string text) =>
            new JObject { ["ok"] = true, ["text"] = text ?? "" }.ToString(Formatting.None);

        private static string ToolEnvelopeError(string message, bool declined) =>
            new JObject { ["ok"] = false, ["declined"] = declined, ["message"] = message ?? "" }.ToString(Formatting.None);

        private static bool ExceedsLimit(string text, int limit) => text != null && limit > 0 && text.Length > limit;

        private static string PreserveWideIntegers(string text)
        {
            const long maxSafeInteger = 9007199254740991;
            JToken json;
            try
            {
                using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
                json = JToken.ReadFrom(reader);
                if (reader.Read())
                    return text;
            }
            catch (JsonException)
            {
                return text;
            }

            var integers = (json is JContainer container ? container.Descendants() : new[] { json })
                .Where(value => value.Type == JTokenType.Integer).ToList();
            var changed = false;
            foreach (var integer in integers)
            {
                var digits = integer.ToString(Formatting.None);
                if (long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                    parsed >= -maxSafeInteger && parsed <= maxSafeInteger)
                    continue;
                var replacement = new JValue(digits);
                if (integer.Parent == null)
                    json = replacement;
                else
                    integer.Replace(replacement);
                changed = true;
            }
            return changed ? json.ToString(Formatting.None) : text;
        }

        private static Exception UnwrapException(Exception ex)
        {
            while (ex is AggregateException aggregate && aggregate.InnerException != null)
                ex = aggregate.InnerException;
            return ex;
        }

        private static bool WasDeclined(Exception ex) =>
            UnwrapException(ex) is PromiseRejectedException rejected &&
            rejected.RejectedValue is Jint.Native.Object.ObjectInstance error &&
            error.GetOwnProperty("declined").Value?.ToObject() is true;

        private static string DescribeException(Exception ex)
        {
            ex = UnwrapException(ex);
            if (ex is PromiseRejectedException rejected)
            {
                var value = rejected.RejectedValue;
                try
                {
                    if (value != null && !value.IsUndefined() && !value.IsNull())
                    {
                        if (value.IsObject())
                        {
                            var jsMessage = value.AsObject().GetOwnProperty("message").Value;
                            if (jsMessage != null && !jsMessage.IsUndefined() && !jsMessage.IsNull())
                                return jsMessage.ToString();
                        }
                        var text = value.ToString();
                        if (!string.IsNullOrWhiteSpace(text))
                            return text;
                    }
                }
                catch (Exception)
                {
                }
            }
            var type = ex.GetType().Name;
            var message = ex.Message ?? "";
            if (message.Length > 1500)
                message = message.Substring(0, 1500) + "…";
            return message.IndexOf(type, StringComparison.OrdinalIgnoreCase) >= 0 ? message : type + ": " + message;
        }

        private sealed class ToolMeta
        {
            public ToolMeta(McpToolDefinition definition)
            {
                Definition = definition;
                Name = definition.Name ?? "";
                Description = definition.Description ?? "";
                Summary = Summarize(Description);
                Signature = BuildSignature(definition);
                var props = "";
                try
                {
                    var properties = definition.InputSchema?["properties"] as JObject;
                    if (properties != null)
                        props = string.Join(" ", properties.Properties().Select(p => p.Name));
                }
                catch (Exception)
                {
                }
                Haystack = (Name + " " + Description + " " + props).ToLowerInvariant();
            }

            public McpToolDefinition Definition { get; }
            public string Name { get; }
            public string Description { get; }
            public string Summary { get; }
            public string Signature { get; }
            public string Haystack { get; }
        }

        private static string Summarize(string text)
        {
            var one = (text ?? "").Replace('\r', ' ').Replace('\n', ' ');
            while (one.IndexOf("  ", StringComparison.Ordinal) >= 0)
                one = one.Replace("  ", " ");
            one = one.Trim();
            return one.Length <= 180 ? one : one.Substring(0, 180) + "…";
        }

        private string SearchJson(IReadOnlyList<ToolMeta> catalog, string query, double limit)
        {
            var max = limit > 0 ? Math.Min(MaxSearchLimit, (int)Math.Ceiling(limit)) : Math.Max(1, Math.Min(MaxSearchLimit, _options.SearchLimit));
            var terms = (query ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            IEnumerable<ToolMeta> matches;
            if (terms.Length == 0)
            {
                matches = catalog.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                matches = catalog.Select(m => new
                {
                    Meta = m,
                    Matched = terms.Count(t => m.Haystack.IndexOf(t, StringComparison.Ordinal) >= 0),
                    Score = terms.Sum(t =>
                        (m.Name.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 ? 8 : 0)
                        + ((m.Description ?? "").ToLowerInvariant().IndexOf(t, StringComparison.Ordinal) >= 0 ? 3 : 0)
                        + (m.Haystack.IndexOf(t, StringComparison.Ordinal) >= 0 ? 1 : 0)),
                })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Matched)
                .ThenByDescending(x => x.Score)
                .ThenBy(x => x.Meta.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Meta);
            }
            var array = new JArray();
            foreach (var tool in matches.Take(max))
                array.Add(new JObject { ["name"] = tool.Name, ["summary"] = tool.Summary, ["readOnly"] = tool.Definition.ReadOnly });
            return array.ToString(Formatting.None);
        }

        private static string DescribeJson(IReadOnlyList<ToolMeta> catalog, string name)
        {
            var meta = catalog.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (meta == null)
                return "null";
            var json = new JObject
            {
                ["name"] = meta.Name,
                ["description"] = meta.Description,
                ["readOnly"] = meta.Definition.ReadOnly,
                ["signature"] = meta.Signature,
                ["inputSchema"] = meta.Definition.InputSchema != null ? meta.Definition.InputSchema.DeepClone() : new JObject(),
            };
            return json.ToString(Formatting.None);
        }

        private static string BuildSignature(McpToolDefinition tool)
        {
            var sb = new StringBuilder();
            sb.Append(tool.Name ?? "").Append('(');
            try
            {
                var schema = tool.InputSchema;
                var properties = schema?["properties"] as JObject;
                var required = new HashSet<string>(StringComparer.Ordinal);
                if (schema?["required"] is JArray req)
                    foreach (var item in req)
                        if (item.Type == JTokenType.String)
                            required.Add((string)item);
                if (properties != null)
                {
                    var first = true;
                    foreach (var prop in properties.Properties())
                    {
                        if (!first) sb.Append(", ");
                        first = false;
                        sb.Append(prop.Name);
                        if (!required.Contains(prop.Name)) sb.Append('?');
                        sb.Append(": ").Append(SchemaType(prop.Value, 0));
                    }
                }
            }
            catch (Exception)
            {
                sb.Append("...");
            }
            sb.Append("): Promise<unknown>");
            return sb.ToString();
        }

        private static string SchemaType(JToken token, int depth)
        {
            if (token == null || depth > 5) return "unknown";
            if (token.Type == JTokenType.String) return "unknown";
            if (token is JArray array) return "unknown";
            var o = token as JObject;
            if (o == null) return "unknown";
            var type = (string)o["type"];
            JArray enumeration = o["enum"] as JArray;
            if (enumeration != null && enumeration.Count > 0 && enumeration.Count <= 8)
                return string.Join(" | ", enumeration.Select(v => v.Type == JTokenType.String ? JsonConvert.SerializeObject((string)v) : v.ToString(Formatting.None)));
            if (type == "string") return "string";
            if (type == "integer" || type == "number") return "number";
            if (type == "boolean") return "boolean";
            if (type == "null") return "null";
            if (type == "array")
            {
                var items = o["items"];
                return "Array<" + (items != null ? SchemaType(items, depth + 1) : "unknown") + ">";
            }
            if (type == "object" || o["properties"] is JObject)
            {
                var props = o["properties"] as JObject;
                if (props == null || props.Count == 0) return "Record<string, unknown>";
                var required = new HashSet<string>(StringComparer.Ordinal);
                if (o["required"] is JArray req)
                    foreach (var item in req)
                        if (item.Type == JTokenType.String)
                            required.Add((string)item);
                var parts = new List<string>();
                foreach (var prop in props.Properties().Take(40))
                    parts.Add(prop.Name + (required.Contains(prop.Name) ? "" : "?") + ": " + SchemaType(prop.Value, depth + 1));
                if (props.Count > 40) parts.Add("...");
                var text = "{ " + string.Join("; ", parts) + " }";
                return text.Length <= 1200 ? text : text.Substring(0, 1200) + "… }";
            }
            if (o["anyOf"] is JArray anyOf && anyOf.Count > 0)
                return string.Join(" | ", anyOf.Take(6).Select(x => SchemaType(x, depth + 1)));
            if (o["oneOf"] is JArray oneOf && oneOf.Count > 0)
                return string.Join(" | ", oneOf.Take(6).Select(x => SchemaType(x, depth + 1)));
            return "unknown";
        }
    }
}

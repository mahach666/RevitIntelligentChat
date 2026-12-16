using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Инструменты Revit для агента. Модель данных и операции — у <see cref="IRevitGateway"/>; здесь разбор аргументов,
    /// группы, подтверждения записи, режим «только чтение», dryRun и наборы результатов.
    /// </summary>
    public sealed partial class RevitTools : IMcpToolProvider, IToolCatalog
    {
        public const string ReadOnlyRefusal = WriteModeSwitch.ReadOnlyRefusal;

        private static readonly TimeSpan DefaultConfirmTimeout = TimeSpan.FromMinutes(2);

        private readonly IRevitGateway _gateway;
        private readonly IConfirmationService _confirmations;
        private readonly WriteModeSwitch _mode;
        private readonly TimeSpan _confirmTimeout;
        private readonly Action<string, object> _log;
        private readonly Func<string, bool> _groupEnabled;
        private readonly Func<FolderPolicy> _filePolicy;
        private readonly IReadOnlyList<ToolEntry> _entries;
        private readonly IReadOnlyList<McpToolDefinition> _all;

        public RevitTools(IRevitGateway gateway, IConfirmationService confirmations, WriteModeSwitch mode,
            Action<string, object> log = null, TimeSpan? confirmTimeout = null, Func<string, bool> groupEnabled = null,
            Func<FolderPolicy> filePolicy = null)
        {
            _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _log = log;
            _confirmTimeout = confirmTimeout ?? DefaultConfirmTimeout;
            _groupEnabled = groupEnabled ?? (id => true);
            _filePolicy = filePolicy ?? (() => null);

            var entries = new List<ToolEntry>();
            entries.AddRange(ReadEntries());
            entries.AddRange(EditEntries());
            entries.AddRange(FamilyEntries());
            entries.AddRange(DocumentationEntries());
            entries.AddRange(AnalysisEntries());
            entries.AddRange(MepEntries());
            entries.AddRange(LinkEntries());
            entries.AddRange(DocumentEntries());
            _entries = entries;
            _all = entries.Select(e => e.Definition).ToList();
            foreach (var duplicate in _all.GroupBy(d => d.Name).Where(g => g.Count() > 1))
                throw new InvalidOperationException("Инструмент объявлен дважды: " + duplicate.Key);
            _mode.Changed += (s, e) => ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler ToolsChanged;

        /// <summary>Все инструменты, в том числе скрытые в режиме «только чтение» и выключенными группами. Нужен документации и тестам.</summary>
        public IReadOnlyList<McpToolDefinition> AllTools => _all;

        /// <summary>Группа каждого инструмента: по ней настройки и тесты находят, что включено.</summary>
        public string GroupOf(string toolName) => _entries.FirstOrDefault(e => e.Definition.Name == toolName)?.Group;

        public IReadOnlyList<McpToolDefinition> ListTools() =>
            _entries.Where(e => _groupEnabled(e.Group) && (e.Definition.ReadOnly || _mode.Mode == WriteMode.ReadWrite))
                .Select(e => e.Definition).ToList();

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var entry = _entries.FirstOrDefault(e => e.Definition.Name == name);
            if (entry == null)
                return McpToolResult.Error("Неизвестный инструмент: " + name);
            if (!_groupEnabled(entry.Group))
                return McpToolResult.Error("Группа инструментов «" + RevitToolGroups.TitleOf(entry.Group) + "» выключена в настройках чата (вкладка «Доступ»). Скажи об этом пользователю.");
            if (!entry.Definition.ReadOnly && _mode.Mode == WriteMode.ReadOnly)
            {
                _log?.Invoke("write-refused", new { tool = name, reason = "read-only" });
                return McpToolResult.Error(ReadOnlyRefusal);
            }

            try
            {
                return await entry.Handler(arguments ?? new JObject(), cancellation).ConfigureAwait(false);
            }
            catch (RevitToolException ex)
            {
                LogToolError(name, ex.Code ?? "refused", ex.Message);
                return McpToolResult.Error(ex.Message);
            }
            catch (ToolFailure ex)
            {
                LogToolError(name, ex.Declined ? "declined" : "tool-failure", ex.Message);
                return ex.Declined ? McpToolResult.Refused(ex.Message) : McpToolResult.Error(ex.Message);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) && LogToolError(name, ex.GetType().Name, ex.Message))
            {
                throw;
            }
        }

        private const int LoggedErrorChars = 200;

        private bool LogToolError(string tool, string code, string message)
        {
            var text = (message ?? "").Replace("\r", " ").Replace("\n", " ");
            _log?.Invoke("tool-error", new { tool, code, message = text.Length > LoggedErrorChars ? text.Substring(0, LoggedErrorChars) + "…" : text });
            return false;
        }

        private sealed class ToolEntry
        {
            public McpToolDefinition Definition;
            public string Group;
            public Func<JObject, CancellationToken, Task<McpToolResult>> Handler;
        }

        private static ToolEntry ReadTool(string group, string name, string description, JObject schema, Func<JObject, CancellationToken, Task<McpToolResult>> handler) =>
            new ToolEntry { Group = group, Definition = new McpToolDefinition(name, description, schema, true), Handler = handler };

        private static ToolEntry WriteTool(string group, string name, string description, JObject schema, Func<JObject, CancellationToken, Task<McpToolResult>> handler) =>
            new ToolEntry { Group = group, Definition = new McpToolDefinition(name, description, schema, false), Handler = handler };

        /// <summary>Инструмент только читает шлюз и отдаёт ответ как есть (таблица → набор, JSON или картинка).</summary>
        private ToolEntry GatewayRead(string group, string name, string description, JObject schema) =>
            ReadTool(group, name, description, schema, (args, ct) => ReadFromGateway(name, args, ct));

        /// <summary>Инструмент записи без собственной подготовки аргументов: dryRun из аргументов, план и применение.</summary>
        private ToolEntry GatewayWrite(string group, string name, string description, JObject schema) =>
            WriteTool(group, name, description, schema, (args, ct) => WriteAsync(name, args, ct, ToolArgs.Bool(args, "dryRun")));

        private async Task<McpToolResult> ReadFromGateway(string tool, JObject args, CancellationToken ct)
        {
            var result = await _gateway.ReadAsync(tool, args, ct).ConfigureAwait(false);
            return RenderRead(result);
        }

        private static McpToolResult RenderRead(RevitReadResult result)
        {
            if (result == null)
                return McpToolResult.Ok(new JObject());
            if (result.Table != null)
            {
                var table = result.Table;
                var answer = DataSetPublisher.Publish(table.Columns, table.Rows, table.Title, table.PreviewRows, table.Note, table.Truncated);
                if (result.Extra != null)
                {
                    foreach (var prop in result.Extra.Properties())
                        answer[prop.Name] = prop.Value;
                }
                if (result.Images != null && result.Images.Count > 0)
                    return McpToolResult.OkWithImages(answer.ToString(Newtonsoft.Json.Formatting.None), ToToolImages(result.Images));
                return McpToolResult.Ok(answer);
            }
            if (result.Images != null && result.Images.Count > 0)
            {
                var payload = result.Json == null ? "{}" :
                    result.Json.Type == JTokenType.String ? (string)result.Json :
                    result.Json.Type == JTokenType.Null ? "{}" : result.Json.ToString(Newtonsoft.Json.Formatting.None);
                return McpToolResult.OkWithImages(payload, ToToolImages(result.Images));
            }
            if (result.Json == null || result.Json.Type == JTokenType.Null)
                return McpToolResult.Ok(new JObject());
            if (result.Json.Type == JTokenType.String)
                return McpToolResult.Ok((string)result.Json);
            return McpToolResult.Ok(result.Json);
        }

        private static IEnumerable<ToolImage> ToToolImages(IList<RevitImage> images) =>
            images.Select(i => new ToolImage(i.MimeType, i.Data, i.Caption)).ToList();

        /// <summary>Инструменты, чья карточка не отключается режимом «Без подтверждений»: удаление, очистка, сохранение, открытие/закрытие и экспорт файлов.</summary>
        private static readonly HashSet<string> AlwaysConfirmed = new HashSet<string>(StringComparer.Ordinal)
        {
            "delete_elements", "delete_cad_imports", "purge_unused", "delete_schedule",
            "save_document", "save_document_as", "open_document", "close_document", "sync_with_central", "export_document",
        };

        public static bool AlwaysAsksConfirmation(string tool) => AlwaysConfirmed.Contains(tool);

        public static string ConfirmationLabel(ConfirmationDecision decision, bool withoutCard) =>
            decision == ConfirmationDecision.Approved && withoutCard ? "AutoApproved" : decision.ToString();

        private async Task<McpToolResult> WriteAsync(string tool, JObject args, CancellationToken ct, bool dryRun)
        {
            args = ExpandWriteArguments(tool, args ?? new JObject());
            var plan = await _gateway.PrepareWriteAsync(tool, args, ct).ConfigureAwait(false);
            if (plan == null)
                throw new RevitToolException("Инструмент не вернул план изменения.", "no-plan");
            if (dryRun)
            {
                return McpToolResult.Ok(new JObject
                {
                    ["dryRun"] = true,
                    ["title"] = plan.Title,
                    ["willChange"] = new JArray(plan.Lines ?? new string[0]),
                    ["nothingToDo"] = plan.NothingToDo != null,
                    ["hint"] = "Ничего не изменено. Повтори вызов без dryRun, чтобы показать карточку подтверждения и применить изменение.",
                });
            }
            if (plan.NothingToDo != null)
            {
                return McpToolResult.Ok(new JObject
                {
                    ["applied"] = false,
                    ["nothingToDo"] = true,
                    ["message"] = plan.NothingToDo,
                });
            }

            var request = new ConfirmationRequest { Title = plan.Title, Lines = plan.Lines };
            var always = AlwaysConfirmed.Contains(tool);
            var withoutCard = !always && _mode.AutoApprove;
            var decision = always
                ? await _confirmations.RequestAsync(request, _confirmTimeout, ct).ConfigureAwait(false)
                : await _mode.ConfirmWriteAsync(_confirmations, request, _confirmTimeout, ct, _log, tool).ConfigureAwait(false);
            _log?.Invoke("confirmation", new { tool, decision = ConfirmationLabel(decision, withoutCard) });

            switch (decision)
            {
                case ConfirmationDecision.Rejected:
                    return McpToolResult.Refused("Пользователь отклонил изменение в Revit. Не повторяй запрос без новой просьбы пользователя.");
                case ConfirmationDecision.TimedOut:
                    return McpToolResult.Refused("Пользователь не ответил на запрос подтверждения за " + _confirmTimeout.TotalMinutes.ToString("0.#") + " мин. Изменение не выполнено.");
                case ConfirmationDecision.Cancelled:
                    return McpToolResult.Refused("Подтверждение отменено (чат остановлен или Revit закрывается). Изменение не выполнено.");
            }

            if (_mode.Mode == WriteMode.ReadOnly)
                return McpToolResult.Error(ReadOnlyRefusal + " Изменение не выполнено.");

            var outcome = await _gateway.ApplyWriteAsync(tool, plan, ct).ConfigureAwait(false);
            return McpToolResult.Ok(outcome ?? new JObject());
        }

        /// <summary>
        /// Разворачивает ссылки на набор результатов: set="s1" в elementIds (для пакетных инструментов) или в items (для set_parameters).
        /// Наборы живут в текущем разговоре (DataSetScope), поэтому разворачивание делается здесь, а не в шлюзе Revit.
        /// </summary>
        private static JObject ExpandWriteArguments(string tool, JObject args)
        {
            var setToken = args["set"];
            if (setToken == null || setToken.Type == JTokenType.Null)
                return args;
            var setId = (string)setToken;
            if (string.IsNullOrWhiteSpace(setId))
                return args;
            var store = DataSetScope.Current;
            if (store == null)
                throw new ToolFailure("Наборы результатов доступны только в разговоре со встроенным агентом. Передай элементы списком elementIds или items.");
            var set = store.Get(setId);
            var copy = (JObject)args.DeepClone();
            copy.Remove("set");

            if (string.Equals(tool, "set_parameters", StringComparison.Ordinal))
            {
                var idCol = FindColumn(set, "elementId", "id");
                if (idCol < 0)
                    throw new ToolFailure("В наборе " + set.Id + " нет колонки elementId (или id). Колонки: " + string.Join(", ", set.Columns) + ".");
                var parameterCol = FindColumn(set, "parameter", "parameterName");
                var valueCol = FindColumn(set, "value");
                var clearCol = FindColumn(set, "clear");
                var fixedParameter = copy["parameter"] == null || copy["parameter"].Type == JTokenType.Null ? null : (string)copy["parameter"];
                if (fixedParameter == null && parameterCol < 0)
                    throw new ToolFailure("В наборе " + set.Id + " нет колонки parameter, и параметр не задан аргументом parameter. Колонки: " + string.Join(", ", set.Columns) + ".");
                if (valueCol < 0 && FindColumn(set, "clear") < 0 && fixedParameter == null)
                    throw new ToolFailure("В наборе " + set.Id + " нет колонки value. Колонки: " + string.Join(", ", set.Columns) + ".");
                var items = copy["items"] as JArray;
                if (items == null || items.Type != JTokenType.Array)
                {
                    items = new JArray();
                    copy["items"] = items;
                }
                foreach (var row in set.Rows)
                {
                    if (row == null || row.Length == 0)
                        continue;
                    var idText = Cells.Text(row[idCol]).Trim();
                    if (idText.Length == 0)
                        continue;
                    long id;
                    if (!long.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                        throw new ToolFailure("В наборе " + set.Id + " значение elementId «" + idText + "» не является числом.");
                    var parameter = fixedParameter ?? (parameterCol >= 0 ? Cells.Text(row[parameterCol]).Trim() : "");
                    var item = new JObject { ["elementId"] = id };
                    if (!string.IsNullOrEmpty(parameter))
                        item["parameter"] = parameter;
                    if (valueCol >= 0)
                        item["value"] = Cells.Text(row[valueCol]);
                    if (clearCol >= 0 && Cells.Text(row[clearCol]).Trim().Length > 0)
                    {
                        bool clear;
                        if (bool.TryParse(Cells.Text(row[clearCol]).Trim(), out clear))
                            item["clear"] = clear;
                    }
                    items.Add(item);
                }
                return copy;
            }

            var elementCol = FindColumn(set, "elementId", "id");
            if (elementCol < 0)
                throw new ToolFailure("В наборе " + set.Id + " нет колонки elementId (или id). Колонки: " + string.Join(", ", set.Columns) + ".");
            var ids = copy["elementIds"] as JArray;
            if (ids == null || ids.Type != JTokenType.Array)
            {
                ids = new JArray();
                copy["elementIds"] = ids;
            }
            var seen = new HashSet<long>(ParseIds(ids));
            foreach (var row in set.Rows)
            {
                if (row == null || row.Length == 0)
                    continue;
                var idText = Cells.Text(row[elementCol]).Trim();
                if (idText.Length == 0)
                    continue;
                long id;
                if (!long.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                    throw new ToolFailure("В наборе " + set.Id + " значение elementId «" + idText + "» не является числом.");
                if (seen.Add(id))
                    ids.Add(id);
            }
            return copy;
        }

        private static int FindColumn(DataSet set, params string[] names)
        {
            foreach (var name in names)
            {
                var index = set.TryColumnIndex(name);
                if (index >= 0)
                    return index;
            }
            return -1;
        }

        private static IEnumerable<long> ParseIds(JArray array)
        {
            if (array == null)
                yield break;
            foreach (var token in array)
            {
                long id;
                if (token.Type == JTokenType.Integer)
                    yield return (long)token;
                else if (long.TryParse((string)token, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                    yield return id;
            }
        }

        // ---- работа с файлами (общая для инструментов, читающих и пишущих файлы) ----

        private FolderPolicy RequireFiles() =>
            _filePolicy() ?? throw new ToolFailure("Работа с файлами компьютера выключена в настройках чата. Включите «Разрешить агенту работать с файлами на этом компьютере» (вкладка «Доступ», раздел «Файлы») и укажите папку.");

        private async Task<string> AuthorizeReadFileAsync(string path, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ToolFailure("Не задан путь к файлу (path).");
            var policy = RequireFiles();
            return await policy.AuthorizeAsync(path, false, ct).ConfigureAwait(false);
        }

        private async Task<string> AuthorizeWriteFileAsync(string path, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ToolFailure("Не задан путь к файлу (path).");
            var policy = RequireFiles();
            return await policy.AuthorizeAsync(path, true, ct).ConfigureAwait(false);
        }

        private async Task<string> AuthorizeWriteFolderAsync(string folder, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(folder))
                throw new ToolFailure("Не задана папка (folder).");
            var policy = RequireFiles();
            return await policy.AuthorizeAsync(folder, true, ct, pathIsFolder: true).ConfigureAwait(false);
        }
    }
}


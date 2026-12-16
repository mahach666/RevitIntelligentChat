# Архитектура

## Общая схема

```
Revit (UI-поток)
  RevitApp (OnStartup) ──► панель DockablePane + лента «Чат с ИИ»
        │
  OpenChatCommand ──► RevitChatHost.EnsureStarted(uiApp)
        │                    │
        │                    ├─ ChatHostBuilder(RevitProfile.Create(), Dispatcher)
        │                    ├─ RevitChatSurface (панель / окно)
        │                    ├─ RevitTools (Core, 112 инструментов)
        │                    ├─ StandardModules + ExternalEnginesModule
        │                    └─ RevitGateway ──► RevitApiExecutor (ExternalEvent)
        │
  ChatView (NetIntelligentChat.Wpf) ◄─► ChatHost / агент (фоновый поток)
                                             │
                                       RevitTools.CallAsync
                                             │ ReadAsync /
                                             │ PrepareWriteAsync / ApplyWriteAsync
                                       RevitGateway (UI-поток Revit)
                                             │
                                       Revit API (Document, Transaction)
```

## Проекты

### `RevitIntelligentChat.Core` (`netstandard2.0`)

Не ссылается на Revit API и WPF. Зависит от `NetIntelligentChat.Core` `0.1.10`.

- `Revit/RevitTools*.cs` — описание и обработка 112 инструментов (`IMcpToolProvider`, `IToolCatalog`), разбитые по partial-файлам: `Read`, `Edit`, `Documentation`, `Families`, `Analysis`, `Mep`, `Links`, `Documents`.
- `Revit/RevitModels.cs` — `RevitReadResult`, `RevitWritePlan`, `RevitTable`, `RevitImage`, `RevitToolException`, `ToolFailure`.
- `Revit/IRevitGateway.cs` — контракт с надстройкой: `ReadAsync`, `PrepareWriteAsync`, `ApplyWriteAsync`.
- `Revit/RevitSchema.cs` — помощники JSON-схем (`ToolArgs.Schema`, `Str`, `Int`, `Enum`, `Obj`, `Strs`, `Ids`, `Point`, `Vector`, `Array`).
- `Revit/RevitToolGroups.cs` — 8 групп с флагами включения в настройках («Доступ»).
- `Revit/RevitProfile.cs`, `RevitPrompt.cs`, `RevitRussian.cs`, `RevitDefaults.cs` — профиль чата, системный промпт, русские переводы, настройки первого запуска (`ReadWrite` — «С подтверждением»).

### `RevitIntelligentChat.Plugin`

Многоцелевой проект: `net48` (R20–R24), `net8.0-windows` (R25–R26), `net10.0-windows` (R27). В одну сборку `RevitIntelligentChat.dll` компилируются:

- исходники `Core` (как в PilotIntelligentChat);
- исходники `NetIntelligentChat.Sources` (ядро, WPF-чат, модули);
- код надстройки Revit.

Внешние зависимости при сборке:

- `Nice3point.Revit.Api.RevitAPI` и `RevitAPIUI` закреплённых версий под каждый год (`PrivateAssets=all`, без копирования в выход);
- `Newtonsoft.Json` `13.0.1` — только для компиляции; DLL вшивается ресурсом `RevitIntelligentChat.Libs.Newtonsoft.Json.dll`;
- `ProtectedData` (на `net8.0`/`net10.0` копируется NuGet и тоже вшивается в ресурсы целью `EmbedLibraries`);
- `NetIntelligentChat.Sources` `0.1.10`; цель `NicCopyBridge` кладёт `nic-bridge.exe` и конфиг в `bridge\`.

Манифест `.addin` создаётся целью `WriteAddinManifest`, Debug-сборка копируется в `%APPDATA%\Autodesk\Revit\Addins\<год>\` целью `DeployAddin` (манифест — в корень `Addins\<год>`, файлы — в подпапку `RevitIntelligentChat\`).

#### Точка входа и хостинг

- `Entry/RevitApp.cs`, `Entry/RevitRibbon.cs` — `IExternalApplication`; на старте ставит обработчик `AssemblyResolve` (`EmbeddedLibraries.Install`), регистрирует стыкуемую панель `RevitPaneProvider` (GUID `2E9A8F41-5C7D-4B6E-9F10-7A3D4C8E1B62`, справа, мин. 420×400, скрыта по умолчанию) и строит ленту: вкладка/панель «RevitIntelligentChat» с кнопкой «Чат с ИИ» / «Chat with AI» (подписи из `RevitUiText`, обновляются при смене языка чата). Ошибки старта пишутся в `%LOCALAPPDATA%\RevitIntelligentChat\startup-failure.txt` и не роняют Revit.
- `Entry/OpenChatCommand.cs` — `IExternalCommand`; вызывает `RevitChatHost.EnsureStarted(uiApp)` и `host.OpenChat()`.
- `Hosting/RevitChatHost.cs` — единственный экземпляр на сеанс. Ключ документа — `PathName|Title`: при смене активного документа чат пересоздаётся (история и настройки на диске сохраняются). Собирает `ChatHostBuilder`: профиль Revit, контекст (имя и путь модели), поверхность, инструменты, `HostTheme(RevitTheme.PrefersDark)`, `HostLanguage(...)` (язык Revit через `RevitLanguage`), `Defaults(RevitDefaults.FirstRun)`, `StandardModules()`, при `NIC_ENGINES` — `ExternalEnginesModule`. Подписан на `Loc.Changed` (обновляет заголовок и подписи ленты) и на `UIApplication.ThemeChanged` (Revit 2024+, переприменяет тему в режиме «как в Revit»).
- `Hosting/RevitChatSurface.cs` — `IChatSurface`: вставляет WPF-представление чата в `RevitPaneProvider.Root` и показывает панель; если панель недоступна, создаёт отдельное окно 520×760 с владельцем — главным окном Revit.
- `Hosting/RevitApiExecutor.cs` — очередь вызовов на UI-поток: `ExternalEvent` + `ConcurrentQueue`; `InvokeAsync` возвращает `Task<T>`, поддерживает `CancellationToken`. Все методы `RevitGateway` работают через него.

#### Слой Revit (`Revit/RevitGateway*.cs`)

`RevitGateway` реализует `IRevitGateway`; `Dispatch`-файлы сопоставляют имена инструментов обработчикам чтения и записи, разбитым по доменам:

- `Model.cs` — сведения о модели, виды, листы, таблицы, материалы, помещения/зоны/пространства, фазы, ревизии, проектные данные, рабочие наборы;
- `Elements.cs` — поиск и карточка элементов, параметры, геометрия, отношения, коллизии, расстояния;
- `Edit.cs` — параметры, трансформации, удаление, смена типа, создание уровней/осей/стен/перекрытий/потолков/помещений/семейств/материалов/групп/соединений;
- `Docs.Views.cs`, `Docs.Annotations.cs`, `Docs.Sheets.cs` — виды, шаблоны, фильтры, переопределения, марки, примечания, размеры, ревизии, листы, видовые экраны, таблицы;
- `Graphics.cs` — выделение элементов в окне, слои конструкций, инспекция графики вида и проверка фильтров, копирование фильтров, временная изоляция, внутренние виды-разрезы помещений;
- `FamiliesMepLinks.cs` — загрузка и типы семейств, инженерные сети и соединители, связи и общие координаты;
- `Documents.cs` — открытие/сохранение/закрытие/синхронизация, экспорт (PDF, DWG, DXF, IFC, gbXML, изображения), очистка неиспользуемого, рабочие наборы;
- `Qa.cs` — статистика, здоровье модели, заполненность параметров, дубликаты, именование, ненайденные марки, анализ листов, аудит семейств;
- `RevitHelpers.cs` — единицы, JSON-аргументы, категории, параметры, типы, форматирование.

## Потоки и транзакции

1. Агент вызывает инструмент с фонового потока.
2. `RevitTools` проверяет группу и режим записи, затем вызывает шлюз.
3. `RevitGateway` ставит работу в `RevitApiExecutor`, `ExternalEvent` выполняет её на UI-потоке Revit.
4. **Чтение**: `ReadAsync` возвращает `RevitReadResult` (`Json`, `Table`, `Extra`, `Images`).
5. **Запись** (`WriteAsync` в Core):
   - `PrepareWriteAsync` проверяет аргументы по документу, разрешает имена в `ElementId`, формирует строки карточки и `Payload`. Модель не меняется; `dryRun=true` останавливается здесь.
   - `ConfirmationRequest` показывается пользователю (кроме инструментов `AlwaysConfirmed`, которые всегда спрашивают карточку: `delete_elements`, `delete_cad_imports`, `purge_unused`, `delete_schedule`, `save_document`, `save_document_as`, `open_document`, `close_document`, `sync_with_central`, `export_document`).
   - `ApplyWriteAsync` применяет `Payload` одной транзакцией и возвращает итог (`applied`, id, `problems`, `warnings`, проверенные значения).
6. `InTransaction` в `RevitGateway.WriteCore.cs`: `RevitFailureCollector` удаляет предупреждения (они возвращаются в `warnings`), при ошибке откатывает транзакцию; ошибки формулируются как `ToolFailure("Revit не применил изменение: …")`, к сообщению добавляются id виновных элементов. После записи многие инструменты перечитывают значения (например, `set_parameters` возвращает `verified`).
7. Исключения откатывают транзакцию; ошибки инструментов возвращаются модели как результат с ошибкой, а не прячутся.

Наборы данных (`sN`) публикуются в Core после получения `RevitTable` от шлюза: `DataSetScope` — `AsyncLocal`, который не переживает переход через `ExternalEvent`, поэтому публикация выполняется в контексте вызывающего потока (`DataSetPublisher.Publish`).

## Единицы и разрешение имён

- Длины и координаты в аргументах и ответах — **мм**, площади — **м²**, объёмы — **м³**, углы — **градусы**.
- Значения параметров Revit читаются и пишутся через строковые значения (`GetValueString`/`SetValueString`), то есть в единицах отображения проекта.
- Параметр ищется по имени, `BuiltInParameter` (например, `ALL_MODEL_MARK`), GUID общего параметра или псевдониму; разрешение не зависит от языка интерфейса Revit.
- Категория принимает `OST_*`, английское имя (`Walls`, `Doors`), псевдонимы или локализованное название.

## Совместимость с Newtonsoft.Json

Revit и сторонние надстройки загружают в процесс разные версии Newtonsoft.Json с одинаковой идентичностью сборки `13.0.0.0`:

| Revit | Файл Newtonsoft.Json | Версия файла |
|---|---|---|
| 2020 | `Newtonsoft.Json.dll` | 9.0.1 |
| 2021–2022 | `Newtonsoft.Json.dll` | 11.0.2 |
| 2023–2025 | `Newtonsoft.Json.dll` | 13.0.1 |
| 2027 | `Newtonsoft.Json.dll` | 13.0.3 |

В 13.0.1–13.0.3 отсутствует перегрузка `JToken.ToString(Formatting)` (её вернули только в 13.0.4). Если компилироваться против 13.0.4, вызовы из `NetIntelligentChat.Sources` падают с `MissingMethodException` на Revit 2023–2027 или при загруженном другими надстройками Newtonsoft 13.0.1–13.0.3.

Решение:

- проект компилируется против **Newtonsoft.Json 13.0.1**;
- `Hosting/NewtonsoftCompat.cs` добавляет в область `Newtonsoft.Json.Linq` внутренний метод-расширение `ToString(this JToken, Formatting)`, переводящий вызов в `ToString(Formatting, JsonConverter[])`, который есть во всех версиях 13.x; при компиляции против 13.0.4 побеждает штатный метод;
- `EmbeddedLibraries` поднимает встроенный ресурс `RevitIntelligentChat.Libs.Newtonsoft.Json.dll`, если среда не дала подходящую сборку (Revit 2020–2022 и т. п.).

Для `net48` проект также собирается против `System.Net.Http` 4.0.0.0 из .NET Framework (цель `UseFrameworkSystemNetHttp`), иначе Revit пишет в журнал `Assembly version conflict` (Revit держит в процессе 4.0.0.0, эталонная сборка `net48` — 4.2.0.0).

## Совместимость с версиями Revit

Условные символы: `REVIT2020` … `REVIT2027`, `REVIT2021_OR_LATER` … `REVIT2027_OR_LATER`.

- `Floor.Create` и `Ceiling.Create` с контурами доступны с Revit 2022; на 2020/2021 перекрытие создаётся через `Document.Create.NewFloor`, а создание потолка возвращает понятную ошибку `ToolFailure`.
- `IndependentTag.GetTaggedLocalElementIds` используется с 2022, на 2020/2021 — `TaggedLocalElementId`.
- Удаление рабочих наборов через `DeleteWorksetSettings` — только с Revit 2025.
- Экспорт PDF (`ExportPDF`) — с Revit 2022.
- `ParameterFilterRuleFactory`: перегрузки строковых правил без `caseSensitive` — с Revit 2023, на 2020–2022 используется трёхаргументная форма.
- `ElementId`: `.Value` для `REVIT2024_OR_LATER` и выше, `.IntegerValue` для 2020–2023.
- `SpatialElement`-коллекторы: `Room`, `Area`, `Space`, `SpatialElementTag` нельзя передавать в `OfClass` напрямую (Revit бросает исключение «not in Revit's native object model»); используется `OfClass(typeof(SpatialElement))`/`SpatialElementTag` с фильтрацией LINQ.

## Локализация и данные

- По умолчанию тема и язык чата — «как в Revit»: `HostTheme` (`RevitTheme.PrefersDark`) читает `UIThemeManager.CurrentTheme` в Revit 2024+ (в 2020–2023 интерфейс светлый), `HostLanguage` (`RevitLanguage.Current`) — `Application.Language` (`ru-RU`, `en-US`, …); при недоступности берётся язык/тема Windows. Пользователь может выбрать язык и тему явно в настройках; `Loc.Changed` обновляет заголовок чата и подписи кнопки/подсказок ленты (`RevitUiText`: русский для `ru`, английский для остальных). Русские тексты профиля зарегистрированы через `Loc.Register(LanguageCodes.Russian, RevitRussian.Entries)`.
- Каталог данных: `%LOCALAPPDATA%\RevitIntelligentChat\` (`settings.json`, зашифрованные секреты и история, `logs`, `instructions`, `commands`, `workspace`). Секреты и история шифруются DPAPI текущего пользователя средствами NetIntelligentChat.
- Журнал запуска чата: `%LOCALAPPDATA%\RevitIntelligentChat\logs\chat-YYYYMMDD.log`; ошибки старта надстройки — `%LOCALAPPDATA%\RevitIntelligentChat\startup-failure.txt`.

# Исследование Revit MCP-серверов и покрытие инструментов

## Метод

Изучены открытые репозитории популярных Revit MCP-серверов, их каталоги инструментов и схемы, а также официальная документация Autodesk Revit Public MCP Server. Для каждого проекта выделялись: транспорт (MCP поверх stdio/HTTP), способ интеграции с Revit (плагин .NET, pyRevit Routes, внешний мост), количество и состав инструментов, принципы безопасности и подтверждений. Собранные инвентари имён и схем использованы при проектировании каталога.

Дополнительно выполнена декомпиляция **NonicaTab PRO 4.8.0.14** (закрытый продукт): установщик `NonicaTab-PRO-Installer-v4.8.0.14.exe` получен с `nonica.io` (публичная ссылка со страницы оплаты), распакован штатным ключом Advanced Installer `/extract`, управляемые сборки `Core_NonicaTabPRO_Net10.dll`, `Core_NonicaTabPRO_MCP.dll` и `NonicaPro.dll` декомпилированы `ilspycmd` 9.1; `RevitMCPConnection.exe` — нативный исполняемый файл без управляемых метаданных (анализ по строкам/ресурсам). Подробности и вынесенные идеи — в разделе ниже.

**Horizun Pro** и **Autodesk Revit Public MCP Server** скачать без учётной записи не удалось: установщик Horizun Suite выдаётся только аккаунтам с платным планом (`/api/suite/installer` → 401), а Revit 2027 MCP Server — отдельный аддон из Autodesk Account (в системе не установлен). Публичный установщик Horizun Community 6.0.0 (Inno Setup 6.7) скачан; innoextract 1.9 поддерживает Inno Setup только до 6.0.5, а сам Community открыт исходниками (Apache-2.0) и не содержит 42 Pro-инструментов. Для этих двух продуктов использованы только опубликованные документация, схемы и счётчики инструментов.

## Обзор источников

| Источник | Тип / лицензия | Инструменты | Что взято в RevitIntelligentChat |
|---|---|---|---|
| [Autodesk Revit Public MCP Server](https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-RevitMcp/files/revitmcp_tools.html) | Официальный, технический превью (Read / Write / Experimental) | 39 (`get_active_context`, `query_model`, `get_element_data`, `modify_element_parameters`, `delete_elements`, `move_elements`, `rotate_elements`, `create_section_view`, `create_sheet`, `rename_sheet`, `set_sheet_number`, `create_plan_views`, `get_views`, `get_sheets`, `get_views_on_sheets`, `create_schedule`, `get_schedule_definition`, `modify_schedule_filters/grouping/sorting`, `get_rooms`, `get_room_boundaries`, `tag_elements`, `export_ifc`, `export_gbxml`, `export_views`, `select_elements`, `show_elements`, `open_view`, `get_annotation_include_categories`, `set_annotation_include_categories`, …) | Разделение Read/Write, контекст и выделение (`get_active_context`), запросы (`query_elements`), карточка элемента, работа с листами/видами/таблицами/помещениями/марками, экспорт IFC/gbXML/PDF/изображений, `open_view` не как отдельный инструмент, а через `set_view_properties`/`capture_view` |
| [Horizun Revit MCP (Community)](https://github.com/HorizunGroup/horizun-revit-mcp) | Открытый Apache-2.0; Pro 6.0.6 — 152 инструмента (закрытый) | Community: 110 (38 read-only), 573 подоперации | Идея строгих контрактов и повторного чтения после записи, dry-run/подтверждения, аудит модели и геометрии (планиметрия, объёмы, комнаты, финиши), работа с листами/видами/размерами, IFC/обмен, проверки перед записью; в наш каталог вошли `get_quantities`, `model_health`, `audit_naming`, `analyze_sheet_layout`, `create_dimensions`, `manage_join`, `set_parameters`/`modify_parameters`, `manage_revisions`, `manage_groups`, `purge_unused` |
| [RevitCortex](https://github.com/LuDattilo/RevitCortex) | Открытый | 288 сигнатур инструментов (`tool-schemas.txt`) | Широкий охват параметров/семейств/сталей/листов/видов/импорта; выбраны практичные для чата операции: `batch`-подобные массовые действия через наборы, листы/виды, фильтры, переопределения, семейства, `manage_view_filters` |
| [BIMproxy](https://github.com/bimproxy/bimproxy-mcp) | Открытый | 154 инструмента: 64 Read, 78 Write, 7 View, 4 Destructive, 1 Script | Единый JSON-конверт, разделение Risk-уровней, схема версий, `run_tool`/`describe_tool`; в нашем чате — `problems`/`warnings`, `AlwaysConfirmed` для destructive, группы доступа, строгие `read-only` проверки |
| [bimwright rvt-mcp](https://github.com/bimwright/bimwright-rvt-mcp) | Открытый | 263 встроенных инструмента в 24 наборах (по умолчанию 66, read-only 106) | Профили команд/наборы, `change_element_type`, `create_*`, `tag_elements`, таблицы, виды, семейства, анализ MEP и коллизии; идея наборов `toolsets` → 8 групп инструментов в настройках |
| [Revit Model MCP](https://github.com/sharafutdinovdi/revit-model-mcp) | Открытый | 94 инструмента по умолчанию | Двухшаговый confirm-token, read-only режим и ограничения по toolset; в NetIntelligentChat это заменено карточками подтверждения и режимами доступа; добавлены аудит и анализ, похожие на model-audit |
| [revit-mcp (Delures)](https://github.com/Delures/revit-mcp) | Открытый C#, Revit 2019–2027 | Набор C#-инструментов + произвольный C#-скрипт | Поддержка 2019–2027, встроенная панель агента, clash detection, создание элементов; у нас — мультиверсионная сборка 2020–2027 без исполнения произвольного кода (безопаснее для модели) |
| [Demolinator revit-mcp-server](https://github.com/Demolinator/revit-mcp-server) | Открытый, pyRevit Routes | 48 | Идеи MEP/анализа/документации/сохранения; наш слой работает без pyRevit и внешних HTTP-портов, внутри процесса Revit |
| [mcp-servers-for-revit (Python)](https://github.com/mcp-servers-for-revit/mcp-server-for-revit-python) | Открытый, pyRevit Routes | 20 | Локальное связывание, подтверждение изменяющих запросов, только loopback; у нас — подтверждения карточками NetIntelligentChat и файловая политика |
| [Oakplank RevitMCP](https://github.com/oakplank/RevitMCP) | Открытый C# add-in | Инструменты чтения/изменения/визуализации | Автономный C#-плагин и локальный мост без фоновых сервисов; у нас — один плагин и встроенный чат |
| [Nonica AI Connector for Revit](https://github.com/NonicaTeam/AI-Connector-for-Revit) | Закрытый, NonicaTab PRO 4.8.0.14 | 65 инструментов в Revit-части (`ExtEventWithResponse.cs`) + серверные инструменты отчётов/обёрток | Декомпилирован; взяты идеи и реализованы `select_elements`, `get_material_layers`, `inspect_view_graphics`, `copy_view_filters`, `isolate_elements`, `create_room_elevations`; см. раздел «Декомпиляция NonicaTab PRO» |
| PilotIntelligentChat / NetIntelligentChat / EzRag | Открытые Apache-2.0 | Общий чат, MCP-расширения, RAG-сервер | Основа интерфейса, агента, настроек, подтверждений, наборов данных, MCP-клиента и базы знаний |

## Декомпиляция NonicaTab PRO 4.8.0.14

Что найдено в закрытом продукте (результаты анализа хранятся локально вне репозитория проекта):

- **Инструменты Revit (65 обработчиков)** в `Core_NonicaTabPRO_Net10.DYNrunner.ExtEventWithResponse.select_and_call_tool`: чтение контекста/вида/выделения/категорий/элементов/параметров/семейств/материалов/геометрии/предупреждений/рабочих наборов/фильтров/переопределений/листов/таблиц, запись параметров/перемещение/поворот/копирование/удаление/изоляция/выделение/переопределения/фильтры/ревизии, создание уровней/осей/видов/листов/таблиц/марок/текста/разрезов/видов помещений/экспорт PDF и CAD. В MCP-хосте дополнительно есть серверные инструменты отчётов (`show_report`, `save_report`, `get_report_spec`) и обёртки (`create_tools_invoker`, `create_tool_names_explorer`, `create_tool_arguments_explorer`).
- **`start_read_workflow`** — цепочка read-вызовов за один MCP-вызов: шаги с `tool`, `args`, `id`, `return`; ссылки `$stepN`/`$id` на результаты предыдущих шагов; подстановка наборов id (subsets); пропуск зависимых шагов при ошибке/пустом результате; компактные `Summary`/`Describe` и сокращение вывода; инструкция модели «цепляй следующие get_* в start_read_workflow». Очень сильная идея для экономии токенов и раундов.
- **Subset IDs** — результаты чтения сохраняют наборы id под отрицательными session-id (`<= -9000000`), которые можно передавать вместо длинных списков; subsets живут в памяти до закрытия Revit.
- **TOON** (`ToonWriter`/`ToonReader`) — компактный табличный текстовый формат (аналог Token-Oriented Object Notation) для удешевления ответов инструментов; используется вместе с `start_read_workflow`.
- **Документ связей** — `get_document_switched` переключает рабочий контекст на связанный документ по `RevitLinkInstance`; запись в связанный документ запрещена. Позволяет читать модель связи без ручного экспорта.
- **Графика и фильтры** — четыре инструмента чтения: переопределения элементов/категорий на виде (с учётом шаблона вида и `NonControlledTemplateParameterIds`), упорядоченные применённые фильтры (`ParameterFilterElement` и `SelectionFilterElement`), переопределения/видимость/включённость фильтров, проверка `PassesFilter` для списка элементов; `set_copy_view_filters` копирует фильтры с переопределениями между видами.
- **Виды помещений** — `create_room_elevationviews`: для помещения создаётся маркер elevations, виды North/West/South/East с именами по помещению, масштабом, проверкой точки внутри помещения (обход по границе при невыпуклом/смещённом помещении), подбором типа маркера с `MaximumViewCount == 4` и увеличением CropBox до высоты помещения.
- **Геометрия и конструкции** — `get_boundary_lines` (контуры Room/Floor/Wall, включая рёбра Solid для стен не-витражей), `get_material_layers_from_types` (слои CompoundStructure: материал, толщина, функция), `get_size_in_mb_of_families` (временное сохранение семейства через `EditFamily/SaveAs` и измерение размера `.rfa`).
- **Дополнительные свойства и параметры** — доступ к .NET-свойствам элементов через reflection (`get_all_additional_properties_from_elementid`, `get_additional_properties_for_all_elementids`, `set_additional_property_for_all_elements`), массовые сравнения параметров (`get_parameters_values_for_element_ids` с `compareOperator`/`compareValues`), запись с `SubTransaction` на элемент, повторное чтение и группировка `IdsPerValue`/`IdsValueReadOnly`/`IdsValueNotChanged` (в отличие от простого «applied», не изменившиеся значения явно перечислены).
- **UI-инструменты** — выделение элементов (`set_user_selection_in_revit`, поддержка ссылок через `Reference.CreateLinkReference`) и временная изоляция (`IsolateElementsTemporary`, сброс `DisableTemporaryViewMode`).
- **Прочее** — `create_referenceplanes`, создание легенд/чертёжных видов, отчёты с HTML-просмотрщиком (`ui/report-viewer.html`), автоматическая настройка Claude Desktop/Cursor/VS Code (`.mcp.json`, `settings.local.json`), лицензионный флаг отключения редактирующих инструментов (`message_editing_tools`).

### Что из этого внедрено в RevitIntelligentChat

Добавлены 6 инструментов, повторяющих самые полезные возможности Nonica в архитектуре NetIntelligentChat:

- `select_elements` (read) — выделение элементов в окне Revit и снятие выделения.
- `get_material_layers` (read) — слои многослойных конструкций (таблица-sN).
- `inspect_view_graphics` (read) — шаблон вида, переопределения категорий/элементов/фильтров, ordered-фильтры, проверка прохождения фильтра; в версиях 2021+ используются `GetOrderedFilters`/`GetIsFilterEnabled`, в 2020 — `GetFilters` и признак `enabled=true`.
- `copy_view_filters` (write) — копирование фильтров вида с переопределениями, видимостью и включённостью.
- `isolate_elements` (write) — временная изоляция/сброс (`TemporaryHideIsolate`).
- `create_room_elevations` (write) — внутренние elevations помещений по 4 направлениям; в отличие от Nonica не зависит от наличия типа маркера с `MaximumViewCount == 4`: для каждого направления создаётся отдельный маркер с индексом 0, повёрнутый вокруг Z (проверено на шаблоне, где единственный тип маркера имеет `MaximumViewCount == 1`).

Не переносились (пока): `start_read_workflow` и subsets (частично покрываются наборами `datasets`), TOON, переключение на связанный документ, reflection-доступ к произвольным .NET-свойствам (потенциально нестабильно и небезопасно), HTML-отчёты и `EditFamily`-измерение размеров семейств, `create_referenceplanes`.

## Пробелы, которые закрыты в нашем каталоге

Анализ показал, что популярные MCP-серверы сильны в разных областях, но часто оставляют пробелы:

1. **Геометрия и единицы** — многие отдают футы/дюймы или сырые API-значения. В RevitIntelligentChat граница инструментов в **мм**, площади в **м²**, объёмы в **м³**, углы в градусах; параметры пишутся в единицах отображения проекта.
2. **Локализация и зависимость от языка Revit** — разрешение параметров по `BuiltInParameter`, GUID общего параметра и псевдонимам; категорий — по `OST_*`, английским и локализованным именам; промпт и интерфейс на русском/английском.
3. **Массовые операции** — вместо тысяч элементов в контексте используются наборы `sN` с `set_view`/`set_transform`/`set_export`; write-инструменты принимают `set` как источник элементов.
4. **Сдача модели и оформление** — добавлены создания/дублирование листов и таблиц, анализ компоновки листов, шаблоны видов, фильтры, переопределения графики, раскраска по параметру, марки, размеры, примечания, ревизии, видовые экраны, выравнивание.
5. **Проверки качества** — `model_health`, `audit_families`, `audit_naming`, `find_duplicates`, `find_untagged`, `parameter_fill_check`, `clash_detection`, `get_quantities`, `analyze_sheet_layout`, `model_statistics`.
6. **Инженерные сети и координация** — чтение систем и соединителей, анализ сети, поиск проблем MEP, создание воздуховодов/труб/лотков, подключение, пространства; связи Revit/CAD, общие координаты, очистка импорта.
7. **Документ и файлы** — открытие/сохранение/синхронизация, экспорт PDF/DWG/DXF/IFC/gbXML/изображений (с учётом версии), очистка неиспользуемого, рабочие наборы (RFC/удаление с 2025).
8. **Безопасность и предсказуемость** — режимы NetIntelligentChat, карточки подтверждения с конкретными строками, `AlwaysConfirmed` для destructive и файловых операций, одна транзакция на вызов, сбор `warnings`, перечитывание результата, файловая политика, отсутствие исполнения произвольного кода/Python (в отличие от Horizun `execute_python` и Delures code execution).
9. **Совместимость 2020–2027** — условная компиляция и обход известных ограничений API (Room/SpatialElement, `Floor.Create`/`Ceiling.Create`, `IndependentTag`, PDF export, ParameterFilterRuleFactory, ElementId API, Newtonsoft.Json 13.0.1–13.0.3).

## Итоговый каталог

112 инструментов в 8 группах (полный список — [tools.md](tools.md)):

- `read` (29) — контекст, модель, элементы, параметры, категории, уровни, оси, виды, шаблоны, листы, таблицы, материалы, помещения/зоны/пространства, предупреждения, рабочие наборы, фазы, проект, примечания-ключи, ревизии, снимок вида, выделение элементов, слои конструкций.
- `edit` (18) — параметры, модификация, трансформации, удаление, смена типа, создание уровней/осей/стен/перекрытий/потолков/помещений/семейств/материалов/групп/соединений, назначение материала, фазы.
- `documentation` (30) — виды, дублирование, шаблоны, свойства вида, видимость, фильтры, инспекция графики, копирование фильтров, переопределения, раскраска, временная изоляция, марки, примечания, линии, области, размеры, виды помещений, ревизии, листы, видовые экраны, таблицы.
- `families` (5) — список, карточка, загрузка, типы, аудит.
- `analysis` (11) — статистика, здоровье, заполненность параметров, дубликаты, именование, ненайденные марки, количества, коллизии, геометрия, расстояния, анализ листов.
- `mep` (7) — системы, соединители, анализ сети, проблемы, создание участков, подключение, пространства.
- `links` (4) — список связей, управление связями, общие координаты, удаление CAD-импорта.
- `documents` (8) — открытие, сохранение, сохранение как, закрытие, синхронизация, экспорт, очистка, рабочие наборы.

## Источники

- Autodesk Revit Public MCP Server — Tools and Language Support: https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-RevitMcp/files/revitmcp_tools.html
- HorizunGroup/horizun-revit-mcp: https://github.com/HorizunGroup/horizun-revit-mcp (`docs/TOOLS.md`, `README.md`)
- LuDattilo/RevitCortex: https://github.com/LuDattilo/RevitCortex (`tool-schemas.txt`)
- bimproxy-mcp: https://github.com/bimproxy/bimproxy-mcp (`docs/tools.md`)
- bimwright/rvt-mcp: https://github.com/bimwright/bimwright-rvt-mcp (`docs/tools.md`)
- sharafutdinovdi/revit-model-mcp: https://github.com/sharafutdinovdi/revit-model-mcp (`docs/tools.md`, `tool-manifest.json`)
- Delures/revit-mcp: https://github.com/Delures/revit-mcp
- Demolinator/revit-mcp-server: https://github.com/Demolinator/revit-mcp-server
- mcp-servers-for-revit: https://github.com/mcp-servers-for-revit
- oakplank/RevitMCP: https://github.com/oakplank/RevitMCP
- NonicaTeam/AI-Connector-for-Revit: https://github.com/NonicaTeam/AI-Connector-for-Revit (README, `.mcpb`, публичная документация); установщик NonicaTab PRO 4.8.0.14: `https://nonica.io/pro_download_web` (редирект на `wp-content/uploads/2026/11/NonicaTab-PRO-Installer-v4.8.0.14.exe`), декомпилированные сборки хранятся локально вне репозитория проекта
- PilotOpenTools/PilotIntelligentChat, NetIntelligentChat, EzRag: https://github.com/PilotOpenTools/PilotIntelligentChat, https://github.com/mahach666/NetIntelligentChat, https://github.com/mahach666/EzRag

# Тестирование и проверки

## Автоматические тесты Core

`tests/RevitIntelligentChat.Core.Tests` (xUnit, `net10.0`), **17 тестов**, запуск:

```powershell
dotnet test tests\RevitIntelligentChat.Core.Tests\RevitIntelligentChat.Core.Tests.csproj -c Release
```

Покрыто:

- каталог инструментов: 112 уникальных имён, непустые описания и корректные JSON-схемы, принадлежность группе, наличие `query_elements`, `set_parameters`, `capture_view`, а также шести новых инструментов (`select_elements`, `get_material_layers`, `inspect_view_graphics`, `copy_view_filters`, `isolate_elements`, `create_room_elevations`) с верным признаком read/write;
- режим «Только чтение»: скрытие write-инструментов и отказ без вызова шлюза;
- карточка подтверждения → применение, отказ пользователя (`Declined`), `dryRun`, `NothingToDo`;
- `AlwaysConfirmed` инструменты подтверждаются даже в режиме «Без подтверждений»;
- отключённая группа инструментов;
- прохождение всех read-инструментов до шлюза по имени;
- публикация наборов данных (`sN`), изображения, разворачивание наборов для `set_parameters` и пакетных write-инструментов;
- проверка файловой политики (`AuthorizeReadFileAsync`/`AuthorizeWriteFileAsync`/`AuthorizeWriteFolderAsync`);
- локализация профиля и подписей ленты (`RevitUiText.ChatTitle`/`ButtonToolTip`/`ButtonDescription`, заголовок `RevitProfile.Create(language)` для `ru`/`en`).

Результат последнего запуска: **17/17 пройдено**.

## Сборка

Проверены конфигурации:

- `Release R20`, `R21`, `R22`, `R23`, `R24`, `R25`, `R26`, `R27` — успешно, 0 ошибок, 0 предупреждений C#;
- `Debug R20`, `R21`, `R22`, `R23`, `R24`, `R25`, `R27` — успешно, 0 ошибок, 0 предупреждений; сборки развёрнуты в `%APPDATA%\Autodesk\Revit\Addins\<год>`.
- Для `R27` пакет `Nice3point.Revit.Api.RevitAPI`/`RevitAPIUI` закреплён на `2027.2.0` (под установленный Revit 2027.2): после этого в журнале Revit 2027 исчезло предупреждение `Assembly version conflict ... RevitAPI 27.4.0.0 vs preloaded 27.2.0.0`, которое возникало при сборке против `2027.4.0`.

## Живой запуск в Revit 2022

Окружение: Windows, Revit 2022 build `22.0.2.392`, копия тестовой модели `test_angled_wall.rvt` в `%LOCALAPPDATA%\Temp\opencode\ric-test\`. В процессе Revit сторонняя надстройка `AnlaxDev` загружала Newtonsoft.Json 13.0.3 (идентичность сборки `13.0.0.0`), что подтвердило работу сборки против 13.0.1.

Проверено вручную и через UI Automation:

- загрузка надстройки, появление вкладки/панели «RevitIntelligentChat» и кнопки «Чат с ИИ»;
- открытие стыкуемой панели, отображение чата, запись `host-started` в `logs\chat-YYYYMMDD.log`, создание каталога `%LOCALAPPDATA%\RevitIntelligentChat`;
- временный диагностический прогон инструментов через `RevitGateway` (после проверки удалён из репозитория) на копии модели;
- финальная сборка без диагностического хука: панель чата открывается, в журнале `host-started`, файл `startup-failure.txt` не создаётся.

### Что прошло в живом прогоне

Чтение (реальные вызовы, без ошибок): `get_model_info`, `get_active_context`, `list_documents`, `list_categories`, `list_levels`, `list_grids`, `list_views`, `list_view_templates`, `list_sheets` (с `includeContent` и без), `list_schedules`, `list_materials`, `list_rooms` (room/area/space), `list_links`, `shared_coordinates`, `list_view_filters`, `list_phases`, `get_project_info`, `list_keynotes`, `list_warnings`, `list_worksets` (не workshared — корректное сообщение), `list_revisions`, `list_families`, `get_family_details`, `model_statistics`, `model_health`, `audit_families`, `audit_naming`, `analyze_sheet_layout`, `find_untagged`, `find_duplicates`, `get_quantities`, `list_mep_systems`, `find_mep_issues`, `list_schedulable_fields`, `query_elements`, `get_element`, `get_element_relations`, `get_geometry`, `get_parameters`, `parameter_fill_check`, `clash_detection`, `capture_view`, `get_room_boundaries`, `get_sheet_content`, `get_schedule_definition`, `get_schedule_data`.

Запись (реальные применения на копии модели): `create_levels`, `create_grids`, `create_walls`, `set_parameters`, `modify_parameters`, `transform_elements`, `set_element_phase`, `create_material`, `load_family` (семейство колонны, марка стены, основная надпись), `create_family_instances`, `manage_family_types` (duplicate/rename), `change_element_type`, `create_dimensions`, `create_floors`, `create_ceilings`, `create_rooms`, `create_spaces`, `tag_elements` (стены и помещения), `create_text_notes`, `create_detail_lines`, `set_view_properties`, `override_graphics`, `color_by_parameter`, `create_filled_regions`, `create_view_template`, `apply_view_template` (apply/remove), `duplicate_view`, `manage_view_visibility` (hide/show категорий), `manage_view_filters` (create/remove/delete), `create_view` (Section), `manage_revisions` (create/add_to_sheets), `create_sheets`, `update_sheets`, `place_views_on_sheet`, `align_viewports`, `duplicate_sheets`, `create_schedule`, `modify_schedule`, `duplicate_schedule`, `delete_schedule`, `manage_groups` (create/ungroup), `delete_cad_imports` (корректное «нечего удалять»), `delete_elements`, `purge_unused`, `export_document` (PNG и PDF), `manage_join` (корректная обработка отказа Revit для несоприкасающихся стен).

Ожидаемые отказы (проверены как понятные сообщения, не как скрытые сбои): `assign_material` для стен и колонн (материал задаётся слоями/семейством, параметр `MATERIAL_ID_PARAM` только для чтения), `get_mep_connectors` без `elementIds`.

### Дефекты, найденные и исправленные в ходе живого прогона

- **Newtonsoft.Json 13.0.4 vs 13.0.1–13.0.3**: `MissingMethodException` на `JToken.ToString(Formatting)` из-за предзагруженной 13.0.3. Переход на компиляцию против 13.0.1 и совместимое расширение `NewtonsoftCompat.cs`.
- `list_views`: `InvalidOperationException` у видов без дисциплины — доступ к `Discipline`/`Scale`/`DetailLevel` обёрнут в безопасные методы.
- `list_rooms`, `get_model_info`: `OfClass(typeof(Room))` бросает исключение — переход на `OfClass(typeof(SpatialElement))` + LINQ и `OfCategory(OST_Rooms)`.
- `tag_elements`: `OfClass(typeof(RoomTagType))` бросал исключение и откатывал транзакцию; помещение маркируется через `NewRoomTag`, тип меняется `ChangeTypeId`. Сбор марок на виде переведён на `SpatialElementTag`.
- `create_material`: `JValue(null)` приводился к `int` — nullable-поля добавляются в payload только при наличии значения, в применении проверяется `JTokenType.Null`.
- `create_dimensions`: выбиралась грань с нормалью, параллельной плоскости плана, из-за чего ссылки становились недействительными при регенерации; теперь выбираются длинные вертикальные грани через `Options.View`, а размерная линия смещается перпендикулярно направлению между элементами. После исправления `set_view_properties` (смена масштаба/детализации/обрезки) проходит при наличии размера.
- `purge_unused`: пакетный `doc.Delete` падал на одном неудаляемом типе; удаление выполняется по одному с `problems` и `deletedIds`.
- `create_walls`: тип по умолчанию выбирался по алфавиту и оказывался витражом; теперь по умолчанию берётся `WallKind.Basic`.
- `place_views_on_sheet`: разные вызовы ставили виды в одну и ту же ячейку; стартовый слот учитывает уже размещённые видовые экраны.
- `duplicate_sheets` / `create_sheets`: конфликт номера листа с автонумерацией Revit и копирование встроенных параметров листа (`SHEET_NUMBER` и др.) из основной надписи; встроенные параметры не копируются, одинаковый номер не присваивается повторно, внутренние таблицы (ревизии/ключевые примечания) не переносятся.
- `change_element_type`: `Element.ChangeTypeId` возвращает `InvalidElementId` и при успехе, и при отказе; результат проверяется перечитыванием типа; целевой тип семейства активируется.
- `get_element_relations`: `GetDependentElements` включал сам элемент — исключён.

### Живой прогон инструментов по итогам декомпиляции NonicaTab PRO

На копии `test_angled_wall.rvt` (Revit 2022) через временный диагностический запуск (удалён из репозитория после проверки) выполнены:

- `get_material_layers` — строка слоя стены (тип 1850, слой 0, `Structure`, толщина 200 мм);
- `select_elements` — выделены 2 элемента, затем выделение снято (`cleared=true`), состояние подтверждено через `get_active_context`;
- `inspect_view_graphics` — переопределения категории `Walls` и элементов, списки фильтров и их переопределений (ветка `filterTest`/`PassesFilter` в живом прогоне не запрашивалась);
- `copy_view_filters` — фильтр с переопределением (`#22AA88`, прозрачность 25, halftone) скопирован в продублированный вид (`added=1`), наличие проверено через `inspect_view_graphics`;
- `isolate_elements` — временная изоляция и сброс;
- `create_room_elevations` — созданы 4 вида-разреза помещения `North`, `West`, `South`, `East` с именами по помещению (после исправления: в исходном шаблоне единственный тип маркера elevations имеет `MaximumViewCount == 1`, поэтому индексы 1–3 отклонялись; теперь для каждого направления создаётся отдельный маркер с индексом 0, повёрнутый вокруг Z, и его `CreateElevation` вызывается с индексом 0).

### Сквозной чат через OpenCode Go

Провайдер `OpenCode Go` (`https://opencode.ai/zen/go/v1`), ключ хранится в `%LOCALAPPDATA%\RevitIntelligentChat\settings.json` в формате `protected:<DPAPI>`; модель — только `deepseek-v4.1-flash` (`DeepSeek V4.1 Flash 1214`), в `Models` и `LastModel`/`ModelId` указана одна эта модель.

В Revit 2022 на копии `test_angled_wall.rvt` через UI Automation открыт чат, отправлен запрос «Кратко: что за модель открыта? Вызови инструмент get_model_info и назови имя файла и версию Revit.». По журналу `logs\chat-YYYYMMDD.log`: раунд 1 — `model-request` с `deepseek-v4.1-flash`, `toolCalls=1`, `finish=tool_calls`; затем `tool-call get_model_info` (`error=false`); раунд 2 — `model-request` с `answerChars=277`, `finish=stop`. Модель вызвала инструмент и вернула ответ.

### Живой запуск на других версиях Revit

Той же моделью и через тот же сквозной чат проверены установленные версии (Debug-сборки развёрнуты в `%APPDATA%\Autodesk\Revit\Addins\<год>`):

| Revit | Сборка | Модель | Результат |
|---|---|---|---|
| 2020 | 20.2.1.1 (`net48`) | `Test_2020.rvt` | чат открыт, `get_model_info` (`error=false`), ответ `answerChars=399` |
| 2021 | 21.1.21.45 (`net48`) | `Test_2020.rvt` | чат открыт, `get_model_info` (`error=false`), ответ `answerChars=326` |
| 2022 | 22.0.2.392 (`net48`) | `test_angled_wall.rvt` | два прогона, ответы `answerChars=277` и `352` |
| 2023 | 23.1.10.4 (`net48`) | `test_angled_wall.rvt` | чат открыт, `get_model_info` (`error=false`), ответ `answerChars=376` |
| 2024 | 24.1.10.25 (`net48`) | `test_angled_wall.rvt` | чат открыт, `get_model_info` (`error=false`), ответ `answerChars=322` |
| 2027 | 27.2.0.39 (`net10.0-windows`) | `test_angled_wall.rvt` | чат открыт; `get_model_info` (`error=false`, `answerChars=328`); затем в том же чате агент вызвал `get_active_context`, `list_levels`, `list_views`, `inspect_view_graphics`, `query_elements` — все `error=false`, ответ `answerChars=1174` |

Особенности окружения:
- **Revit 2025** (`25.1.0.44`) установлен, но падает при запуске на этой машине (`ExceptionCode=0xe06d7363` после `loadAllDB`, журнал `journal.0720.txt`) даже с полностью очищенной папкой пользовательских надстроек, без `RevitIntelligentChat` — это проблема базовой установки, не надстройки; живой прогон на 2025 не выполнен.
- **Revit 2026** не установлен: `C:\Program Files\Autodesk\Revit 2026` и записи в реестре отсутствуют (есть только оставшаяся папка `%APPDATA%\Autodesk\Revit\Addins\2026` от других надстроек). Сборка `Release R26` компилируется, но живой запуск на 2026 невозможен. Цель `net8.0-windows` (R25/R26) на этой машине живьём не проверена из-за падения 2025.
- На Revit 2027 панель ленты видна (скриншот), но UI Automation не раскрывает дочерние кнопки `RibbonPanel`, поэтому в тестовом скрипте кнопка «Чат с ИИ» нажималась по координатам панели после активации окна.

### Тема и язык по умолчанию (как в Revit)

- **Revit 2027** (27.2.0.39), запуск `/language ENU`, настройки `Language=auto`, `Theme=auto`: в журнале `language {setting:"auto", host:"en-US", system:"en-US", used:"en"}`, `host-theme {dark:true}`; заголовок стыкуемой панели — `Chat with AI`; интерфейс чата тёмный и англоязычный (снимок панели: «Reasoning»).
- **Revit 2022** (22.0.2.392), запуск `/language RUS`, настройки `auto`: `language {setting:"auto", host:"ru-RU", system:"ru-RU", used:"ru"}`, `host-theme {dark:false}`; кнопка ленты — «Чат с ИИ» (UI Automation), интерфейс чата светлый (снимок панели), хотя тема Windows тёмная (`AppsUseLightTheme=0`) — тема следует Revit, а не Windows.
- **Revit 2022**, запуск `/language ENU`, сохранённый `Language=ru`: после открытия чата кнопка ленты стала «Чат с ИИ» (`RevitChatHost.ApplyLanguage` после сборки хоста и `Loc.Changed`); заголовок стыкуемой панели остаётся зарегистрированным при старте (`Chat with AI`), поскольку Revit не позволяет переименовать уже зарегистрированную панель.
- В журнал добавлена строка `host-theme` (`{dark: true|false}`) — результат `RevitTheme.PrefersDark()`.

## Что не проверялось

- Подключение живого EzRag и работа `get_rules` в Revit (проверено по документации NetIntelligentChat; сервер EzRag не запускался).
- Живой запуск на Revit 2025 (падает при запуске без надстроек) и Revit 2026 (не установлен); цель `net8.0-windows` проверена только компиляцией.
- Работа с workshared-моделями (`sync_with_central`, `manage_worksets`), связями (`manage_links`), MEP-созданием (`create_mep_runs`, `connect_mep_elements`), несущими элементами (`create_structural_members`), операциями с документом (`open_document`, `save_document`, `save_document_as`, `close_document`) и успешным сценарием `assign_material`/`manage_join`.
- Отдельные ветки: `manage_revisions` remove_from_sheets, `manage_family_types` delete, `manage_view_filters` apply, `manage_view_visibility` по элементам/рабочим наборам/фильтрам, другие виды `create_view`, `create_floors` с отверстиями, `manage_join` для пересекающихся элементов.
- Закрытые продукты: NonicaTab PRO 4.8.0.14 скачан и декомпилирован (см. [mcp-research.md](mcp-research.md)); Horizun Pro 6.0.6/6.0.7 и Autodesk Revit Public MCP Server не получены — установщик Horizun Suite требует платный аккаунт (`/api/suite/installer` → 401), Autodesk MCP — аддон из Autodesk Account (в системе не установлен). Публичный Horizun Community 6.0.0 (Inno Setup 6.7) скачан, но не распакован: innoextract 1.9 поддерживает Inno Setup до 6.0.5, а исходники Community открыты и не содержат Pro-инструментов.

using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> DocumentationEntries()
        {
            const string g = RevitToolGroups.Documentation;

            yield return GatewayWrite(g, "create_view",
                "Создать виды в одном вызове: kind=FloorPlan или CeilingPlan (нужен level); kind=ThreeD (изометрия); kind=Section (bboxMin и bboxMax в мм — объём, который попадает в разрез, и direction — куда смотрит вид: north/south/east/west, по умолчанию south); kind=Elevation (point — точка марки на плане в мм и direction — сторона света); kind=DraftingView. Необязательные name, scale (1:N), detailLevel, templateName/templateId. Возвращает id созданных видов.",
                ToolArgs.Schema(new JObject
                {
                    ["views"] = Array(Object(new[]
                    {
                        P("kind", Enum("Тип вида", "FloorPlan", "CeilingPlan", "Section", "Elevation", "ThreeD", "DraftingView")),
                        P("name", Str("Имя вида")),
                        P("level", Str("Имя или id уровня (FloorPlan, CeilingPlan)")),
                        P("bboxMin", Point("Минимальная точка области разреза, мм (Section)")),
                        P("bboxMax", Point("Максимальная точка области разреза, мм (Section)")),
                        P("point", Point("Точка марки Elevation на плане, мм")),
                        P("direction", Enum("Направление взгляда или сторона света", "north", "south", "east", "west")),
                        P("scale", Int("Масштаб 1:N, например 100")),
                        P("detailLevel", Enum("Уровень детализации", "Coarse", "Medium", "Fine")),
                        P("templateName", Str("Имя шаблона вида")),
                        P("templateId", Int("ElementId шаблона вида")),
                    }, "kind"), "Создаваемые виды"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "views"));

            yield return GatewayWrite(g, "duplicate_view",
                "Дублировать виды (viewIds): option=duplicate (без детализации), dependent (зависимый вид), withDetailing (с детализацией, по умолчанию). Для одного вида можно задать name, для нескольких — prefix и/или suffix к имени. Возвращает id новых видов.",
                ToolArgs.Schema(new JObject
                {
                    ["viewIds"] = Ids("ElementId дублируемых видов"),
                    ["option"] = Enum("Способ дублирования", "duplicate", "dependent", "withDetailing"),
                    ["name"] = Str("Имя нового вида (для одного вида)"),
                    ["prefix"] = Str("Префикс имени новых видов"),
                    ["suffix"] = Str("Суффикс имени новых видов"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "viewIds"));

            yield return GatewayWrite(g, "apply_view_template",
                "Применить шаблон вида (templateId или templateName) к видам viewIds; action=remove снимает шаблон с видов (templateId не нужен).",
                ToolArgs.Schema(new JObject
                {
                    ["viewIds"] = Ids("ElementId видов"),
                    ["action"] = Enum("Операция", "apply", "remove"),
                    ["templateId"] = Int("ElementId шаблона вида"),
                    ["templateName"] = Str("Имя шаблона вида"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "viewIds"));

            yield return GatewayWrite(g, "create_view_template",
                "Создать шаблон вида templateName из существующего вида sourceViewId (копируются настройки вида). Возвращает id шаблона.",
                ToolArgs.Schema(new JObject
                {
                    ["sourceViewId"] = Int("ElementId вида-образца"),
                    ["templateName"] = Str("Имя нового шаблона"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "sourceViewId", "templateName"));

            yield return GatewayWrite(g, "set_view_properties",
                "Изменить свойства вида (viewId; по умолчанию активный вид): name, scale (1:N), detailLevel, discipline, phase (имя или id фазы), cropActive, cropVisible, annotationCropActive, annotationCropVisible, sectionBoxMin/sectionBoxMax (для 3D-вида, мм). Меняются только указанные свойства.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["name"] = Str("Новое имя вида"),
                    ["scale"] = Int("Масштаб 1:N"),
                    ["detailLevel"] = Enum("Уровень детализации", "Coarse", "Medium", "Fine"),
                    ["discipline"] = Enum("Дисциплина", "Architectural", "Structural", "Mechanical", "Electrical", "Plumbing", "Coordination"),
                    ["phase"] = Str("Имя или id фазы"),
                    ["cropActive"] = Bool("Область обрезки включена"),
                    ["cropVisible"] = Bool("Показывать область обрезки"),
                    ["annotationCropActive"] = Bool("Обрезка аннотаций включена"),
                    ["annotationCropVisible"] = Bool("Показывать обрезку аннотаций"),
                    ["sectionBoxMin"] = Point("Минимум секущего бокса 3D-вида, мм"),
                    ["sectionBoxMax"] = Point("Максимум секущего бокса 3D-вида, мм"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "manage_view_visibility",
                "Постоянно скрыть или показать на виде (viewId; по умолчанию активный): категории (hideCategories/showCategories), элементы (hideElements/showElements), рабочие наборы (hideWorksets/showWorksets), фильтры вида (addFilters/removeFilters — имена фильтров). Указанные списки применяются одной транзакцией.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["hideCategories"] = Strs("Категории: OST_..., английские или локализованные имена"),
                    ["showCategories"] = Strs("Категории"),
                    ["hideElements"] = Ids("ElementId элементов"),
                    ["showElements"] = Ids("ElementId элементов"),
                    ["hideWorksets"] = Strs("Имена рабочих наборов"),
                    ["showWorksets"] = Strs("Имена рабочих наборов"),
                    ["addFilters"] = Strs("Имена фильтров вида"),
                    ["removeFilters"] = Strs("Имена фильтров вида"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return ReadTool(g, "list_view_filters",
                "Фильтры вида: все фильтры проекта (если viewId не задан) или применённые к виду viewId: id, имя, категории, применён ли к виду, переопределения (цвет, прозрачность, видимость). Возвращает набор sN.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; без него — все фильтры проекта"),
                }),
                (args, ct) => ReadFromGateway("list_view_filters", args, ct));

            yield return ReadTool(g, "inspect_view_graphics",
                "Графика вида (активного или viewId/viewName): шаблон, разрешены ли переопределения; переопределения категорий (categories), элементов (elementIds) и фильтров вида (порядок, тип, категории/элементы, видимость, включённость, цвета и штриховки). Если заданы filterId и elementIds — проверяет, какие элементы проходят фильтр (filterTest).",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["viewName"] = Str("Имя вида или его часть"),
                    ["categories"] = Strs("Категории для проверки переопределений категорий"),
                    ["elementIds"] = Ids("ElementId элементов для проверки переопределений и фильтра"),
                    ["filterId"] = Int("ElementId фильтра для проверки elementIds"),
                }),
                (args, ct) => ReadFromGateway("inspect_view_graphics", args, ct));

            yield return GatewayWrite(g, "manage_view_filters",
                "Фильтры вида: action=create — создать фильтр name для категорий categories с правилами rules [{parameter, op, value}] и, если задан viewId, применить к виду; action=apply — применить фильтр filterId/filterName к виду viewId; action=remove — убрать фильтр с вида; action=delete — удалить фильтр из проекта. Необязательное override: {color:#RRGGBB, transparency:0-100, visible:true/false, halftone:true/false} — переопределения графики фильтра на виде (для create/apply).",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Операция", "create", "apply", "remove", "delete"),
                    ["name"] = Str("Имя фильтра (create)"),
                    ["categories"] = Strs("Категории фильтра"),
                    ["rules"] = Array(Object(new[]
                    {
                        P("parameter", Str("Имя параметра, BuiltInParameter или GUID")),
                        P("op", Enum("Условие", "equals", "not_equals", "contains", "not_contains", "starts_with", "ends_with", "gt", "gte", "lt", "lte", "has_value", "no_value")),
                        P("value", Str("Значение")),
                    }, "parameter", "op"), "Правила фильтра"),
                    ["filterId"] = Int("ElementId фильтра (apply, remove, delete)"),
                    ["filterName"] = Str("Имя фильтра (apply, remove, delete)"),
                    ["viewId"] = Int("ElementId вида"),
                    ["override"] = Obj("Переопределения графики: {color, transparency, visible, halftone}"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action"));

            yield return GatewayWrite(g, "override_graphics",
                "Переопределить графику элементов или категорий на виде (viewId; по умолчанию активный): color («#RRGGBB»), transparency (0–100), halftone (true/false). Укажи elementIds (или set) и/или categories.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["categories"] = Strs("Категории"),
                    ["color"] = Str("Цвет в виде #RRGGBB"),
                    ["transparency"] = Int("Прозрачность 0–100"),
                    ["halftone"] = Bool("Блёклый (полутон)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "copy_view_filters",
                "Скопировать фильтры вида-источника (sourceViewId/sourceViewName) на другие виды targetViewIds с их переопределениями графики, видимостью и включённостью. filterIds — какие фильтры копировать (по умолчанию все применённые к источнику).",
                ToolArgs.Schema(new JObject
                {
                    ["sourceViewId"] = Int("ElementId вида-источника"),
                    ["sourceViewName"] = Str("Имя вида-источника"),
                    ["targetViewIds"] = Ids("ElementId видов-назначений"),
                    ["filterIds"] = Ids("ElementId фильтров; пусто — все фильтры источника"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "targetViewIds"));

            yield return GatewayWrite(g, "isolate_elements",
                "Временно изолировать элементы на виде (Temporary Hide/Isolate, состояние не сохраняется в модель): elementIds или clear=true для сброса изоляции. viewId — вид (по умолчанию активный).",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["viewName"] = Str("Имя вида"),
                    ["elementIds"] = Ids("ElementId элементов (или set)"),
                    ["clear"] = Bool("Сбросить временную изоляцию/скрытие на виде"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "color_by_parameter",
                "Раскрасить элементы категорий categories на виде (viewId; по умолчанию активный) по значениям параметра parameter: каждому значению — свой цвет из palette (список #RRGGBB) или автоматическая палитра. Возвращает соответствие значение → цвет. Элементы без значения не меняются.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["categories"] = Strs("Категории"),
                    ["parameter"] = Str("Имя параметра, BuiltInParameter или GUID"),
                    ["palette"] = Strs("Цвета #RRGGBB по порядку"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "categories", "parameter"));

            yield return GatewayWrite(g, "tag_elements",
                "Поставить марки элементов на виде (viewId; по умолчанию активный). Можно указать elementIds (или set) или categories — тогда маркируются все подходящие элементы вида. onlyUntagged=true (по умолчанию) пропускает уже маркированные. tagTypeName/tagTypeId — тип марки; если не задан, берётся первый подходящий тип марки категории. Возвращает число марок и пропущенные элементы.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["categories"] = Strs("Категории для маркировки всех элементов вида"),
                    ["tagTypeName"] = Str("Имя типа марки"),
                    ["tagTypeId"] = Int("ElementId типа марки"),
                    ["onlyUntagged"] = Bool("Не ставить марки на уже маркированные (по умолчанию true)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "create_text_notes",
                "Создать текстовые примечания: viewId (optional), text, point (мм в координатах вида), textTypeName (необязательно). Возвращает id примечаний. Для примечаний на листе укажи viewId листа и точку в его координатах.",
                ToolArgs.Schema(new JObject
                {
                    ["notes"] = Array(Object(new[]
                    {
                        P("viewId", Int("ElementId вида; по умолчанию активный")),
                        P("text", Str("Текст примечания")),
                        P("point", Point("Точка вставки, мм")),
                        P("textTypeName", Str("Имя типа текста")),
                    }, "text", "point"), "Примечания"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "notes"));

            yield return GatewayWrite(g, "create_detail_lines",
                "Создать линии детализации на виде: points — 2 и более точек в мм (отрезок или ломаная), lineStyleName — имя стиля линий (необязательно), closed=true замкнёт ломаную. Возвращает id созданных линий.",
                ToolArgs.Schema(new JObject
                {
                    ["lines"] = Array(Object(new[]
                    {
                        P("viewId", Int("ElementId вида; по умолчанию активный")),
                        P("points", Points("Точки ломаной в мм (2+)")),
                        P("lineStyleName", Str("Имя стиля линий")),
                        P("closed", Bool("Замкнуть контур")),
                    }, "points"), "Линии"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "lines"));

            yield return GatewayWrite(g, "create_filled_regions",
                "Создать залитые области на виде: points — замкнутый контур в мм, filledRegionTypeName — имя типа залитой области (по умолчанию первый доступный), masking=true — маскирующая область. Возвращает id областей.",
                ToolArgs.Schema(new JObject
                {
                    ["regions"] = Array(Object(new[]
                    {
                        P("viewId", Int("ElementId вида; по умолчанию активный")),
                        P("points", Points("Замкнутый контур в мм")),
                        P("filledRegionTypeName", Str("Имя типа залитой области")),
                        P("masking", Bool("Маскирующая область")),
                    }, "points"), "Области"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "regions"));

            yield return GatewayWrite(g, "create_dimensions",
                "Создать линейные размеры между элементами на виде (viewId; по умолчанию активный): elementIds — 2 и более элемента, linePoint — точка, через которую проходит размерная линия (мм; по умолчанию со смещением от середины), dimensionTypeName — тип размера (необязательно). Для нескольких размеров передай массив dimensions. Возвращает id размеров и предупреждения.",
                ToolArgs.Schema(new JObject
                {
                    ["dimensions"] = Array(Object(new[]
                    {
                        P("viewId", Int("ElementId вида; по умолчанию активный")),
                        P("elementIds", Ids("ElementId элементов для размера (2+)")),
                        P("linePoint", Point("Точка на размерной линии, мм")),
                        P("dimensionTypeName", Str("Имя типа размера")),
                    }, "elementIds"), "Размеры"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "dimensions"));

            yield return GatewayWrite(g, "create_room_elevations",
                "Создать виды-разрезы (внутренние elevations) помещений: для каждого помещения маркер elevations в плане этажа и виды North/West/South/East (includeNorth/includeWest/includeSouth/includeEast, по умолчанию все). roomIds — конкретные помещения (иначе все размещённые помещения уровня level или активного/указанного плана viewId с масштабом scale, по умолчанию 50). Возвращает id и имена созданных видов.",
                ToolArgs.Schema(new JObject
                {
                    ["roomIds"] = Ids("ElementId помещений (из list_rooms)"),
                    ["level"] = Str("Имя или id уровня для отбора помещений"),
                    ["viewId"] = Int("ElementId плана этажа (ViewPlan), где ставить маркер"),
                    ["viewName"] = Str("Имя плана этажа"),
                    ["scale"] = Int("Масштаб вида 1:N (по умолчанию 50)"),
                    ["includeNorth"] = Bool("Создать вид North"),
                    ["includeWest"] = Bool("Создать вид West"),
                    ["includeSouth"] = Bool("Создать вид South"),
                    ["includeEast"] = Bool("Создать вид East"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "manage_revisions",
                "Ревизии и листы: action=create — создать ревизию (description, issuedBy, issuedTo, date «ГГГГ-ММ-ДД»); action=add_to_sheets — добавить ревизию revisionId на листы sheetIds; action=remove_from_sheets — убрать ревизию с листов (revisionId, sheetIds). Возвращает id ревизии и итог.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Операция", "create", "add_to_sheets", "remove_from_sheets"),
                    ["description"] = Str("Описание ревизии"),
                    ["issuedBy"] = Str("Кто выпустил"),
                    ["issuedTo"] = Str("Кому"),
                    ["date"] = Str("Дата ревизии, ГГГГ-ММ-ДД"),
                    ["revisionId"] = Int("ElementId ревизии"),
                    ["sheetIds"] = Ids("ElementId листов"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action"));

            yield return GatewayWrite(g, "create_sheets",
                "Создать листы: number (уникальный номер), name, titleBlockName или titleBlockTypeId — тип основной надписи (если не указан — первая доступная). Возвращает id листов.",
                ToolArgs.Schema(new JObject
                {
                    ["sheets"] = Array(Object(new[]
                    {
                        P("number", Str("Номер листа")),
                        P("name", Str("Имя листа")),
                        P("titleBlockName", Str("Имя типа основной надписи или «Семейство: Тип»")),
                        P("titleBlockTypeId", Int("ElementId типа основной надписи")),
                    }, "number", "name"), "Создаваемые листы"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "sheets"));

            yield return GatewayWrite(g, "update_sheets",
                "Изменить номер и/или имя листов: sheets — массив {sheetId, number?, name?}.",
                ToolArgs.Schema(new JObject
                {
                    ["sheets"] = Array(Object(new[]
                    {
                        P("sheetId", Int("ElementId листа")),
                        P("number", Str("Новый номер")),
                        P("name", Str("Новое имя")),
                    }, "sheetId"), "Изменяемые листы"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "sheets"));

            yield return GatewayWrite(g, "duplicate_sheets",
                "Дублировать листы sheetIds: copies копий каждого листа, duplicateViews — дублировать размещённые виды вместе с детализацией (иначе виды ставятся на новый лист повторно), numberPrefix/numberSuffix — добавить к номеру листа (по умолчанию «-1», «-2» для нескольких копий), viewNameSuffix — суффикс имён новых видов. Возвращает id новых листов и их видов.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetIds"] = Ids("ElementId листов"),
                    ["copies"] = Int("Сколько копий каждого листа (по умолчанию 1)"),
                    ["duplicateViews"] = Bool("Дублировать размещённые виды (по умолчанию true)"),
                    ["numberPrefix"] = Str("Префикс номера новых листов"),
                    ["numberSuffix"] = Str("Суффикс номера новых листов"),
                    ["viewNameSuffix"] = Str("Суффикс имени новых видов"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "sheetIds"));

            yield return GatewayWrite(g, "place_views_on_sheet",
                "Разместить виды на листах: placements — массив {sheetId, viewId, point?}. point — центр видового экрана в мм от левого нижнего угла листа; если не указан, инструмент сам находит свободное место в сетке на листе. Возвращает id видовых экранов.",
                ToolArgs.Schema(new JObject
                {
                    ["placements"] = Array(Object(new[]
                    {
                        P("sheetId", Int("ElementId листа")),
                        P("viewId", Int("ElementId вида")),
                        P("point", Point("Центр видового экрана на листе, мм от левого нижнего угла (z не нужен)")),
                    }, "sheetId", "viewId"), "Размещения видов"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "placements"));

            yield return GatewayWrite(g, "align_viewports",
                "Выровнять видовые экраны на листе sheetId по исходному sourceViewportId: align=left|right|top|bottom|centerHorizontal|centerVertical|center — выравнивание targetViewportIds по соответствующей координате или центру исходного.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetId"] = Int("ElementId листа"),
                    ["sourceViewportId"] = Int("ElementId исходного видового экрана"),
                    ["targetViewportIds"] = Ids("ElementId выравниваемых видовых экранов"),
                    ["align"] = Enum("Как выровнять", "left", "right", "top", "bottom", "centerHorizontal", "centerVertical", "center"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "sheetId", "sourceViewportId", "targetViewportIds", "align"));

            yield return ReadTool(g, "list_schedulable_fields",
                "Поля, доступные для таблицы категории category (для create_schedule): имя поля, тип поля, единицы. Возвращает набор sN. Сначала вызови этот инструмент, затем create_schedule с нужными именами полей.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Категория: OST_Doors, Doors, «Двери» и т. п."),
                }, "category"),
                (args, ct) => ReadFromGateway("list_schedulable_fields", args, ct));

            yield return GatewayWrite(g, "create_schedule",
                "Создать таблицу (спецификацию): name, category, scheduleType=regular|materialTakeoff, fields — имена полей из list_schedulable_fields, filters — [{field, op, value}], sort — [{field, descending, group, header, footer}]. Возвращает id таблицы.",
                ToolArgs.Schema(new JObject
                {
                    ["name"] = Str("Имя таблицы"),
                    ["category"] = Str("Категория: OST_Doors, Doors, «Двери» и т. п."),
                    ["scheduleType"] = Enum("Тип таблицы", "regular", "materialTakeoff"),
                    ["fields"] = Strs("Имена полей из list_schedulable_fields"),
                    ["filters"] = Array(Object(new[]
                    {
                        P("field", Str("Имя поля")),
                        P("op", Enum("Условие", "equals", "not_equals", "contains", "not_contains", "gt", "gte", "lt", "lte", "has_value", "no_value")),
                        P("value", Str("Значение")),
                    }, "field", "op"), "Фильтры таблицы"),
                    ["sort"] = Array(Object(new[]
                    {
                        P("field", Str("Имя поля")),
                        P("descending", Bool("По убыванию")),
                        P("group", Bool("Группировать по полю")),
                        P("header", Str("Заголовок группы")),
                        P("footer", Str("Подвал группы")),
                    }, "field"), "Сортировка и группировка"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "name", "category"));

            yield return GatewayWrite(g, "modify_schedule",
                "Изменить таблицу (scheduleId или scheduleName): добавить поля addFields, фильтры addFilters [{field, op, value}], сортировку/группировку addSort [{field, descending, group, header, footer}], очистить фильтры clearFilters=true и/или сортировку clearSort=true.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("ElementId таблицы"),
                    ["scheduleName"] = Str("Имя таблицы или его часть"),
                    ["addFields"] = Strs("Имена добавляемых полей"),
                    ["addFilters"] = Array(Object(new[]
                    {
                        P("field", Str("Имя поля")),
                        P("op", Enum("Условие", "equals", "not_equals", "contains", "not_contains", "gt", "gte", "lt", "lte", "has_value", "no_value")),
                        P("value", Str("Значение")),
                    }, "field", "op"), "Добавляемые фильтры"),
                    ["addSort"] = Array(Object(new[]
                    {
                        P("field", Str("Имя поля")),
                        P("descending", Bool("По убыванию")),
                        P("group", Bool("Группировать")),
                        P("header", Str("Заголовок группы")),
                        P("footer", Str("Подвал группы")),
                    }, "field"), "Добавляемая сортировка"),
                    ["clearFilters"] = Bool("Очистить все фильтры"),
                    ["clearSort"] = Bool("Очистить сортировку и группировку"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "duplicate_schedule",
                "Дублировать таблицу (scheduleId или scheduleName) под новым именем newName. Возвращает id новой таблицы.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("ElementId таблицы"),
                    ["scheduleName"] = Str("Имя таблицы или его часть"),
                    ["newName"] = Str("Имя новой таблицы"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "newName"));

            yield return GatewayWrite(g, "delete_schedule",
                "Удалить таблицу (scheduleId или scheduleName). Всегда подтверждается карточкой; dryRun показывает, что будет удалено.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("ElementId таблицы"),
                    ["scheduleName"] = Str("Имя таблицы или его часть"),
                    ["dryRun"] = Bool("Показать, что будет удалено, без изменения модели"),
                }));
        }
    }
}

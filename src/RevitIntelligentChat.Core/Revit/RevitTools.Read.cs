using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> ReadEntries()
        {
            const string g = RevitToolGroups.Read;

            yield return GatewayRead(g, "get_model_info",
                "Сведения об активном документе Revit: имя и путь файла, версия Revit, единицы проекта, активный вид, фазы, точки проекта, счётчики элементов, видов, листов и семейств. Начни знакомство с моделью с этого инструмента и get_active_context.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_active_context",
                "Что сейчас открыто и выбрано у пользователя: активный документ и вид (id, имя, тип, масштаб, уровень, шаблон), выбранные элементы (id, категория, имя), открытые документы, текущий рабочий набор, пользователь. Слова «выбранное», «этот вид», «это» относятся к этому ответу.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_documents",
                "Открытые в Revit документы: id, имя, путь, активный ли, семейный или проект, есть ли несохранённые изменения.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "query_elements",
                "Найти элементы модели по категориям, семейству, типу, уровню, виду, рабочему набору, фазе, значениям параметров и габариту в мм. Возвращает набор sN (первые 25 строк в ответе, остальное — через set_view, set_transform, set_export). Не перебирай элементы по одному и не печатай строки набора в разговор. Категории: BuiltInCategory (OST_Walls), английское или локализованное имя. Фильтры параметров (filters): объект {параметр: значение} или массив {parameter, op, value}, где op: equals, not_equals, contains, not_contains, starts_with, ends_with, gt, gte, lt, lte, has_value, no_value; имя параметра — имя, BuiltInParameter или GUID общего параметра.",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Категории: OST_Walls, Doors, «Стены» и т. п."),
                    ["family"] = Str("Имя семейства или его часть"),
                    ["type"] = Str("Имя типа или его часть"),
                    ["level"] = Str("Имя или id уровня"),
                    ["view"] = Str("Имя или id вида: только элементы, видимые на этом виде"),
                    ["workset"] = Str("Имя или id рабочего набора"),
                    ["phase"] = Str("Имя или id фазы"),
                    ["filters"] = Obj("Фильтры по параметрам: {параметр: значение} или массив условий {parameter, op, value}"),
                    ["bboxMin"] = Point("Нижний угол области поиска по габариту"),
                    ["bboxMax"] = Point("Верхний угол области поиска по габариту"),
                    ["includeTypes"] = Bool("Включать типы элементов (ElementType); по умолчанию false"),
                    ["fields"] = Strs("Колонки таблицы: id, uniqueId, category, family, type, typeId, level, name, workset, phase. По умолчанию id, category, family, type, name, level"),
                    ["sort"] = Str("Колонка сортировки (из fields)"),
                    ["descending"] = Bool("Сортировать по убыванию"),
                    ["limit"] = Int("Сколько строк максимум собрать в набор (по умолчанию 5000, до 20000)"),
                }));

            yield return GatewayRead(g, "get_element",
                "Подробная карточка элемента или нескольких элементов (до 50): категория, семейство, тип, уровень, хост, помещение, рабочий набор, фаза, закреплён, параметры экземпляра и типа (имя, BuiltInParameter, GUID общего параметра, значение, единицы, только чтение), габарит в мм, расположение, материалы и связи. Укажи id, uniqueId или список ids.",
                ToolArgs.Schema(new JObject
                {
                    ["id"] = Int("ElementId элемента"),
                    ["uniqueId"] = Str("Уникальный GUID элемента (UniqueId)"),
                    ["ids"] = Ids("Несколько ElementId (до 50)"),
                    ["uniqueIds"] = Strs("Несколько UniqueId (до 50)"),
                    ["include"] = Strs("Что включить: parameters, typeParameters, geometry, relations, materials. По умолчанию всё"),
                }));

            yield return GatewayRead(g, "get_parameters",
                "Определения параметров для категории или для элемента/типа: имя, BuiltInParameter, GUID общего параметра, группа, тип данных, области (экземпляр/тип), только чтение. Помогает узнать точное имя параметра для query_elements и set_parameters, не зависит от языка интерфейса Revit.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Категория: OST_Doors, Doors, «Двери» и т. п."),
                    ["elementId"] = Int("ElementId элемента или типа"),
                }));

            yield return GatewayRead(g, "list_categories",
                "Категории модели: BuiltInCategory, локализованное имя, число экземпляров и типов. Возвращает набор sN. Удобно для выбора категорий в query_elements.",
                ToolArgs.Schema(new JObject
                {
                    ["includeEmpty"] = Bool("Показывать категории без элементов (по умолчанию false)"),
                }));

            yield return GatewayRead(g, "list_levels",
                "Уровни проекта: id, имя, отметка в мм, является ли этажом, id планов этажей, число экземпляров на уровне. Возвращает набор sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_grids",
                "Оси проекта: id, имя, координаты концов в мм, длина в мм, криволинейная ли ось. Возвращает набор sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_views",
                "Виды проекта: id, имя, тип вида, уровень, масштаб (1:N), шаблон вида, детализация, дисциплина, фаза, активный ли вид, лист (если размещён). Возвращает набор sN. Фильтруй по типу и имени, чтобы не тянуть все виды.",
                ToolArgs.Schema(new JObject
                {
                    ["type"] = Str("Тип вида или его часть: FloorPlan, CeilingPlan, Section, Elevation, ThreeD, DraftingView, Schedule, Legend, AreaPlan…"),
                    ["name"] = Str("Часть имени вида"),
                    ["level"] = Str("Имя или id уровня"),
                }));

            yield return GatewayRead(g, "list_view_templates",
                "Шаблоны видов проекта: id, имя, тип вида, масштаб, детализация. Возвращает набор sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_sheets",
                "Листы проекта: id, номер, имя, основная надпись, число видовых экранов и таблиц, ревизии; при includeContent=true — размещённые виды и таблицы с позициями. Возвращает набор sN.",
                ToolArgs.Schema(new JObject
                {
                    ["includeContent"] = Bool("Показать содержимое каждого листа (виды, таблицы, их позиции)"),
                    ["number"] = Str("Фильтр по номеру листа (часть)"),
                    ["name"] = Str("Фильтр по имени листа (часть)"),
                }));

            yield return GatewayRead(g, "get_sheet_content",
                "Что размещено на листе: видовые экраны (id, viewId, имя и тип вида, центр и габарит в мм), таблицы (id, scheduleId, имя, позиция), основная надпись, ревизии.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetId"] = Int("ElementId листа"),
                }, "sheetId"));

            yield return GatewayRead(g, "list_schedules",
                "Таблицы и спецификации проекта: id, имя, тип (Schedule, MaterialTakeoff, SheetList, ViewList, NoteBlock, KeynoteLegend…), категория, число полей, лист (если размещена). Возвращает набор sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_schedule_data",
                "Отображаемые значения таблицы (заголовки и строки) в набор sN. Укажи scheduleId из list_schedules или scheduleName. Для выгрузки данных используй set_export (CSV, XLSX, JSON) по этому набору.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("ElementId таблицы"),
                    ["scheduleName"] = Str("Имя таблицы или его часть"),
                    ["offset"] = Int("С какой строки начать (по умолчанию 0)"),
                    ["limit"] = Int("Сколько строк прочитать (по умолчанию 500, до 5000)"),
                }));

            yield return GatewayRead(g, "get_schedule_definition",
                "Устройство таблицы: поля (имя, заголовок, fieldId, скрыто ли, сортировка/группировка/итоги), фильтры, сортировка, группировка, itemize, общие итоги, категория и тип таблицы.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("ElementId таблицы"),
                    ["scheduleName"] = Str("Имя таблицы или его часть"),
                }));

            yield return GatewayRead(g, "list_materials",
                "Материалы проекта: id, имя, класс, цвет RGB, прозрачность, описание. Возвращает набор sN.",
                ToolArgs.Schema(new JObject
                {
                    ["filter"] = Str("Часть имени материала"),
                }));

            yield return GatewayRead(g, "list_rooms",
                "Помещения (kind=room), зоны (area) или пространства MEP (space): id, номер, имя, уровень, площадь м², объём м³, периметр мм, размещено ли, замкнуты ли границы. Возвращает набор sN.",
                ToolArgs.Schema(new JObject
                {
                    ["kind"] = Enum("Что читать", "room", "area", "space"),
                    ["level"] = Str("Имя или id уровня"),
                    ["includeUnplaced"] = Bool("Показывать неразмещённые помещения/зоны"),
                }));

            yield return GatewayRead(g, "get_room_boundaries",
                "Границы помещения, зоны или пространства: один или несколько циклов, точки сегментов в мм, тип и elementId границы, штриховка? Укажи roomId (из list_rooms).",
                ToolArgs.Schema(new JObject
                {
                    ["roomId"] = Int("ElementId помещения, зоны или пространства"),
                }, "roomId"));

            yield return GatewayRead(g, "list_warnings",
                "Предупреждения модели Revit: при grouped=true (по умолчанию) — группы по тексту с числом; при includeElements=true — отдельные предупреждения с id и категориями элементов. Возвращает набор sN.",
                ToolArgs.Schema(new JObject
                {
                    ["filter"] = Str("Часть текста предупреждения"),
                    ["includeElements"] = Bool("Показать отдельные предупреждения с элементами"),
                    ["grouped"] = Bool("Группировать по тексту (по умолчанию true, если includeElements=false)"),
                    ["limit"] = Int("Сколько строк максимум (по умолчанию 200)"),
                }));

            yield return GatewayRead(g, "list_worksets",
                "Рабочие наборы совместной модели: id, имя, владелец, открыт ли, число элементов. При includeOwnership=true — элементы во владении и заимствовании (первые 100). Для несовместной модели сообщает, что рабочих наборов нет.",
                ToolArgs.Schema(new JObject
                {
                    ["includeOwnership"] = Bool("Показать элементы во владении и заимствовании"),
                }));

            yield return GatewayRead(g, "list_phases",
                "Фазы проекта, фильтры фаз и варианты оформления (design options): id, имя, описание, связанные элементы.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_project_info",
                "Параметры проекта (Project Information), единицы проекта (длина, площадь, объём, углы), базовая и проектная точки, площадки (sites).",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_keynotes",
                "Таблица ключевых примечаний (keynotes): код, описание, родитель; таблица кодов сборки (assembly codes), если есть. Возвращает набор sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_element_relations",
                "Связи элемента: хост и размещённые на нём элементы, соединения и вырезы (join/cut), опоры и поддерживаемые, группа и сборка, помещение, инженерная система, зависимые элементы.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("ElementId элемента"),
                }, "elementId"));

            yield return GatewayRead(g, "list_revisions",
                "Ревизии проекта: id, описание, дата, автор/выпустил/кому, номер на листах, листы. Возвращает набор sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "capture_view",
                "Снимок вида Revit (активного или указанного viewId/viewName) в PNG или JPEG: возвращается картинкой, которую видит модель с поддержкой изображений. Используй, когда нужно посмотреть на план, разрез или 3D-вид. pixelSize — размер изображения в пикселях по длинной стороне (400–4000, по умолчанию 1600).",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный вид"),
                    ["viewName"] = Str("Имя вида (или его часть), если не задан viewId"),
                    ["pixelSize"] = Int("Размер изображения в пикселях (400–4000, по умолчанию 1600)"),
                    ["format"] = Enum("Формат изображения", "png", "jpg"),
                }));

            yield return GatewayRead(g, "select_elements",
                "Выделить элементы в окне Revit (изменяется только UI-выделение, модель не меняется): elementIds или clear=true для снятия выделения. Возвращает выбранные и недействительные id. Удобно, чтобы показать пользователю найденные элементы.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов для выделения"),
                    ["clear"] = Bool("Снять текущее выделение"),
                }));

            yield return GatewayRead(g, "get_material_layers",
                "Слои многослойной конструкции стен, перекрытий, потолков и крыш: id и имя типа, номер слоя, функция, материал (id и имя), толщина в мм, несущий и переменный слой. Принимает elementId или elementIds типов/экземпляров. Возвращает набор sN; неподходящие id — в extra.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("ElementId типа или экземпляра"),
                    ["elementIds"] = Ids("ElementId типов или экземпляров"),
                }));
        }
    }
}

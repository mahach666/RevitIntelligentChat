using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> AnalysisEntries()
        {
            const string g = RevitToolGroups.Analysis;

            yield return ReadTool(g, "model_statistics",
                "Состав модели: число элементов и типов, сгруппированное по категориям (по умолчанию), семействам, типам или уровням. Возвращает набор sN с колонками group, instances, types. Для больших моделей укажи категории или уменьши охват.",
                ToolArgs.Schema(new JObject
                {
                    ["by"] = Enum("Группировка", "category", "family", "type", "level"),
                    ["categories"] = Strs("Ограничить категориями"),
                    ["limit"] = Int("Сколько групп показать (по умолчанию 200)"),
                }),
                (args, ct) => ReadFromGateway("model_statistics", args, ct));

            yield return ReadTool(g, "model_health",
                "Сводка здоровья модели: число и топ предупреждений, встроенные семейства, импортированные CAD-элементы, выгруженные связи, число видов, листов, таблиц, рабочих наборов, неразмещённые виды и помещения. Возвращает компактный JSON — начни проверку модели с него, затем углубляйся list_warnings, audit_families, find_duplicates, parameter_fill_check.",
                ToolArgs.Schema(new JObject()),
                (args, ct) => ReadFromGateway("model_health", args, ct));

            yield return ReadTool(g, "parameter_fill_check",
                "Заполненность параметров: по категориям categories (и, если задано, параметрам parameters и уровню level) считает всего элементов, заполнено и процент. Возвращает набор sN: category, parameter, total, filled, percent. Если parameters не заданы, берутся параметры, доступные элементам категории (не более 40 на категорию).",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Категории: OST_Doors, Doors, «Двери» и т. п."),
                    ["parameters"] = Strs("Имена параметров, BuiltInParameter или GUID; по умолчанию все доступные"),
                    ["level"] = Str("Уровень для фильтра элементов"),
                }, "categories"),
                (args, ct) => ReadFromGateway("parameter_fill_check", args, ct));

            yield return ReadTool(g, "find_duplicates",
                "Найти дубликаты значений параметра parameter (например, Mark, Номер, Name) у элементов категорий categories (или всех подходящих). ignoreEmpty=true (по умолчанию) пропускает пустые значения. Возвращает набор sN: value, count, elementIds.",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Категории: OST_Doors, Doors, «Двери» и т. п."),
                    ["parameter"] = Str("Имя параметра, BuiltInParameter или GUID"),
                    ["ignoreEmpty"] = Bool("Пропускать пустые значения (по умолчанию true)"),
                    ["limit"] = Int("Сколько групп дубликатов показать (по умолчанию 100)"),
                }, "parameter"),
                (args, ct) => ReadFromGateway("find_duplicates", args, ct));

            yield return ReadTool(g, "audit_naming",
                "Проверка именования: kind=sheet|view|level|grid|family|type. Ищет пустые имена, лишние пробелы, дубликаты имён и (если задан pattern — регулярное выражение .NET) имена, не подходящие под шаблон. Возвращает набор sN: kind, id, name, issue.",
                ToolArgs.Schema(new JObject
                {
                    ["kind"] = Enum("Что проверять", "sheet", "view", "level", "grid", "family", "type"),
                    ["pattern"] = Str("Регулярное выражение, которому должно соответствовать имя"),
                    ["limit"] = Int("Сколько проблем показать (по умолчанию 200)"),
                }, "kind"),
                (args, ct) => ReadFromGateway("audit_naming", args, ct));

            yield return ReadTool(g, "find_untagged",
                "Найти элементы на виде viewId (по умолчанию активный), у которых нет марки: в categories (если не заданы — модели категории, для которых есть марки на виде) или всех подходящих. Возвращает набор sN: elementId, category, name. onlyVisible=true учитывает только видимые на виде элементы.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("ElementId вида; по умолчанию активный"),
                    ["categories"] = Strs("Категории для проверки"),
                    ["limit"] = Int("Сколько элементов показать (по умолчанию 500)"),
                }),
                (args, ct) => ReadFromGateway("find_untagged", args, ct));

            yield return ReadTool(g, "get_quantities",
                "Объёмы, площади и длины материалов модели: группировка groupBy=category|type|level|material (по умолчанию category), фильтр по categories и level. Возвращает набор sN: group, elements, volume_m3, area_m2, length_m. Считается по геометрии элементов Revit (GetMaterialVolume/GetMaterialArea), поэтому для многослойных конструкций объёмы распределены по материалам; при groupBy=material в group — имя материала.",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Категории: OST_Walls, Floors, «Стены» и т. п."),
                    ["level"] = Str("Имя или id уровня"),
                    ["groupBy"] = Enum("Группировка", "category", "type", "level", "material"),
                }),
                (args, ct) => ReadFromGateway("get_quantities", args, ct));

            yield return ReadTool(g, "clash_detection",
                "Найти жёсткие пересечения (коллизии) между двумя наборами элементов: категории categoriesA/categoriesB или списки elementIdsA/elementIdsB. Возвращает набор sN: elementIdA, categoryA, nameA, elementIdB, categoryB, nameB. maxResults ограничивает число пар (по умолчанию 100, до 500).",
                ToolArgs.Schema(new JObject
                {
                    ["categoriesA"] = Strs("Категории первого набора"),
                    ["categoriesB"] = Strs("Категории второго набора"),
                    ["elementIdsA"] = Ids("ElementId первого набора"),
                    ["elementIdsB"] = Ids("ElementId второго набора"),
                    ["maxResults"] = Int("Сколько пар вернуть (по умолчанию 100, до 500)"),
                }),
                (args, ct) => ReadFromGateway("clash_detection", args, ct));

            yield return ReadTool(g, "get_geometry",
                "Геометрия элементов (до 50 id, или elementIds): габарит в мм (min, max, size), расположение (точка или концы кривой), длина кривых мм, число тел и граней, объём м³, площадь м², центроид, материалы. Возвращает JSON-массив по элементам.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов (до 50)"),
                    ["includeSolids"] = Bool("Добавить сведения о телах и гранях (по умолчанию false)"),
                }, "elementIds"),
                (args, ct) => ReadFromGateway("get_geometry", args, ct));

            yield return ReadTool(g, "measure_distance",
                "Расстояние между двумя элементами (fromElementId, toElementId — по ближайшим точкам габаритов и геометрии) или двумя точками (from, to в мм). Возвращает distanceMm и разницу по X/Y/Z в мм, ближайшие точки.",
                ToolArgs.Schema(new JObject
                {
                    ["fromElementId"] = Int("ElementId первого элемента"),
                    ["toElementId"] = Int("ElementId второго элемента"),
                    ["from"] = Point("Первая точка, мм"),
                    ["to"] = Point("Вторая точка, мм"),
                }),
                (args, ct) => ReadFromGateway("measure_distance", args, ct));

            yield return ReadTool(g, "analyze_sheet_layout",
                "Проверка компоновки листов: перекрывающиеся видовые экраны, видовые экраны за пределами листа, пустые листы, неразмещённые виды. sheetId ограничивает одним листом; иначе проверяются все листы. Возвращает набор sN: sheetId, sheetNumber, sheetName, issue, viewportId, viewId, detail.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetId"] = Int("ElementId листа (необязательно)"),
                    ["limit"] = Int("Сколько проблем показать (по умолчанию 300)"),
                }),
                (args, ct) => ReadFromGateway("analyze_sheet_layout", args, ct));
        }
    }
}

using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> MepEntries()
        {
            const string g = RevitToolGroups.Mep;

            yield return ReadTool(g, "list_mep_systems",
                "Инженерные системы и зоны модели: domain=all|mechanical|piping|electrical (по умолчанию all). Возвращает набор sN: id, name, domain, systemType, elementsCount, elements (первые id).",
                ToolArgs.Schema(new JObject
                {
                    ["domain"] = Enum("Домен систем", "all", "mechanical", "piping", "electrical"),
                }),
                (args, ct) => ReadFromGateway("list_mep_systems", args, ct));

            yield return ReadTool(g, "get_mep_connectors",
                "Соединители элементов MEP (elementIds, до 50): elementId, connectorId, domain (HVAC/Piping/Electrical), shape, размеры в мм, начало и направление в мм, расход, система, подключённый элемент и соединитель. Возвращает JSON-массив по элементам.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов MEP (до 50)"),
                }, "elementIds"),
                (args, ct) => ReadFromGateway("get_mep_connectors", args, ct));

            yield return ReadTool(g, "analyze_mep_network",
                "Обойти инженерную сеть от элемента elementId по соединённым соединителям (глубина maxDepth, по умолчанию 6): список элементов сети, их соединители и найденные разрывы (неподключённые соединители). Возвращает JSON.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("ElementId элемента MEP, с которого начать"),
                    ["maxDepth"] = Int("Глубина обхода (по умолчанию 6)"),
                }, "elementId"),
                (args, ct) => ReadFromGateway("analyze_mep_network", args, ct));

            yield return ReadTool(g, "find_mep_issues",
                "Найти проблемы инженерных сетей: неподключённые соединители, тупиковые концы, элементы в системах с разрывом. Возвращает набор sN: elementId, category, system, issue, connectorId, detail.",
                ToolArgs.Schema(new JObject
                {
                    ["domain"] = Enum("Домен", "all", "mechanical", "piping", "electrical"),
                    ["limit"] = Int("Сколько проблем показать (по умолчанию 200)"),
                }),
                (args, ct) => ReadFromGateway("find_mep_issues", args, ct));

            yield return GatewayWrite(g, "create_mep_runs",
                "Создать участки инженерных сетей: kind=duct|pipe|conduit|cableTray, start и end в мм, level (имя или id), typeName/typeId — тип участка (воздуховод/труба/лоток/короб), systemTypeName/systemTypeId — тип системы (если не указан, первый доступный). Необязательные diameter (мм, для pipe/conduit), width/height (мм, для duct/cableTray) задаются параметром, если он есть у типа. Возвращает id созданных элементов и предупреждения.",
                ToolArgs.Schema(new JObject
                {
                    ["runs"] = Array(Object(new[]
                    {
                        P("kind", Enum("Вид участка", "duct", "pipe", "conduit", "cableTray")),
                        P("start", Point("Начало участка, мм")),
                        P("end", Point("Конец участка, мм")),
                        P("level", Str("Имя или id уровня")),
                        P("typeName", Str("Имя типа участка")),
                        P("typeId", Int("ElementId типа участка")),
                        P("systemTypeName", Str("Имя типа системы")),
                        P("systemTypeId", Int("ElementId типа системы")),
                        P("diameter", Num("Диаметр, мм (pipe, conduit)")),
                        P("width", Num("Ширина, мм (duct, cableTray)")),
                        P("height", Num("Высота, мм (duct, cableTray)")),
                    }, "kind", "start", "end", "level"), "Создаваемые участки"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "runs"));

            yield return GatewayWrite(g, "connect_mep_elements",
                "Соединить элементы MEP: connections — массив {elementId, connectorId?, otherElementId, otherConnectorId?}. Если connectorId/otherConnectorId не указаны, берутся ближайшие свободные соединители подходящего домена. Возвращает итог по каждой паре.",
                ToolArgs.Schema(new JObject
                {
                    ["connections"] = Array(Object(new[]
                    {
                        P("elementId", Int("ElementId первого элемента")),
                        P("connectorId", Int("Id соединителя первого элемента")),
                        P("otherElementId", Int("ElementId второго элемента")),
                        P("otherConnectorId", Int("Id соединителя второго элемента")),
                    }, "elementId", "otherElementId"), "Соединения"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "connections"));

            yield return GatewayWrite(g, "create_spaces",
                "Создать пространства MEP на уровне level в точках point (x, y в мм внутри замкнутого контура): необязательные name и number. Возвращает id и признак размещения.",
                ToolArgs.Schema(new JObject
                {
                    ["spaces"] = Array(Object(new[]
                    {
                        P("level", Str("Имя или id уровня")),
                        P("point", Point("Точка внутри будущего пространства, мм")),
                        P("name", Str("Имя пространства")),
                        P("number", Str("Номер пространства")),
                    }, "level", "point"), "Создаваемые пространства"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "spaces"));
        }
    }
}

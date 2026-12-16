using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> LinkEntries()
        {
            const string g = RevitToolGroups.Links;

            yield return ReadTool(g, "list_links",
                "Связанные и импортированные файлы модели: id, тип (RevitLink, CADLink, CADImport, IFC, Image, PointCloud), имя, путь, загружен ли, закреплён ли, смещение и поворот, число экземпляров, статус (найден ли файл). Возвращает набор sN.",
                ToolArgs.Schema(new JObject
                {
                    ["kind"] = Str("Фильтр по типу: RevitLink, CADLink, CADImport, IFC, Image, PointCloud или часть"),
                }),
                (args, ct) => ReadFromGateway("list_links", args, ct));

            yield return WriteTool(g, "manage_links",
                "Управление связями и импортом: action=linkRevit|linkCad|importCad — добавить по пути path (для CAD можно указать viewId; path должен лежать в папке, разрешённой чату); action=unload|reload — выгрузить/загрузить связь Revit (elementIds — id экземпляров или типов связи); action=pin|unpin — закрепить/открепить (elementIds); action=remove — удалить связь или импорт (elementIds). Изменение подтверждается карточкой; файлы вне разрешённых папок пользователь подтверждает карточкой доступа.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Операция", "linkRevit", "linkCad", "importCad", "unload", "reload", "pin", "unpin", "remove"),
                    ["path"] = Str("Полный путь к файлу .rvt, .dwg, .dxf и т. п."),
                    ["elementIds"] = Ids("ElementId связей/импортов или их типов"),
                    ["viewId"] = Int("Вид для размещения CAD-импорта (по умолчанию активный)"),
                    ["name"] = Str("Имя связи (необязательно)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    var action = (string)copy["action"];
                    if (action == "linkRevit" || action == "linkCad" || action == "importCad")
                        copy["path"] = await AuthorizeReadFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    return await WriteAsync("manage_links", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return ReadTool(g, "shared_coordinates",
                "Общие координаты модели: базовая точка (Project Base Point), проектная точка (Survey Point), площадки (sites), смещение и поворот связанных моделей относительно общей системы координат. Возвращает JSON.",
                ToolArgs.Schema(new JObject()),
                (args, ct) => ReadFromGateway("shared_coordinates", args, ct));

            yield return GatewayWrite(g, "delete_cad_imports",
                "Удалить импортированные CAD-элементы (ImportInstance) из модели; includeLinks=true также удаляет связи CAD (CADLink). Всегда подтверждается карточкой; dryRun показывает список и количество.",
                ToolArgs.Schema(new JObject
                {
                    ["includeLinks"] = Bool("Удалить также связи CAD (по умолчанию false)"),
                    ["dryRun"] = Bool("Показать, что будет удалено, без изменения модели"),
                }));
        }
    }
}

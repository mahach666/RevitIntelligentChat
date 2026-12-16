using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> FamilyEntries()
        {
            const string g = RevitToolGroups.Families;

            yield return GatewayRead(g, "list_families",
                "Загруженные в проект семейства и их типы: семейство, категория, тип, typeId, число экземпляров, встроенное ли (in-place). Возвращает набор sN. При includeTypes=false — одна строка на семейство с числом типов и экземпляров.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Категория: OST_Doors, Doors, «Двери» и т. п."),
                    ["name"] = Str("Часть имени семейства или типа"),
                    ["includeTypes"] = Bool("Показывать каждый тип отдельной строкой (по умолчанию true)"),
                }));

            yield return GatewayRead(g, "get_family_details",
                "Подробности семейства: категория, типы (id, имя, число экземпляров), параметры типов, путь к файлу семейства и его размер (если известны), встроенное ли семейство.",
                ToolArgs.Schema(new JObject
                {
                    ["family"] = Str("Имя семейства"),
                    ["familyId"] = Int("ElementId семейства (Family)"),
                }));

            yield return WriteTool(g, "load_family",
                "Загрузить семейство из файла .rfa (path) в проект. Файл должен лежать в папке, разрешённой чату (папку вне списка пользователь может разрешить карточкой). Возвращает id семейства и созданные/доступные типы. Изменение подтверждается карточкой.",
                ToolArgs.Schema(new JObject
                {
                    ["path"] = Str("Полный путь к файлу .rfa"),
                    ["dryRun"] = Bool("Проверить путь и показать план без загрузки"),
                }, "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeReadFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    return await WriteAsync("load_family", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return GatewayWrite(g, "manage_family_types",
                "Управление типами семейств в проекте: action=duplicate — создать копию типа typeId с именем newName; action=rename — переименовать тип typeId в newName; action=delete — удалить тип typeId (если у него нет экземпляров). Изменение подтверждается карточкой.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Операция", "duplicate", "rename", "delete"),
                    ["typeId"] = Int("ElementId типа (FamilySymbol) из list_families"),
                    ["newName"] = Str("Новое имя типа (duplicate, rename)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action", "typeId"));

            yield return GatewayRead(g, "audit_families",
                "Аудит семейств и типов: неиспользуемые семейства и типы, встроенные (in-place) семейства, семейства с большим числом типов, дубликаты имён типов. Возвращает набор sN с проблемами и рекомендациями.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Ограничить категорией"),
                    ["includeUnused"] = Bool("Искать неиспользуемые семейства и типы (по умолчанию true)"),
                    ["includeInPlace"] = Bool("Искать встроенные семейства (по умолчанию true)"),
                }));
        }
    }
}

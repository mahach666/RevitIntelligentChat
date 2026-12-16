using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> DocumentEntries()
        {
            const string g = RevitToolGroups.Documents;

            yield return WriteTool(g, "open_document",
                "Открыть модель Revit по полному пути path в текущем Revit. Файл должен лежать в папке, разрешённой чату. Открытие всегда подтверждается карточкой: модель, сохранённая в более новой версии Revit, может требовать обновления; обновление необратимо. Возвращает id, имя и путь открытого документа.",
                ToolArgs.Schema(new JObject
                {
                    ["path"] = Str("Полный путь к файлу .rvt или .rfa"),
                }, "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeReadFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    return await WriteAsync("open_document", copy, ct, false).ConfigureAwait(false);
                });

            yield return GatewayWrite(g, "save_document",
                "Сохранить активный документ Revit в его файл. Всегда подтверждается карточкой, даже в режиме «Без подтверждений». Возвращает путь, время и размер файла. Не сохраняй без явной просьбы пользователя.",
                ToolArgs.Schema(new JObject()));

            yield return WriteTool(g, "save_document_as",
                "Сохранить активный документ Revit как новый файл path (Save As). Файл должен лежать в папке, разрешённой чату; при overwrite=true перезаписывает существующий файл. Всегда подтверждается карточкой. Возвращает путь и размер файла.",
                ToolArgs.Schema(new JObject
                {
                    ["path"] = Str("Полный путь нового файла .rvt"),
                    ["overwrite"] = Bool("Перезаписать существующий файл (по умолчанию false)"),
                }, "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeWriteFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    return await WriteAsync("save_document_as", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return GatewayWrite(g, "close_document",
                "Закрыть документ Revit: по умолчанию активный или указанный document (часть имени/пути). saveChanges=true сохраняет изменения перед закрытием; false закрывает без сохранения (несохранённые изменения теряются). Всегда подтверждается карточкой.",
                ToolArgs.Schema(new JObject
                {
                    ["document"] = Str("Имя или часть пути закрываемого документа; по умолчанию активный"),
                    ["saveChanges"] = Bool("Сохранить изменения перед закрытием (по умолчанию false)"),
                }));

            yield return GatewayWrite(g, "sync_with_central",
                "Синхронизировать активную совместную модель с центральным файлом (Revit Server / BIM 360 / файловый ресурс) с необязательным комментарием comment. Всегда подтверждается карточкой; для несовместной модели возвращает ошибку. Не синхронизируй без явной просьбы пользователя.",
                ToolArgs.Schema(new JObject
                {
                    ["comment"] = Str("Комментарий к синхронизации"),
                }));

            yield return WriteTool(g, "export_document",
                "Экспортировать модель или виды/листы в файлы: format=pdf|dwg|dxf|ifc|gbxml|image; folder — папка назначения (должна быть разрешена чату), fileName — базовое имя (по умолчанию имя документа), viewIds/sheetIds — что экспортировать (для pdf/dwg/dxf/image; по умолчанию активный вид), pixelSize — размер изображения в пикселях (для image, по умолчанию 1600). Всегда подтверждается карточкой. Возвращает список созданных файлов.",
                ToolArgs.Schema(new JObject
                {
                    ["format"] = Enum("Формат экспорта", "pdf", "dwg", "dxf", "ifc", "gbxml", "image"),
                    ["folder"] = Str("Папка назначения"),
                    ["fileName"] = Str("Базовое имя файла без расширения"),
                    ["viewIds"] = Ids("ElementId экспортируемых видов"),
                    ["sheetIds"] = Ids("ElementId экспортируемых листов"),
                    ["pixelSize"] = Int("Размер изображения в пикселях (image, по умолчанию 1600)"),
                }, "format", "folder"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["folder"] = await AuthorizeWriteFolderAsync((string)copy["folder"], ct).ConfigureAwait(false);
                    return await WriteAsync("export_document", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return GatewayWrite(g, "purge_unused",
                "Очистить модель от неиспользуемых семейств и типов (у которых нет экземпляров в модели). Всегда подтверждается карточкой; dryRun показывает список и количество. Не удаляет виды, материалы и уровни — только семейства и типы.",
                ToolArgs.Schema(new JObject
                {
                    ["dryRun"] = Bool("Показать, что будет удалено, без изменения модели"),
                }));

            yield return GatewayWrite(g, "manage_worksets",
                "Управление рабочими наборами совместной модели: action=create (name), rename (worksetId или name, newName), delete (worksetId или name, moveTo — куда перенести элементы), move_elements (elementIds, worksetId или name), set_active (worksetId или name — активный набор пользователя). Изменение подтверждается карточкой; для несовместной модели возвращает ошибку.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Операция", "create", "rename", "delete", "move_elements", "set_active"),
                    ["name"] = Str("Имя рабочего набора"),
                    ["newName"] = Str("Новое имя (rename)"),
                    ["worksetId"] = Int("Id рабочего набора"),
                    ["moveTo"] = Str("Имя или id набора, куда перенести элементы (delete)"),
                    ["elementIds"] = Ids("ElementId элементов (move_elements; или set)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action"));
        }
    }
}

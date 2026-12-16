using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "export";
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
            return cleaned.Length == 0 ? "export" : cleaned;
        }

        // ---- open / save / close / sync ----

        private RevitWritePlan PrepareOpenDocument(UIApplication app, JObject args)
        {
            var path = RequiredStr(args, "path");
            if (!File.Exists(path))
                throw new ToolFailure("Файл не найден: " + path);
            var lines = new List<string>
            {
                "Открыть модель: " + path,
                "Если файл сохранён в более старой версии Revit, Revit может предложить обновление — оно необратимо для файла после сохранения. Убедись, что это намеренно.",
            };
            return Plan("Открыть документ «" + Path.GetFileName(path) + "»", lines, new JObject { ["path"] = path });
        }

        private JObject ApplyOpenDocument(UIApplication app, JObject payload)
        {
            var path = (string)payload["path"];
            Document doc;
            try
            {
                doc = app.Application.OpenDocumentFile(path);
            }
            catch (Exception ex)
            {
                throw new ToolFailure("Revit не смог открыть " + path + ": " + ex.Message);
            }
            if (doc == null)
                throw new ToolFailure("Revit не открыл документ " + path + ".");
            return new JObject
            {
                ["opened"] = true,
                ["title"] = doc.Title ?? "",
                ["path"] = doc.PathName ?? path,
                ["isFamilyDocument"] = doc.IsFamilyDocument,
            };
        }

        private RevitWritePlan PrepareSaveDocument(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (string.IsNullOrWhiteSpace(doc.PathName))
                throw new ToolFailure("Документ ещё не сохранён в файл: используй save_document_as с путём.");
            if (!doc.IsModified && File.Exists(doc.PathName))
                return Plan("Сохранить документ", new[] { "В документе нет несохранённых изменений." }, new JObject(), "В модели нет несохранённых изменений.");
            var lines = new List<string>
            {
                "Сохранить документ: " + doc.PathName,
                "Сохранение запишет все изменения модели в файл. Это действие нельзя отменить в Revit (Ctrl+Z не вернёт файл).",
            };
            return Plan("Сохранить документ «" + (doc.Title ?? "") + "»", lines, new JObject { ["path"] = doc.PathName });
        }

        private JObject ApplySaveDocument(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            doc.Save(new SaveOptions());
            var path = doc.PathName ?? (string)payload["path"];
            var info = new FileInfo(path);
            return new JObject
            {
                ["saved"] = true,
                ["path"] = path,
                ["sizeBytes"] = info.Exists ? info.Length : 0,
                ["modifiedUtc"] = info.Exists ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture) : "",
            };
        }

        private RevitWritePlan PrepareSaveDocumentAs(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var path = RequiredStr(args, "path");
            var overwrite = Bool(args, "overwrite", false);
            if (File.Exists(path) && !overwrite)
                throw new ToolFailure("Файл уже существует: " + path + ". Укажи overwrite=true, чтобы перезаписать, или другой путь.");
            var lines = new List<string>
            {
                "Сохранить документ «" + (doc.Title ?? "") + "» как: " + path + (overwrite ? " (с перезаписью существующего файла)" : ""),
                "После Save As документ будет связан с новым файлом. Это действие нельзя отменить.",
            };
            return Plan("Сохранить как «" + Path.GetFileName(path) + "»", lines, new JObject { ["path"] = path, ["overwrite"] = overwrite });
        }

        private JObject ApplySaveDocumentAs(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var path = (string)payload["path"];
            var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
            var options = new SaveAsOptions { OverwriteExistingFile = overwrite };
            doc.SaveAs(path, options);
            var info = new FileInfo(path);
            return new JObject
            {
                ["saved"] = true,
                ["path"] = path,
                ["sizeBytes"] = info.Exists ? info.Length : 0,
                ["modifiedUtc"] = info.Exists ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture) : "",
            };
        }

        private static Document FindDocument(UIApplication app, string text)
        {
            var active = app.ActiveUIDocument?.Document;
            if (string.IsNullOrWhiteSpace(text))
                return active;
            var matches = new List<Document>();
            foreach (Document d in app.Application.Documents)
            {
                var title = d.Title ?? "";
                var path = d.PathName ?? "";
                if (title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                    matches.Add(d);
            }
            if (matches.Count == 0)
                throw new ToolFailure("Документ «" + text + "» не найден среди открытых. list_documents покажет открытые документы.");
            if (matches.Count > 1)
                throw new ToolFailure("Документ «" + text + "» неоднозначен: " + string.Join(", ", matches.Take(5).Select(d => d.Title)));
            return matches[0];
        }

        private RevitWritePlan PrepareCloseDocument(UIApplication app, JObject args)
        {
            var doc = FindDocument(app, Str(args, "document"));
            if (doc == null) throw new ToolFailure("Нет открытого документа.");
            var saveChanges = Bool(args, "saveChanges", false);
            if (saveChanges && string.IsNullOrWhiteSpace(doc.PathName))
                throw new ToolFailure("Документ не сохранён в файл: закрыть с сохранением нельзя. Сохрани его через save_document_as или закрывай без сохранения.");
            var lines = new List<string>
            {
                "Закрыть документ: «" + (doc.Title ?? "") + "»" + (string.IsNullOrEmpty(doc.PathName) ? "" : " (" + doc.PathName + ")"),
                saveChanges ? "Изменения будут сохранены перед закрытием." : (doc.IsModified ? "ВНИМАНИЕ: несохранённые изменения будут потеряны." : "Несохранённых изменений нет; документ будет закрыт без сохранения."),
            };
            return Plan("Закрыть документ «" + (doc.Title ?? "") + "»", lines, new JObject { ["document"] = Str(args, "document") ?? "", ["saveChanges"] = saveChanges });
        }

        private JObject ApplyCloseDocument(UIApplication app, JObject payload)
        {
            var doc = FindDocument(app, (string)payload["document"]);
            if (doc == null) throw new ToolFailure("Документ не найден.");
            var title = doc.Title ?? "";
            var saveChanges = payload["saveChanges"] != null && (bool)payload["saveChanges"];
            if (saveChanges && doc.IsModified)
                doc.Save(new SaveOptions());
            doc.Close(false);
            return new JObject { ["closed"] = true, ["title"] = title };
        }

        private RevitWritePlan PrepareSyncWithCentral(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (!doc.IsWorkshared)
                throw new ToolFailure("Документ не является совместной моделью: синхронизация с центральным файлом недоступна.");
            var lines = new List<string>
            {
                "Синхронизировать совместную модель «" + (doc.Title ?? "") + "» с центральным файлом.",
                "Синхронизация отправит ваши изменения в центральный файл и запросит изменения других пользователей; при конфликтах Revit может попросить разобраться. Это действие нельзя отменить.",
            };
            var comment = Str(args, "comment");
            if (!string.IsNullOrEmpty(comment)) lines.Add("Комментарий: " + comment);
            return Plan("Синхронизировать модель с центральным файлом", lines, new JObject { ["comment"] = comment ?? "" });
        }

        private JObject ApplySyncWithCentral(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var options = new SynchronizeWithCentralOptions();
            var comment = (string)payload["comment"];
            if (!string.IsNullOrEmpty(comment))
                options.Comment = comment;
            doc.SynchronizeWithCentral(new TransactWithCentralOptions(), options);
            return new JObject { ["synchronized"] = true, ["title"] = doc.Title ?? "" };
        }

        // ---- export_document ----

        private RevitWritePlan PrepareExportDocument(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var format = RequiredStr(args, "format").ToLowerInvariant();
            if (format != "pdf" && format != "dwg" && format != "dxf" && format != "ifc" && format != "gbxml" && format != "image")
                throw new ToolFailure("format должен быть pdf, dwg, dxf, ifc, gbxml или image.");
            var folder = RequiredStr(args, "folder");
            var fileName = SafeFileName(Str(args, "fileName") ?? Path.GetFileNameWithoutExtension(doc.PathName ?? "") ?? doc.Title ?? "export");
            var targets = new List<long>();
            targets.AddRange(Ids(args, "viewIds"));
            targets.AddRange(Ids(args, "sheetIds"));
            if ((format == "pdf" || format == "dwg" || format == "dxf" || format == "image") && targets.Count == 0)
            {
                if (doc.ActiveView == null) throw new ToolFailure("Нет активного вида для экспорта.");
                targets.Add(IdValue(doc.ActiveView.Id));
            }
            foreach (var id in targets)
            {
                if (!(doc.GetElement(MakeId(id)) is View))
                    throw new ToolFailure("Элемент " + id + " не является видом или листом для экспорта.");
            }
            if (format == "image" && targets.Count != 1)
                throw new ToolFailure("Для экспорта изображения укажи ровно один вид или лист (viewIds/sheetIds).");
#if !REVIT2022_OR_LATER
            if (format == "pdf")
                throw new ToolFailure("Экспорт PDF через Revit API доступен начиная с Revit 2022. В этой версии используй экспорт DWG/DXF или печать.");
#endif
            var pixelSize = Math.Max(400, Math.Min(4000, Int(args, "pixelSize", 1600)));
            var lines = new List<string>
            {
                "Экспорт " + format.ToUpperInvariant() + " в папку: " + folder,
                "Базовое имя файла: " + fileName,
            };
            if (targets.Count > 0)
            {
                lines.Add("Видов/листов: " + targets.Count);
                lines.AddRange(targets.Take(5).Select(id => "  " + DescribeElement(doc, doc.GetElement(MakeId(id)))));
            }
            else
                lines.Add("Экспортируется вся модель.");
            return Plan("Экспорт " + format.ToUpperInvariant() + ": " + fileName, lines, new JObject
            {
                ["format"] = format,
                ["folder"] = folder,
                ["fileName"] = fileName,
                ["targets"] = ToJArray(targets),
                ["pixelSize"] = pixelSize,
            });
        }

        private static HashSet<string> SnapshotFolder(string folder)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(folder))
                    return set;
                foreach (var file in Directory.GetFiles(folder))
                    set.Add(file);
            }
            catch (Exception)
            {
            }
            return set;
        }

        private JObject ApplyExportDocument(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var format = (string)payload["format"];
            var folder = (string)payload["folder"];
            var fileName = (string)payload["fileName"];
            var targets = Ids(payload, "targets");
            Directory.CreateDirectory(folder);
            var before = SnapshotFolder(folder);
            var preExisting = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
            var targetIds = targets.Select(MakeId).ToList();
            if (format == "pdf")
            {
#if REVIT2022_OR_LATER
                var options = new PDFExportOptions { FileName = fileName, Combine = true, StopOnError = false };
                doc.Export(folder, targetIds, options);
#endif
            }
            else if (format == "dwg")
            {
                var options = new DWGExportOptions();
                if (targetIds.Count > 0)
                    doc.Export(folder, fileName, targetIds, options);
            }
            else if (format == "dxf")
            {
                var options = new DXFExportOptions();
                if (targetIds.Count > 0)
                    doc.Export(folder, fileName, targetIds, options);
            }
            else if (format == "ifc")
            {
                var options = new IFCExportOptions { ExportBaseQuantities = true };
                doc.Export(folder, fileName, options);
            }
            else if (format == "gbxml")
            {
                var options = new GBXMLExportOptions();
                doc.Export(folder, fileName, options);
            }
            else if (format == "image")
            {
                var options = new ImageExportOptions
                {
                    ExportRange = ExportRange.SetOfViews,
                    FilePath = Path.Combine(folder, fileName),
                    HLRandWFViewsFileType = ImageFileType.PNG,
                    ShadowViewsFileType = ImageFileType.PNG,
                    ImageResolution = ImageResolution.DPI_72,
                    ZoomType = ZoomFitType.FitToPage,
                    PixelSize = (int)payload["pixelSize"],
                };
                options.SetViewsAndSheets(targetIds);
                doc.ExportImage(options);
            }
            var files = Directory.GetFiles(folder).Where(f => !preExisting.Contains(f) || File.GetLastWriteTimeUtc(f) > DateTime.UtcNow.AddMinutes(-1)).OrderBy(f => f).ToList();
            // Если файлы существовали и перезаписаны, отличаем по времени изменения: берём новые или изменённые за последние минуты и с нужным базовым именем.
            if (files.Count == 0)
                files = Directory.GetFiles(folder).Where(f => Path.GetFileName(f).StartsWith(fileName, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList();
            return new JObject
            {
                ["exported"] = true,
                ["format"] = format,
                ["folder"] = folder,
                ["files"] = new JArray(files.Select(f => (object)f)),
            };
        }

        // ---- purge_unused ----

        private RevitWritePlan PreparePurgeUnused(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var counts = new Dictionary<long, int>();
            foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                try
                {
                    var typeId = fi.GetTypeId();
                    if (typeId == null || typeId == ElementId.InvalidElementId) continue;
                    var id = IdValue(typeId);
                    int n;
                    counts.TryGetValue(id, out n);
                    counts[id] = n + 1;
                }
                catch (Exception)
                {
                }
            }
            var unused = new List<FamilySymbol>();
            foreach (FamilySymbol symbol in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
            {
                int n;
                if (!counts.TryGetValue(IdValue(symbol.Id), out n) || n == 0)
                    unused.Add(symbol);
            }
            if (unused.Count == 0)
                return Plan("Очистить неиспользуемое", new[] { "Неиспользуемых семейств и типов не найдено." }, new JObject(), "В модели нет неиспользуемых типов семейств.");
            var lines = new List<string>
            {
                "Будет удалено неиспользуемых типов семейств: " + unused.Count,
            };
            lines.AddRange(unused.Take(10).Select(s => "  " + (FamilyName(doc, s) + ": " + (s.Name ?? "")).Trim(' ', ':')));
            if (unused.Count > 10) lines.Add("…и ещё " + (unused.Count - 10));
            return Plan("Удалить неиспользуемые типы семейств: " + unused.Count, lines, new JObject
            {
                ["typeIds"] = ToJArray(unused.Select(s => IdValue(s.Id))),
            });
        }

        private JObject ApplyPurgeUnused(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var ids = Ids(payload, "typeIds").Select(MakeId).ToList();
            var deleted = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: очистка неиспользуемых типов", () =>
            {
                // Удаляем по одному: часть «неиспользуемых» по счётчику типов может быть занята
                // (типы витражных профилей, системные семейства и т. п.) — их пропускаем с причиной.
                foreach (var id in ids)
                {
                    try
                    {
                        var removed = doc.Delete(id);
                        if (removed != null && removed.Count > 0)
                            deleted.Add(IdValue(id));
                        else
                            problems.Add(new JObject { ["elementId"] = IdValue(id), ["reason"] = "Revit не удалил тип" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = IdValue(id), ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = deleted.Count > 0,
                ["deletedCount"] = deleted.Count,
                ["deletedIds"] = ToJArray(deleted),
            };
            if (problems.Count > 0)
                result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_worksets ----

        private static Workset FindWorkset(Document doc, JObject args, string nameField = "name", string idField = "worksetId")
        {
            var id = OptLong(args, idField);
            var name = Str(args, nameField);
            var worksets = new FilteredWorksetCollector(doc).WherePasses(new WorksetKindFilter(WorksetKind.UserWorkset)).ToWorksets().ToList();
            if (id.HasValue)
            {
                var byId = worksets.FirstOrDefault(w => w.Id.IntegerValue == id.Value);
                if (byId == null) throw new ToolFailure("Рабочий набор с id " + id.Value + " не найден.");
                return byId;
            }
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Укажи имя или id рабочего набора.");
            var exact = worksets.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = worksets.Where(w => (w.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("Рабочий набор «" + name + "» " + (partial.Count == 0 ? "не найден." : "неоднозначен."));
        }

        private RevitWritePlan PrepareManageWorksets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (!doc.IsWorkshared)
                throw new ToolFailure("Модель не является совместной: рабочие наборы недоступны.");
            var action = RequiredStr(args, "action").ToLowerInvariant();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (action == "create")
            {
                var name = RequiredStr(args, "name");
                if (!WorksetTable.IsWorksetNameUnique(doc, name))
                    throw new ToolFailure("Рабочий набор с именем «" + name + "» уже есть.");
                payload["name"] = name;
                lines.Add("Создать рабочий набор «" + name + "»");
            }
            else if (action == "rename")
            {
                var workset = FindWorkset(doc, args);
                var newName = RequiredStr(args, "newName");
                payload["worksetId"] = workset.Id.IntegerValue;
                payload["newName"] = newName;
                lines.Add("Переименовать рабочий набор «" + workset.Name + "» → «" + newName + "»");
            }
            else if (action == "delete")
            {
                var workset = FindWorkset(doc, args);
                payload["worksetId"] = workset.Id.IntegerValue;
                var moveToText = Str(args, "moveTo");
                if (!string.IsNullOrWhiteSpace(moveToText))
                {
                    var target = FindWorkset(doc, args, "moveTo", "__none");
                    payload["moveToWorksetId"] = target.Id.IntegerValue;
                    lines.Add("Удалить рабочий набор «" + workset.Name + "», элементы перенести в «" + target.Name + "»");
                }
                else
                {
                    payload["moveToWorksetId"] = -1L;
                    lines.Add("Удалить рабочий набор «" + workset.Name + "» (элементы не переносятся — Revit может отказать, если набор не пуст; укажи moveTo)");
                }
#if !REVIT2025_OR_LATER
                throw new ToolFailure("Удаление рабочих наборов через API доступно начиная с Revit 2025. В этой версии переименуй набор или перенеси элементы вручную.");
#endif
            }
            else if (action == "move_elements")
            {
                var workset = FindWorkset(doc, args);
                var ids = RequiredIds(args);
                var elements = ResolveElements(doc, ids, false);
                if (elements.Count == 0) throw new ToolFailure("Элементы для переноса не найдены.");
                payload["worksetId"] = workset.Id.IntegerValue;
                payload["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id)));
                lines.Add("Перенести элементов: " + elements.Count + " в рабочий набор «" + workset.Name + "»");
                lines.AddRange(DescribeElements(doc, elements, 5));
            }
            else if (action == "set_active")
            {
                var workset = FindWorkset(doc, args);
                payload["worksetId"] = workset.Id.IntegerValue;
                lines.Add("Сделать активным рабочий набор «" + workset.Name + "»");
            }
            else
                throw new ToolFailure("action должен быть create, rename, delete, move_elements или set_active.");
            return Plan("Рабочие наборы: " + action, lines, payload);
        }

        private JObject ApplyManageWorksets(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: рабочие наборы", () =>
            {
                if (action == "create")
                {
                    var workset = Workset.Create(doc, (string)payload["name"]);
                    if (workset == null) throw new ToolFailure("Revit не создал рабочий набор.");
                    result["worksetId"] = workset.Id.IntegerValue;
                    result["name"] = workset.Name ?? "";
                }
                else if (action == "rename")
                {
                    var worksetId = new WorksetId((int)payload["worksetId"]);
                    WorksetTable.RenameWorkset(doc, worksetId, (string)payload["newName"]);
                    result["worksetId"] = (int)payload["worksetId"];
                    result["name"] = (string)payload["newName"];
                }
                else if (action == "delete")
                {
#if REVIT2025_OR_LATER
                    var worksetId = new WorksetId((int)payload["worksetId"]);
                    var moveTo = (long)payload["moveToWorksetId"];
                    DeleteWorksetSettings settings;
                    if (moveTo > 0)
                        settings = new DeleteWorksetSettings(DeleteWorksetOption.MoveElementsToWorkset, new WorksetId((int)moveTo));
                    else
                        settings = new DeleteWorksetSettings(DeleteWorksetOption.DeleteAllElements, WorksetId.InvalidWorksetId);
                    WorksetTable.DeleteWorkset(doc, worksetId, settings);
                    result["deleted"] = true;
#else
                    throw new ToolFailure("Удаление рабочих наборов через API доступно начиная с Revit 2025.");
#endif
                }
                else if (action == "move_elements")
                {
                    var worksetId = new WorksetId((int)payload["worksetId"]);
                    var moved = 0;
                    var failed = 0;
                    foreach (var id in Ids(payload, "elementIds"))
                    {
                        var element = doc.GetElement(MakeId(id));
                        if (element == null) { failed++; continue; }
                        try
                        {
                            var p = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                            if (p == null || p.IsReadOnly) { failed++; continue; }
                            p.Set(worksetId.IntegerValue);
                            moved++;
                        }
                        catch (Exception)
                        {
                            failed++;
                        }
                    }
                    result["moved"] = moved;
                    result["failed"] = failed;
                }
                else if (action == "set_active")
                {
                    doc.GetWorksetTable().SetActiveWorksetId(new WorksetId((int)payload["worksetId"]));
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }
    }
}

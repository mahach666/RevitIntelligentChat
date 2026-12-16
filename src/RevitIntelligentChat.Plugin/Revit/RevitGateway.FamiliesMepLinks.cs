using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        // ---- load_family / manage_family_types ----

        private RevitWritePlan PrepareLoadFamily(UIApplication app, JObject args)
        {
            RequireDoc(app);
            var path = RequiredStr(args, "path");
            if (!File.Exists(path))
                throw new ToolFailure("Файл семейства не найден: " + path);
            var lines = new List<string>
            {
                "Загрузить семейство из файла: " + path,
                "Если семейство с таким именем уже загружено, Revit может обновить его или сообщить, что семейство уже есть.",
            };
            return Plan("Загрузить семейство «" + Path.GetFileName(path) + "»", lines, new JObject { ["path"] = path });
        }

        private JObject ApplyLoadFamily(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var path = (string)payload["path"];
            Family family = null;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: загрузка семейства", () =>
            {
                doc.LoadFamily(path, out family);
                return 0;
            }, out warnings);
            if (family == null)
            {
                var baseName = Path.GetFileNameWithoutExtension(path);
                family = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                    .FirstOrDefault(f => string.Equals(f.Name, baseName, StringComparison.OrdinalIgnoreCase));
            }
            if (family == null)
                throw new ToolFailure("Revit не загрузил семейство из файла " + path + " (возможно, файл повреждён или не является семейством Revit).");
            var types = new JArray();
            foreach (var id in family.GetFamilySymbolIds())
            {
                var symbol = doc.GetElement(id) as FamilySymbol;
                if (symbol != null)
                    types.Add(new JObject { ["id"] = IdValue(symbol.Id), ["name"] = symbol.Name ?? "" });
            }
            var result = new JObject
            {
                ["applied"] = true,
                ["familyId"] = IdValue(family.Id),
                ["familyName"] = family.Name ?? "",
                ["types"] = types,
            };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareManageFamilyTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "duplicate" && action != "rename" && action != "delete")
                throw new ToolFailure("action должен быть duplicate, rename или delete.");
            var typeId = OptLong(args, "typeId");
            if (!typeId.HasValue) throw new ToolFailure("Не задан typeId типа семейства.");
            var type = doc.GetElement(MakeId(typeId.Value)) as ElementType;
            if (type == null) throw new ToolFailure("Тип с id " + typeId.Value + " не найден.");
            var newName = Str(args, "newName");
            var lines = new List<string>();
            if (action == "duplicate" || action == "rename")
            {
                if (string.IsNullOrWhiteSpace(newName)) throw new ToolFailure("Для " + action + " нужен newName.");
                if (action == "rename" && newName == type.Name)
                    return Plan("Переименовать тип", new[] { "Имя уже совпадает." }, new JObject(), "Имя типа уже равно «" + newName + "».");
                lines.Add((action == "duplicate" ? "Дублировать тип" : "Переименовать тип") + " «" + (type.Name ?? "") + "» (id " + typeId.Value + ")" + (action == "duplicate" ? " в «" + newName + "»" : " → «" + newName + "»"));
            }
            else
            {
                var count = 0;
                try
                {
                    count = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().Count(fi => fi.GetTypeId() == type.Id);
                }
                catch (Exception)
                {
                }
                if (count > 0)
                    throw new ToolFailure("Нельзя удалить тип «" + (type.Name ?? "") + "»: в модели есть его экземпляры (" + count + "). Сначала смени им тип или удали их.");
                lines.Add("Удалить тип «" + (type.Name ?? "") + "» (id " + typeId.Value + ")");
            }
            return Plan(action == "duplicate" ? "Дублировать тип семейства" : action == "rename" ? "Переименовать тип семейства" : "Удалить тип семейства", lines, new JObject
            {
                ["action"] = action,
                ["typeId"] = typeId.Value,
                ["newName"] = newName ?? "",
            });
        }

        private JObject ApplyManageFamilyTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var typeId = MakeId((long)payload["typeId"]);
            var newName = (string)payload["newName"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: типы семейств", () =>
            {
                var type = doc.GetElement(typeId) as ElementType;
                if (type == null) throw new ToolFailure("Тип не найден.");
                if (action == "duplicate")
                {
                    var newType = type.Duplicate(newName);
                    if (newType == null) throw new ToolFailure("Revit не смог создать тип с именем «" + newName + "» (возможно, имя занято).");
                    result["typeId"] = IdValue(newType.Id);
                    result["name"] = newType.Name ?? "";
                }
                else if (action == "rename")
                {
                    type.Name = newName;
                    result["typeId"] = IdValue(type.Id);
                    result["name"] = type.Name ?? "";
                }
                else
                {
                    doc.Delete(typeId);
                    result["deleted"] = true;
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_mep_runs ----

        private RevitWritePlan PrepareCreateMepRuns(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "runs").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы участки (runs).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = RequiredStr(item, "kind").ToLowerInvariant();
                if (kind != "duct" && kind != "pipe" && kind != "conduit" && kind != "cabletray")
                    throw new ToolFailure("kind должен быть duct, pipe, conduit или cableTray.");
                if (item["start"] == null || item["end"] == null) throw new ToolFailure("Для участка нужны start и end (мм).");
                var start = ToXyz(item["start"]);
                var end = ToXyz(item["end"]);
                if (start.IsAlmostEqualTo(end)) throw new ToolFailure("Начало и конец участка совпадают.");
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var entry = new JObject
                {
                    ["kind"] = kind,
                    ["start"] = item["start"].DeepClone(),
                    ["end"] = item["end"].DeepClone(),
                    ["levelId"] = IdValue(level.Id),
                };
                ElementType type;
                if (kind == "duct")
                {
                    type = ResolveType(doc, item, typeof(DuctType), allowDefault: true, what: "тип воздуховода");
                    entry["typeId"] = IdValue(type.Id);
                    var systemType = (Str(item, "systemTypeId") != null || !string.IsNullOrWhiteSpace(Str(item, "systemTypeName")))
                        ? ResolveType(doc, item, typeof(MechanicalSystemType), allowDefault: true, typeNameField: "systemTypeName", typeIdField: "systemTypeId", what: "тип механической системы")
                        : new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<ElementType>().FirstOrDefault();
                    if (systemType == null) throw new ToolFailure("В проекте нет типа механической системы.");
                    entry["systemTypeId"] = IdValue(systemType.Id);
                    if (OptNum(item, "width").HasValue) entry["width"] = OptNum(item, "width").Value;
                    if (OptNum(item, "height").HasValue) entry["height"] = OptNum(item, "height").Value;
                }
                else if (kind == "pipe")
                {
                    type = ResolveType(doc, item, typeof(PipeType), allowDefault: true, what: "тип трубы");
                    entry["typeId"] = IdValue(type.Id);
                    var systemType = (Str(item, "systemTypeId") != null || !string.IsNullOrWhiteSpace(Str(item, "systemTypeName")))
                        ? ResolveType(doc, item, typeof(PipingSystemType), allowDefault: true, typeNameField: "systemTypeName", typeIdField: "systemTypeId", what: "тип трубопроводной системы")
                        : new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>().FirstOrDefault();
                    if (systemType == null) throw new ToolFailure("В проекте нет типа трубопроводной системы.");
                    entry["systemTypeId"] = IdValue(systemType.Id);
                    if (OptNum(item, "diameter").HasValue) entry["diameter"] = OptNum(item, "diameter").Value;
                }
                else if (kind == "conduit")
                {
                    type = ResolveType(doc, item, typeof(ConduitType), allowDefault: true, what: "тип лотка");
                    entry["typeId"] = IdValue(type.Id);
                    if (OptNum(item, "diameter").HasValue) entry["diameter"] = OptNum(item, "diameter").Value;
                }
                else
                {
                    type = ResolveType(doc, item, typeof(CableTrayType), allowDefault: true, what: "тип кабельного лотка");
                    entry["typeId"] = IdValue(type.Id);
                    if (OptNum(item, "width").HasValue) entry["width"] = OptNum(item, "width").Value;
                    if (OptNum(item, "height").HasValue) entry["height"] = OptNum(item, "height").Value;
                }
                payloadItems.Add(entry);
                lines.Add(kind + ": " + (type.Name ?? "") + " на уровне " + level.Name + ", " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None) + " мм");
            }
            return Plan("Создать участки инженерных сетей: " + payloadItems.Count, lines.Take(20), new JObject { ["runs"] = payloadItems });
        }

        private JObject ApplyCreateMepRuns(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["runs"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание инженерных сетей", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var kind = (string)item["kind"];
                        var start = ToXyz(item["start"]);
                        var end = ToXyz(item["end"]);
                        var levelId = MakeId((long)item["levelId"]);
                        var typeId = MakeId((long)item["typeId"]);
                        Element element;
                        if (kind == "duct")
                            element = Duct.Create(doc, MakeId((long)item["systemTypeId"]), typeId, levelId, start, end);
                        else if (kind == "pipe")
                            element = Pipe.Create(doc, MakeId((long)item["systemTypeId"]), typeId, levelId, start, end);
                        else if (kind == "conduit")
                            element = Conduit.Create(doc, typeId, start, end, levelId);
                        else
                            element = CableTray.Create(doc, typeId, start, end, levelId);
                        if (element == null)
                        {
                            problems.Add(new JObject { ["kind"] = kind, ["reason"] = "Revit не создал участок" });
                            continue;
                        }
                        if (item["diameter"] != null)
                        {
                            var bip = kind == "pipe" ? BuiltInParameter.RBS_PIPE_DIAMETER_PARAM : BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM;
                            var p = element.get_Parameter(bip);
                            if (p != null && !p.IsReadOnly)
                                p.Set(FromMm((double)item["diameter"]));
                            else
                                problems.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "не удалось задать диаметр: параметр недоступен" });
                        }
                        if (item["width"] != null || item["height"] != null)
                        {
                            if (item["width"] != null)
                            {
                                var bip = kind == "duct" ? BuiltInParameter.RBS_CURVE_WIDTH_PARAM : BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM;
                                var p = element.get_Parameter(bip);
                                if (p != null && !p.IsReadOnly) p.Set(FromMm((double)item["width"]));
                            }
                            if (item["height"] != null)
                            {
                                var bip = kind == "duct" ? BuiltInParameter.RBS_CURVE_HEIGHT_PARAM : BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM;
                                var p = element.get_Parameter(bip);
                                if (p != null && !p.IsReadOnly) p.Set(FromMm((double)item["height"]));
                            }
                        }
                        created.Add(new JObject { ["id"] = IdValue(element.Id), ["kind"] = kind });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["kind"] = item["kind"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- connect_mep_elements ----

        private static List<Connector> ConnectorsOf(Element element)
        {
            var list = new List<Connector>();
            var manager = ConnectorManagerOf(element);
            if (manager == null)
                return list;
            try
            {
                foreach (Connector connector in manager.Connectors)
                    list.Add(connector);
            }
            catch (Exception)
            {
            }
            return list;
        }

        private static Connector FindConnector(Element element, int? id)
        {
            var connectors = ConnectorsOf(element);
            if (id.HasValue)
                return connectors.FirstOrDefault(c => c.Id == id.Value);
            return connectors.FirstOrDefault();
        }

        private RevitWritePlan PrepareConnectMepElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "connections").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы соединения (connections).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var idA = OptLong(item, "elementId");
                var idB = OptLong(item, "otherElementId");
                if (!idA.HasValue || !idB.HasValue) throw new ToolFailure("В соединении должны быть elementId и otherElementId.");
                var a = GetElement(doc, idA.Value);
                var b = GetElement(doc, idB.Value);
                var connectorsA = ConnectorsOf(a);
                var connectorsB = ConnectorsOf(b);
                if (connectorsA.Count == 0 || connectorsB.Count == 0)
                    throw new ToolFailure("У элемента " + (connectorsA.Count == 0 ? idA.Value : idB.Value) + " нет соединителей MEP.");
                Connector ca = null, cb = null;
                var caId = OptInt(item, "connectorId");
                var cbId = OptInt(item, "otherConnectorId");
                if (caId.HasValue) ca = connectorsA.FirstOrDefault(c => c.Id == caId.Value);
                if (cbId.HasValue) cb = connectorsB.FirstOrDefault(c => c.Id == cbId.Value);
                if (!caId.HasValue || !cbId.HasValue)
                {
                    var best = double.MaxValue;
                    foreach (var x in connectorsA.Where(c => ca == null || c.Id == ca.Id))
                    {
                        foreach (var y in connectorsB.Where(c => cb == null || c.Id == cb.Id))
                        {
                            if (x.Domain != y.Domain) continue;
                            var d = x.Origin.DistanceTo(y.Origin);
                            if (d < best) { best = d; ca = x; cb = y; }
                        }
                    }
                }
                if (ca == null || cb == null)
                    throw new ToolFailure("Не найдена подходящая пара соединителей для элементов " + idA.Value + " и " + idB.Value + ".");
                payloadItems.Add(new JObject
                {
                    ["elementIdA"] = idA.Value,
                    ["connectorIdA"] = ca.Id,
                    ["elementIdB"] = idB.Value,
                    ["connectorIdB"] = cb.Id,
                });
                lines.Add(DescribeElement(doc, a) + " (соединитель " + ca.Id + ", " + ca.Domain + ") ↔ " + DescribeElement(doc, b) + " (соединитель " + cb.Id + ", " + cb.Domain + ")");
            }
            return Plan("Соединить элементы MEP: " + payloadItems.Count, lines.Take(20), new JObject { ["connections"] = payloadItems });
        }

        private JObject ApplyConnectMepElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["connections"] as JArray) ?? new JArray();
            var applied = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: соединение элементов MEP", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var a = doc.GetElement(MakeId((long)item["elementIdA"]));
                        var b = doc.GetElement(MakeId((long)item["elementIdB"]));
                        var ca = FindConnector(a, (int)item["connectorIdA"]);
                        var cb = FindConnector(b, (int)item["connectorIdB"]);
                        if (ca == null || cb == null) { problems.Add(new JObject { ["reason"] = "соединитель не найден" }); continue; }
                        ca.ConnectTo(cb);
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied > 0, ["connected"] = applied };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_links / delete_cad_imports ----

        private RevitWritePlan PrepareManageLinks(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action");
            var lines = new List<string>();
            var payload = new JObject { ["action"] = action };
            if (action == "linkRevit" || action == "linkCad" || action == "importCad")
            {
                var path = RequiredStr(args, "path");
                if (!File.Exists(path)) throw new ToolFailure("Файл для связи не найден: " + path);
                payload["path"] = path;
                if (action != "linkRevit")
                {
                    var view = ResolveView(doc, args);
                    if (view == null) throw new ToolFailure("Нет вида для размещения CAD.");
                    payload["viewId"] = IdValue(view.Id);
                    lines.Add("Вид для размещения: «" + view.Name + "»");
                }
                lines.Insert(0, (action == "linkRevit" ? "Связать модель Revit: " : action == "linkCad" ? "Связать CAD: " : "Импортировать CAD: ") + path);
            }
            else if (action == "unload" || action == "reload" || action == "pin" || action == "unpin" || action == "remove")
            {
                var ids = RequiredIds(args);
                var elements = ResolveElements(doc, ids, false);
                if (elements.Count == 0) throw new ToolFailure("Указанные элементы связей не найдены.");
                payload["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id)));
                lines.Add("Связи: " + string.Join(", ", elements.Take(8).Select(e => "#" + IdValue(e.Id) + " " + (e.Name ?? ""))) + (elements.Count > 8 ? " …" : ""));
                var verb = action == "unload" ? "Выгрузить" : action == "reload" ? "Загрузить" : action == "pin" ? "Закрепить" : action == "unpin" ? "Открепить" : "Удалить";
                lines.Insert(0, verb + " связей: " + elements.Count);
            }
            else
                throw new ToolFailure("action должен быть linkRevit, linkCad, importCad, unload, reload, pin, unpin или remove.");
            return Plan("Связи: " + action, lines, payload);
        }

        private JObject ApplyManageLinks(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var result = new JObject { ["applied"] = true, ["action"] = action };
            List<string> warnings;
            if (action == "linkRevit" || action == "linkCad" || action == "importCad")
            {
                InTransaction(doc, "RevitIntelligentChat: добавление связи", () =>
                {
                    var path = (string)payload["path"];
                    if (action == "linkRevit")
                    {
                        var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
                        var linkOptions = new RevitLinkOptions(false);
                        var loadResult = RevitLinkType.Create(doc, modelPath, linkOptions);
                        if (loadResult == null || loadResult.ElementId == null || loadResult.ElementId == ElementId.InvalidElementId)
                            throw new ToolFailure("Revit не создал связь Revit из файла " + path + ".");
                        var instance = RevitLinkInstance.Create(doc, loadResult.ElementId);
                        result["linkTypeId"] = IdValue(loadResult.ElementId);
                        if (instance != null) result["instanceId"] = IdValue(instance.Id);
                    }
                    else
                    {
                        var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                        if (view == null) throw new ToolFailure("Вид для размещения CAD не найден.");
                        var options = new DWGImportOptions { Placement = ImportPlacement.Origin };
                        ElementId createdId;
                        bool ok = action == "linkCad" ? doc.Link(path, options, view, out createdId) : doc.Import(path, options, view, out createdId);
                        if (!ok || createdId == null || createdId == ElementId.InvalidElementId)
                            throw new ToolFailure("Revit не " + (action == "linkCad" ? "создал связь" : "импортировал") + " CAD из файла " + path + ".");
                        result["elementId"] = IdValue(createdId);
                    }
                    return 0;
                }, out warnings);
            }
            else
            {
                InTransaction(doc, "RevitIntelligentChat: управление связями", () =>
                {
                    foreach (var id in Ids(payload, "elementIds"))
                    {
                        var element = doc.GetElement(MakeId(id));
                        if (element == null) continue;
                        if (action == "unload" || action == "reload")
                        {
                            var type = element as RevitLinkType ?? doc.GetElement(element.GetTypeId()) as RevitLinkType;
                            if (type == null) continue;
                            if (action == "unload")
                                type.Unload(null);
                            else
                                type.Reload();
                        }
                        else if (action == "pin" || action == "unpin")
                            element.Pinned = action == "pin";
                        else if (action == "remove")
                        {
                            var deleted = doc.Delete(element.Id);
                            if (deleted != null) result["deletedCount"] = (int?)result["deletedCount"] + deleted.Count;
                        }
                    }
                    return 0;
                }, out warnings);
            }
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareDeleteCadImports(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var includeLinks = Bool(args, "includeLinks", false);
            var ids = new List<long>();
            foreach (ImportInstance import in new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>())
            {
                if (!includeLinks && import.IsLinked)
                    continue;
                ids.Add(IdValue(import.Id));
            }
            if (ids.Count == 0)
                return Plan("Удалить импортированный CAD", new[] { "Импортированных CAD-элементов не найдено." }, new JObject(), "В модели нет импортированных CAD-элементов" + (includeLinks ? "." : " (связи CAD не учитывались: includeLinks=false)."));
            var lines = new List<string>
            {
                "Будет удалено элементов CAD: " + ids.Count + (includeLinks ? " (включая связи CAD)" : " (только импорт, без связей CAD)"),
            };
            if (ids.Count > 0) lines.Add("Первые id: " + string.Join(", ", ids.Take(10)));
            return Plan("Удалить импортированный CAD: " + ids.Count, lines, new JObject { ["elementIds"] = ToJArray(ids) });
        }

        private JObject ApplyDeleteCadImports(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            List<string> warnings;
            ICollection<ElementId> deleted = null;
            InTransaction(doc, "RevitIntelligentChat: удаление импортированного CAD", () =>
            {
                deleted = doc.Delete(ids);
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["deletedCount"] = deleted != null ? deleted.Count : ids.Count };
            AddWarnings(result, warnings);
            return result;
        }
    }
}

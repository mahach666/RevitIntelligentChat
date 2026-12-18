using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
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
        private sealed class DuplicateExactPipeSegmentHandler : IDuplicateTypeNamesHandler
        {
            public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) { return DuplicateTypeAction.Abort; }
        }

        // ---- get_mep_system_types ----

        private RevitReadResult GetMepSystemTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var kind = (Str(args, "kind") ?? "all").Trim().ToLowerInvariant();
            if (kind != "all" && kind != "pipe" && kind != "duct")
                throw new ToolFailure("kind must be all, pipe, or duct.");
            var nameFilter = Str(args, "name");
            var types = new JArray();
            void Add(MEPSystemType st, string k)
            {
                if (!string.IsNullOrWhiteSpace(nameFilter) && (st.Name ?? "").IndexOf(nameFilter.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                    return;
                var obj = new JObject
                {
                    ["id"] = IdValue(st.Id),
                    ["kind"] = k,
                    ["name"] = st.Name ?? "",
                    ["class"] = st.GetType().Name,
                };
                try { obj["classification"] = st.SystemClassification.ToString(); } catch (Exception) { obj["classification"] = ""; }
                try { obj["abbreviation"] = st.Abbreviation ?? ""; } catch (Exception) { obj["abbreviation"] = ""; }
                types.Add(obj);
            }
            if (kind == "all" || kind == "pipe")
                foreach (PipingSystemType st in new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>().OrderBy(t => t.Name ?? ""))
                    Add(st, "pipe");
            if (kind == "all" || kind == "duct")
                foreach (MechanicalSystemType st in new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<MechanicalSystemType>().OrderBy(t => t.Name ?? ""))
                    Add(st, "duct");
            return RevitReadResult.FromJson(new JObject { ["types"] = types });
        }

        // ---- manage_mep_system_types ----

        private static ElementType ResolveSystemType(Document doc, string kind, JObject args, bool required)
        {
            var typeId = OptLong(args, "typeId");
            if (typeId.HasValue)
            {
                var element = doc.GetElement(MakeId(typeId.Value));
                var ok = kind == "pipe" ? element is PipingSystemType : element is MechanicalSystemType;
                if (!ok)
                    throw new ToolFailure("Element " + typeId.Value + " is not a " + kind + " system type.");
                return element as ElementType;
            }
            var name = Str(args, "typeName");
            if (!string.IsNullOrWhiteSpace(name))
            {
                var all = kind == "pipe"
                    ? new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>().ToList()
                    : new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<ElementType>().ToList();
                var trimmed = name.Trim();
                var exact = all.Where(t => string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count == 1) return exact[0];
                if (exact.Count > 1) throw new ToolFailure("System type name \"" + trimmed + "\" is ambiguous: " + string.Join(", ", exact.Take(8).Select(t => (t.Name ?? "") + "#" + IdValue(t.Id))));
                var partial = all.Where(t => (t.Name ?? "").IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (partial.Count == 1) return partial[0];
                if (partial.Count > 1) throw new ToolFailure("System type name \"" + trimmed + "\" is ambiguous: " + string.Join(", ", partial.Take(8).Select(t => (t.Name ?? "") + "#" + IdValue(t.Id))));
                throw new ToolFailure("System type \"" + trimmed + "\" was not found. Available: " + string.Join(", ", all.Take(12).Select(t => (t.Name ?? "") + "#" + IdValue(t.Id))));
            }
            if (required)
                throw new ToolFailure("Specify typeId or typeName of the " + kind + " system type.");
            return null;
        }

        private RevitWritePlan PrepareManageMepSystemTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim().ToLowerInvariant();
            var kind = RequiredStr(args, "kind").Trim().ToLowerInvariant();
            if (kind != "pipe" && kind != "duct")
                throw new ToolFailure("kind must be pipe or duct.");
            var payload = new JObject { ["action"] = action, ["kind"] = kind };
            var lines = new List<string>();
            if (action == "create")
            {
                var clsText = RequiredStr(args, "classification").Trim();
                MEPSystemClassification classification;
                if (!Enum.TryParse(clsText, true, out classification))
                    throw new ToolFailure("Unknown MEPSystemClassification \"" + clsText + "\". Use values like DomesticColdWater, DomesticHotWater, Sanitary, SupplyHydronic, ReturnHydronic, SupplyAir, ReturnAir, ExhaustAir.");
                var name = RequiredStr(args, "name").Trim();
                var abbreviation = (Str(args, "abbreviation") ?? "").Trim();
                var existing = kind == "pipe"
                    ? new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>().Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                    : new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<ElementType>().Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (existing)
                    throw new ToolFailure("A " + kind + " system type named \"" + name + "\" already exists.");
                payload["classification"] = classification.ToString();
                payload["name"] = name;
                if (!string.IsNullOrEmpty(abbreviation)) payload["abbreviation"] = abbreviation;
                lines.Add("Create " + kind + " system type \"" + name + "\" (" + classification + ")" + (abbreviation.Length > 0 ? ", abbreviation " + abbreviation : ""));
                return Plan("Create MEP system type", lines, payload);
            }
            if (action == "duplicate")
            {
                var source = ResolveSystemType(doc, kind, args, true);
                var newName = RequiredStr(args, "newName").Trim();
                var abbreviation = Str(args, "abbreviation");
                payload["sourceTypeId"] = IdValue(source.Id);
                payload["newName"] = newName;
                if (!string.IsNullOrWhiteSpace(abbreviation)) payload["abbreviation"] = abbreviation.Trim();
                lines.Add("Duplicate " + kind + " system type \"" + (source.Name ?? "") + "\"#" + IdValue(source.Id) + " as \"" + newName + "\"");
                return Plan("Duplicate MEP system type", lines, payload);
            }
            if (action == "update")
            {
                var target = ResolveSystemType(doc, kind, args, true);
                var abbreviation = (Str(args, "abbreviation") ?? "").Trim();
                payload["typeId"] = IdValue(target.Id);
                payload["abbreviation"] = abbreviation;
                lines.Add("Update " + kind + " system type \"" + (target.Name ?? "") + "\"#" + IdValue(target.Id) + ": abbreviation \"" + abbreviation + "\"");
                return Plan("Update MEP system type", lines, payload);
            }
            if (action == "delete")
            {
                var target = ResolveSystemType(doc, kind, args, true);
                payload["typeId"] = IdValue(target.Id);
                lines.Add("Delete " + kind + " system type \"" + (target.Name ?? "") + "\"#" + IdValue(target.Id) + " (only if unused)");
                return Plan("Delete MEP system type", lines, payload);
            }
            throw new ToolFailure("action must be create, duplicate, update, or delete.");
        }

        private JObject ApplyManageMepSystemTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var kind = (string)payload["kind"];
            var result = new JObject { ["applied"] = true, ["action"] = action, ["kind"] = kind };
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: manage MEP system types", () =>
            {
                if (action == "create")
                {
                    var classification = (MEPSystemClassification)Enum.Parse(typeof(MEPSystemClassification), (string)payload["classification"], true);
                    var name = (string)payload["name"];
                    MEPSystemType created;
                    try
                    {
                        created = kind == "pipe"
                            ? PipingSystemType.Create(doc, classification, name)
                            : MechanicalSystemType.Create(doc, classification, name);
                    }
                    catch (Exception ex) { throw new ToolFailure("Revit could not create the " + kind + " system type \"" + name + "\": " + ex.Message); }
                    if (created == null)
                        throw new ToolFailure("Revit did not create the " + kind + " system type \"" + name + "\".");
                    if (payload["abbreviation"] != null)
                    {
                        try { created.Abbreviation = (string)payload["abbreviation"]; }
                        catch (Exception ex) { throw new ToolFailure("System type was created, but abbreviation could not be set: " + ex.Message); }
                    }
                    result["typeId"] = IdValue(created.Id);
                    result["name"] = created.Name ?? "";
                    result["classification"] = created.SystemClassification.ToString();
                    if (payload["abbreviation"] != null) result["abbreviation"] = created.Abbreviation ?? "";
                    return 0;
                }
                if (action == "duplicate")
                {
                    var source = doc.GetElement(MakeId((long)payload["sourceTypeId"])) as MEPSystemType;
                    if (source == null) throw new ToolFailure("Source " + kind + " system type was not found.");
                    ElementType duplicate;
                    try { duplicate = source.Duplicate((string)payload["newName"]); }
                    catch (Exception ex) { throw new ToolFailure("Revit could not duplicate the " + kind + " system type: " + ex.Message); }
                    if (duplicate == null) throw new ToolFailure("Revit did not duplicate the " + kind + " system type.");
                    var dup = duplicate as MEPSystemType;
                    if (dup == null) throw new ToolFailure("Duplicated element is not an MEP system type.");
                    if (payload["abbreviation"] != null)
                    {
                        try { dup.Abbreviation = (string)payload["abbreviation"]; }
                        catch (Exception ex) { throw new ToolFailure("Duplicated type created, but abbreviation could not be set: " + ex.Message); }
                    }
                    result["typeId"] = IdValue(dup.Id);
                    result["name"] = dup.Name ?? "";
                    result["sourceTypeId"] = IdValue(source.Id);
                    result["classification"] = dup.SystemClassification.ToString();
                    result["abbreviation"] = dup.Abbreviation ?? "";
                    return 0;
                }
                if (action == "update")
                {
                    var target = doc.GetElement(MakeId((long)payload["typeId"])) as MEPSystemType;
                    if (target == null) throw new ToolFailure("Target " + kind + " system type was not found.");
                    try { target.Abbreviation = (string)payload["abbreviation"]; }
                    catch (Exception ex) { throw new ToolFailure("Revit could not update the abbreviation: " + ex.Message); }
                    result["typeId"] = IdValue(target.Id);
                    result["name"] = target.Name ?? "";
                    result["abbreviation"] = target.Abbreviation ?? "";
                    return 0;
                }
                if (action == "delete")
                {
                    var typeId = MakeId((long)payload["typeId"]);
                    var target = doc.GetElement(typeId);
                    if (target == null) throw new ToolFailure("Target " + kind + " system type was not found.");
                    var instances = 0;
                    foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                    {
                        if (e.GetTypeId() == typeId) instances++;
                    }
                    if (instances > 0)
                        throw new ToolFailure("Cannot delete " + kind + " system type \"" + (target.Name ?? "") + "\": " + instances + " instance(s) use it.");
                    try { doc.Delete(typeId); }
                    catch (Exception ex) { throw new ToolFailure("Revit could not delete the system type: " + ex.Message); }
                    result["typeId"] = IdValue(typeId);
                    result["deleted"] = true;
                    return 0;
                }
                throw new ToolFailure("Unknown action.");
            }, out warnings, deleteAllWarnings: true);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_pipe_segments ----

        private RevitWritePlan PrepareManagePipeSegments(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim().ToLowerInvariant();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (action == "create")
            {
                var items = Objects(args, "segments").ToList();
                if (items.Count == 0)
                    throw new ToolFailure("No segments specified (segments).");
                var entries = new JArray();
                foreach (var item in items)
                {
                    var materialName = RequiredStr(item, "materialName").Trim();
                    var scheduleName = RequiredStr(item, "scheduleName").Trim();
                    var sizes = ParseSegmentSizes(Objects(item, "sizes").ToList(), materialName + " - " + scheduleName);
                    entries.Add(new JObject { ["materialName"] = materialName, ["scheduleName"] = scheduleName, ["sizes"] = sizes });
                    lines.Add("Pipe segment \"" + materialName + " - " + scheduleName + "\": " + sizes.Count + " size(s)");
                }
                payload["segments"] = entries;
                return Plan("Create pipe segments: " + entries.Count, lines.Take(25), payload);
            }
            if (action == "duplicate")
            {
                PipeSegment source = null;
                var sourceId = OptLong(args, "sourceSegmentId") ?? OptLong(args, "segmentId");
                var sourceName = Str(args, "sourceSegmentName");
                if (string.IsNullOrWhiteSpace(sourceName)) sourceName = Str(args, "segmentName");
                if (sourceId.HasValue) source = doc.GetElement(MakeId(sourceId.Value)) as PipeSegment;
                if (source == null && !string.IsNullOrWhiteSpace(sourceName))
                    source = new FilteredElementCollector(doc).OfClass(typeof(PipeSegment)).Cast<PipeSegment>().FirstOrDefault(s => string.Equals(s.Name, sourceName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (source == null) throw new ToolFailure("Source pipe segment was not found (sourceSegmentId or sourceSegmentName).");
                var sourceNameText = source.Name ?? "";
                var sep = sourceNameText.IndexOf(" - ", StringComparison.Ordinal);
                if (sep <= 0) throw new ToolFailure("Cannot derive material and schedule names from segment name \"" + sourceNameText + "\".");
                var materialName = sourceNameText.Substring(0, sep);
                var scheduleName = sourceNameText.Substring(sep + 3);
                var sizeItems = Objects(args, "sizes").ToList();
                JArray sizes;
                if (sizeItems.Count > 0) sizes = ParseSegmentSizes(sizeItems, sourceNameText);
                else
                {
                    sizes = new JArray();
                    foreach (var sz in source.GetSizes())
                    {
                        sizes.Add(new JObject
                        {
                            ["nominalMm"] = Round(sz.NominalDiameter * 304.8, 4),
                            ["innerMm"] = Round(sz.InnerDiameter * 304.8, 4),
                            ["outerMm"] = Round(sz.OuterDiameter * 304.8, 4),
                            ["usedInSizeLists"] = sz.UsedInSizeLists,
                            ["usedInSizing"] = sz.UsedInSizing,
                        });
                    }
                }
                var desiredName = Str(args, "newName");
                if (string.IsNullOrWhiteSpace(desiredName)) desiredName = sourceNameText;
                payload["sourceSegmentId"] = IdValue(source.Id);
                payload["materialName"] = materialName;
                payload["scheduleName"] = scheduleName;
                payload["segmentName"] = desiredName.Trim();
                payload["sizes"] = sizes;
                lines.Add("Duplicate pipe segment \"" + sourceNameText + "\" #" + IdValue(source.Id) + " as \"" + desiredName.Trim() + "\" with " + sizes.Count + " size(s) (new PipeScheduleType copy, same name)");
                return Plan("Duplicate pipe segment", lines, payload);
            }
            if (action == "delete")
            {
                var segmentId = OptLong(args, "segmentId");
                var segmentName = Str(args, "segmentName");
                if (!segmentId.HasValue && string.IsNullOrWhiteSpace(segmentName))
                    throw new ToolFailure("delete requires segmentId or segmentName.");
                PipeSegment segment = null;
                if (segmentId.HasValue)
                    segment = doc.GetElement(MakeId(segmentId.Value)) as PipeSegment;
                if (segment == null && !string.IsNullOrWhiteSpace(segmentName))
                    segment = new FilteredElementCollector(doc).OfClass(typeof(PipeSegment)).Cast<PipeSegment>().FirstOrDefault(s => string.Equals(s.Name, segmentName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (segment == null)
                    throw new ToolFailure("Pipe segment was not found.");
                payload["segmentId"] = IdValue(segment.Id);
                lines.Add("Delete pipe segment \"" + (segment.Name ?? "") + "\"#" + IdValue(segment.Id));
                return Plan("Delete pipe segment", lines, payload);
            }
            throw new ToolFailure("action must be create, duplicate or delete.");
        }

        private JArray ParseSegmentSizes(List<JObject> sizeItems, string label)
        {
            if (sizeItems.Count == 0) throw new ToolFailure("Segment " + label + " has no sizes.");
            var sizes = new JArray();
            var seenNominal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var size in sizeItems)
            {
                var nominal = OptNum(size, "nominalMm");
                if (!nominal.HasValue || nominal.Value <= 0)
                    throw new ToolFailure("Each size requires a positive nominalMm.");
                var key = Round(nominal.Value, 4).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!seenNominal.Add(key))
                    throw new ToolFailure("Duplicate nominal size " + nominal.Value + " mm in segment " + label + ".");
                var inner = OptNum(size, "innerDiameterMm") ?? nominal.Value;
                var outer = OptNum(size, "outerDiameterMm") ?? nominal.Value;
                if (inner <= 0 || outer <= 0)
                    throw new ToolFailure("innerDiameterMm and outerDiameterMm must be positive.");
                if (inner > outer)
                    throw new ToolFailure("Size " + nominal.Value + " mm: innerDiameterMm cannot exceed outerDiameterMm.");
                sizes.Add(new JObject
                {
                    ["nominalMm"] = nominal.Value,
                    ["innerMm"] = inner,
                    ["outerMm"] = outer,
                    ["usedInSizeLists"] = size["usedInSizeLists"] != null ? (bool)size["usedInSizeLists"] : true,
                    ["usedInSizing"] = size["usedInSizing"] != null ? (bool)size["usedInSizing"] : true,
                });
            }
            return sizes;
        }

        private JObject ApplyManagePipeSegments(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var result = new JObject { ["applied"] = true, ["action"] = action };
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: manage pipe segments", () =>
            {
                if (action == "create")
                {
                    var materials = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().ToList();
                    var schedules = new FilteredElementCollector(doc).OfClass(typeof(PipeScheduleType)).Cast<PipeScheduleType>().ToList();
                    var existingSegments = new FilteredElementCollector(doc).OfClass(typeof(PipeSegment)).Cast<PipeSegment>().ToList();
                    var created = new JArray();
                    var problems = new JArray();
                    foreach (JObject entry in (payload["segments"] as JArray) ?? new JArray())
                    {
                        var materialName = (string)entry["materialName"];
                        var scheduleName = (string)entry["scheduleName"];
                        var expectedName = materialName + " - " + scheduleName;
                        var existing = existingSegments.FirstOrDefault(s => string.Equals(s.Name, expectedName, StringComparison.OrdinalIgnoreCase));
                        if (existing != null)
                        {
                            problems.Add(new JObject { ["segment"] = expectedName, ["reason"] = "Pipe segment already exists", ["id"] = IdValue(existing.Id) });
                            continue;
                        }
                        try
                        {
                            var material = materials.FirstOrDefault(m => string.Equals(m.Name, materialName, StringComparison.OrdinalIgnoreCase));
                            ElementId materialId;
                            if (material == null)
                            {
                                materialId = Material.Create(doc, materialName);
                                material = doc.GetElement(materialId) as Material;
                                if (material != null) materials.Add(material);
                            }
                            else materialId = material.Id;
                            if (materialId == null || materialId == ElementId.InvalidElementId)
                                throw new ToolFailure("Could not create material \"" + materialName + "\".");
                            var schedule = schedules.FirstOrDefault(s => string.Equals(s.Name, scheduleName, StringComparison.OrdinalIgnoreCase));
                            ElementId scheduleId;
                            if (schedule == null)
                            {
                                schedule = PipeScheduleType.Create(doc, scheduleName);
                                if (schedule == null) throw new ToolFailure("Could not create pipe schedule type \"" + scheduleName + "\".");
                                schedules.Add(schedule);
                            }
                            scheduleId = schedule.Id;
                            var sizes = BuildMePSizes((JArray)entry["sizes"]);
                            var segment = PipeSegment.Create(doc, materialId, scheduleId, sizes);
                            if (segment == null)
                                throw new ToolFailure("Revit did not create the pipe segment.");
                            created.Add(new JObject
                            {
                                ["id"] = IdValue(segment.Id),
                                ["name"] = segment.Name ?? "",
                                ["materialId"] = IdValue(materialId),
                                ["scheduleTypeId"] = IdValue(scheduleId),
                                ["sizes"] = sizes.Count,
                            });
                            existingSegments.Add(segment);
                        }
                        catch (Exception ex)
                        {
                            problems.Add(new JObject { ["segment"] = expectedName, ["reason"] = ex.Message });
                        }
                    }
                    result["created"] = created;
                    result["applied"] = created.Count > 0;
                    if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
                    return 0;
                }
                if (action == "duplicate")
                {
                    var sourceId = (long)payload["sourceSegmentId"];
                    var source = doc.GetElement(MakeId(sourceId)) as PipeSegment;
                    if (source == null) throw new ToolFailure("Source pipe segment was not found.");
                    var materialName = (string)payload["materialName"];
                    var material = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().FirstOrDefault(m => string.Equals(m.Name, materialName, StringComparison.OrdinalIgnoreCase));
                    if (material == null) throw new ToolFailure("Material \"" + materialName + "\" was not found.");
                    var desiredName = (string)payload["segmentName"];
                    if (string.Equals(desiredName, source.Name ?? "", StringComparison.Ordinal))
                    {
                        var copyOptions = new CopyPasteOptions();
                        copyOptions.SetDuplicateTypeNamesHandler(new DuplicateExactPipeSegmentHandler());
                        var copiedIds = ElementTransformUtils.CopyElements(doc, new ElementId[] { source.Id }, doc, Transform.Identity, copyOptions);
                        PipeSegment copied = null;
                        if (copiedIds != null)
                            foreach (var copiedId in copiedIds)
                            {
                                copied = doc.GetElement(copiedId) as PipeSegment;
                                if (copied != null) break;
                            }
                        if (copied == null) throw new ToolFailure("Revit did not copy the pipe segment.");
                        var actualCopiedName = copied.Name ?? "";
                        result["created"] = new JObject
                        {
                            ["id"] = IdValue(copied.Id),
                            ["name"] = actualCopiedName,
                            ["requestedName"] = desiredName,
                            ["nameMatched"] = string.Equals(actualCopiedName, desiredName, StringComparison.Ordinal),
                            ["materialId"] = IdValue(material.Id),
                            ["scheduleTypeId"] = IdValue(copied.ScheduleTypeId),
                            ["sourceSegmentId"] = sourceId,
                            ["sizes"] = ((JArray)payload["sizes"]).Count,
                            ["exactNameCopy"] = true,
                        };
                        result["applied"] = true;
                        return 0;
                    }
                    var sourcePst = doc.GetElement(source.ScheduleTypeId) as PipeScheduleType;
                    if (sourcePst == null) throw new ToolFailure("Source pipe schedule type was not found.");
                    PipeScheduleType dupPst = null;
                    try { dupPst = sourcePst.Duplicate(sourcePst.Name) as PipeScheduleType; }
                    catch (Exception ex) { throw new ToolFailure("Could not duplicate pipe schedule type \"" + (sourcePst.Name ?? "") + "\": " + ex.Message); }
                    if (dupPst == null) throw new ToolFailure("Revit did not duplicate the pipe schedule type.");
                    var sizes = BuildMePSizes((JArray)payload["sizes"]);
                    var segment = PipeSegment.Create(doc, material.Id, dupPst.Id, sizes);
                    if (segment == null) throw new ToolFailure("Revit did not create the duplicate pipe segment.");
                    var actualName = segment.Name ?? "";
                    if (!string.Equals(actualName, desiredName, StringComparison.Ordinal))
                    {
                        try { segment.Name = desiredName; actualName = segment.Name ?? ""; }
                        catch (Exception) { }
                    }
                    result["created"] = new JObject
                    {
                        ["id"] = IdValue(segment.Id),
                        ["name"] = actualName,
                        ["requestedName"] = desiredName,
                        ["nameMatched"] = string.Equals(actualName, desiredName, StringComparison.Ordinal),
                        ["materialId"] = IdValue(material.Id),
                        ["scheduleTypeId"] = IdValue(dupPst.Id),
                        ["sourceSegmentId"] = sourceId,
                        ["sizes"] = sizes.Count,
                    };
                    result["applied"] = true;
                    return 0;
                }
                if (action == "delete")
                {
                    var id = MakeId((long)payload["segmentId"]);
                    try { doc.Delete(id); }
                    catch (Exception ex) { throw new ToolFailure("Revit could not delete the pipe segment: " + ex.Message); }
                    result["segmentId"] = IdValue(id);
                    result["deleted"] = true;
                    return 0;
                }
                throw new ToolFailure("Unknown action.");
            }, out warnings, deleteAllWarnings: true);
            AddWarnings(result, warnings);
            return result;
        }

        private static List<MEPSize> BuildMePSizes(JArray sizes)
        {
            var list = new List<MEPSize>();
            foreach (JObject sz in sizes)
            {
                list.Add(new MEPSize(
                    FromMm((double)sz["nominalMm"]),
                    FromMm((double)sz["innerMm"]),
                    FromMm((double)sz["outerMm"]),
                    sz["usedInSizeLists"] != null && (bool)sz["usedInSizeLists"],
                    sz["usedInSizing"] != null && (bool)sz["usedInSizing"]));
            }
            return list;
        }

        // ---- connect_mep_by_proximity ----

        private RevitWritePlan PrepareConnectMepByProximity(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var tolerance = OptNum(args, "toleranceMm") ?? 1.0;
            if (tolerance <= 0 || tolerance > 100)
                throw new ToolFailure("toleranceMm must be between 0 and 100 mm.");
            var ids = Ids(args, "elementIds");
            var elements = new List<Element>();
            if (ids.Count > 0)
            {
                elements = ResolveElements(doc, ids, false);
            }
            else
            {
                var cats = new[]
                {
                    BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory,
                    BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_DuctCurves,
                    BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctTerminal,
                    BuiltInCategory.OST_FlexPipeCurves, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_Sprinklers,
                };
                var seen = new HashSet<long>();
                foreach (var cat in cats)
                {
                    foreach (Element e in new FilteredElementCollector(doc).OfCategory(cat).WhereElementIsNotElementType())
                    {
                        if (seen.Add(IdValue(e.Id))) elements.Add(e);
                    }
                }
            }
            if (elements.Count == 0)
                throw new ToolFailure("No MEP elements found to connect.");
            return Plan("Connect MEP connectors by proximity: " + elements.Count + " elements, tolerance " + Round(tolerance, 3) + " mm",
                new[] { "Scan " + elements.Count + " MEP element(s) for coincident unconnected connectors within " + Round(tolerance, 3) + " mm (nearest-first, skipPipeToPipe=" + Bool(args, "skipPipeToPipe", true) + ")." },
                new JObject { ["toleranceMm"] = tolerance, ["skipPipeToPipe"] = Bool(args, "skipPipeToPipe", true), ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))) });
        }

        private sealed class ProximityConnector
        {
            public long ElementId;
            public int ConnId;
            public Connector Connector;
            public Domain Domain;
            public bool IsPipe;
            public double X, Y, Z;
        }

        private sealed class ProximityPair
        {
            public long ElementI, ElementJ;
            public int ConnI, ConnJ;
            public double D2;
        }

        private static Connector FindConnectorById(Document doc, long elementId, int connectorId)
        {
            var element = doc.GetElement(MakeId(elementId));
            if (element == null) return null;
            var manager = ConnectorManagerOf(element);
            if (manager == null) return null;
            try
            {
                foreach (Connector c in manager.Connectors)
                    if (c.Id == connectorId) return c;
            }
            catch (Exception) { }
            return null;
        }

        private JObject ApplyConnectMepByProximity(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var tolerance = payload["toleranceMm"] != null ? (double)payload["toleranceMm"] : 1.0;
            var skipPipeToPipe = payload["skipPipeToPipe"] == null || (bool)payload["skipPipeToPipe"];
            var tolFt = FromMm(tolerance);
            var tol2 = tolFt * tolFt;
            var ids = Ids(payload, "elementIds");
            var connected = 0;
            var candidatePairs = 0;
            var problems = new JArray();
            var allWarnings = new List<string>();
            var list = new List<ProximityConnector>();
            foreach (var id in ids)
            {
                var element = doc.GetElement(MakeId(id));
                if (element == null) continue;
                var manager = ConnectorManagerOf(element);
                if (manager == null) continue;
                try
                {
                    foreach (Connector c in manager.Connectors)
                    {
                        if (c.IsConnected) continue;
                        var o = c.Origin;
                        list.Add(new ProximityConnector { ElementId = id, ConnId = c.Id, Connector = c, Domain = c.Domain, IsPipe = element is Autodesk.Revit.DB.Plumbing.Pipe, X = o.X, Y = o.Y, Z = o.Z });
                    }
                }
                catch (Exception) { }
            }
            var cell = tolFt > 0 ? tolFt : 1e-6;
            var grid = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            string CellKey(long x, long y, long z) => x + "|" + y + "|" + z;
            var pairs = new List<ProximityPair>();
            for (var i = 0; i < list.Count; i++)
            {
                var ci = list[i];
                long cx = (long)Math.Floor(ci.X / cell), cy = (long)Math.Floor(ci.Y / cell), cz = (long)Math.Floor(ci.Z / cell);
                for (var dx = -1; dx <= 1; dx++)
                for (var dy = -1; dy <= 1; dy++)
                for (var dz = -1; dz <= 1; dz++)
                {
                    List<int> bucket;
                    if (!grid.TryGetValue(CellKey(cx + dx, cy + dy, cz + dz), out bucket)) continue;
                    foreach (var j in bucket)
                    {
                        var cj = list[j];
                        if (cj.ElementId == ci.ElementId) continue;
                        if (cj.Domain != ci.Domain) continue;
                        if (skipPipeToPipe && ci.IsPipe && cj.IsPipe) continue;
                        var ddx = ci.X - cj.X; var ddy = ci.Y - cj.Y; var ddz = ci.Z - cj.Z;
                        var d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                        if (d2 > tol2) continue;
                        pairs.Add(new ProximityPair { ElementI = cj.ElementId, ConnI = cj.ConnId, ElementJ = ci.ElementId, ConnJ = ci.ConnId, D2 = d2 });
                    }
                }
                var key = CellKey(cx, cy, cz);
                List<int> ownBucket;
                if (!grid.TryGetValue(key, out ownBucket)) { ownBucket = new List<int>(); grid[key] = ownBucket; }
                ownBucket.Add(i);
            }
            pairs.Sort((a, b) => a.D2.CompareTo(b.D2));
            candidatePairs = pairs.Count;
            // Nearest-first greedy matching. Each batch is its own transaction; if Revit rejects a batch at commit,
            // the batch is bisected down to the offending pairs which are reported and skipped instead of losing all connections.
            Action<int, int> processRange = null;
            processRange = (lo, hi) =>
            {
                if (lo >= hi) return;
                var col = new RevitFailureCollector();
                var added = 0;
                var status = TransactionStatus.Uninitialized;
                using (var tx = new Transaction(doc, "RevitIntelligentChat: connect MEP by proximity"))
                {
                    var options = tx.GetFailureHandlingOptions();
                    options.SetFailuresPreprocessor(col);
                    try { options.SetForcedModalHandling(false); } catch (Exception) { }
                    try { options.SetClearAfterRollback(true); } catch (Exception) { }
                    try { options.SetDelayedMiniWarnings(false); } catch (Exception) { }
                    tx.SetFailureHandlingOptions(options);
                    tx.Start();
                    var bodyFailed = false;
                    try
                    {
                        for (var k = lo; k < hi; k++)
                        {
                            var pair = pairs[k];
                            var ci = FindConnectorById(doc, pair.ElementI, pair.ConnI);
                            var cj = FindConnectorById(doc, pair.ElementJ, pair.ConnJ);
                            if (ci == null || cj == null)
                            {
                                if (problems.Count < 100)
                                    problems.Add(new JObject { ["elementId"] = pair.ElementI, ["otherElementId"] = pair.ElementJ, ["reason"] = "connector is no longer available" });
                                continue;
                            }
                            if (ci.IsConnected || cj.IsConnected) continue;
                            try
                            {
                                ci.ConnectTo(cj);
                                if (ci.IsConnected && cj.IsConnected)
                                    added++;
                                else if (problems.Count < 100)
                                    problems.Add(new JObject { ["elementId"] = pair.ElementI, ["otherElementId"] = pair.ElementJ, ["reason"] = "ConnectTo did not connect both connectors" });
                            }
                            catch (Exception ex)
                            {
                                if (problems.Count < 100)
                                    problems.Add(new JObject { ["elementId"] = pair.ElementI, ["otherElementId"] = pair.ElementJ, ["reason"] = ex.Message });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        col.Errors.Add("EX: " + ex.Message);
                        bodyFailed = true;
                    }
                    if (bodyFailed)
                    {
                        try { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); } catch (Exception) { }
                        status = TransactionStatus.RolledBack;
                    }
                    else
                    {
                        try
                        {
                            status = tx.GetStatus() == TransactionStatus.Started ? tx.Commit() : tx.GetStatus();
                        }
                        catch (Exception ex)
                        {
                            col.Errors.Add("COMMIT: " + ex.Message);
                            status = tx.GetStatus();
                        }
                    }
                    if (tx.GetStatus() == TransactionStatus.Started || tx.GetStatus() == TransactionStatus.Pending)
                    {
                        try { tx.RollBack(); } catch (Exception) { }
                        if (status != TransactionStatus.Committed) status = TransactionStatus.RolledBack;
                    }
                }
                if (status == TransactionStatus.Committed)
                {
                    connected += added;
                    if (allWarnings.Count < 50)
                        foreach (var w in col.Warnings.Take(5)) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                    return;
                }
                if (hi - lo <= 1)
                {
                    if (problems.Count < 100)
                        problems.Add(new JObject
                        {
                            ["elementId"] = pairs[lo].ElementI,
                            ["otherElementId"] = pairs[lo].ElementJ,
                            ["reason"] = "connection rejected by Revit: " + string.Join("; ", col.Errors.Take(2)),
                        });
                    return;
                }
                var mid = lo + (hi - lo) / 2;
                processRange(lo, mid);
                processRange(mid, hi);
            };
            const int batchSize = 2000;
            for (var start = 0; start < pairs.Count; start += batchSize)
                processRange(start, Math.Min(start + batchSize, pairs.Count));
            var result = new JObject
            {
                ["applied"] = connected > 0,
                ["connected"] = connected,
                ["candidatePairs"] = candidatePairs,
                ["openRemaining"] = Math.Max(0, list.Count - 2 * connected),
            };
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, allWarnings);
            return result;
        }

        // ---- create_pipe_insulations ----

        private RevitWritePlan PrepareCreatePipeInsulations(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("No insulation items specified (items).");
            var entries = new JArray();
            var lines = new List<string>();
            var types = new FilteredElementCollector(doc).OfClass(typeof(PipeInsulationType)).Cast<ElementType>().ToList();
            foreach (var item in items)
            {
                var hostId = OptLong(item, "hostId");
                if (!hostId.HasValue) throw new ToolFailure("Each item requires hostId.");
                var host = doc.GetElement(MakeId(hostId.Value));
                if (host == null) throw new ToolFailure("Host element " + hostId.Value + " was not found.");
                var thickness = OptNum(item, "thicknessMm");
                if (!thickness.HasValue || thickness.Value <= 0)
                    throw new ToolFailure("Each item requires thicknessMm > 0.");
                var entry = new JObject { ["hostId"] = hostId.Value, ["thicknessMm"] = thickness.Value };
                var typeId = OptLong(item, "typeId");
                var typeName = Str(item, "typeName");
                if (typeId.HasValue)
                {
                    var t = doc.GetElement(MakeId(typeId.Value)) as PipeInsulationType;
                    if (t == null) throw new ToolFailure("Element " + typeId.Value + " is not a PipeInsulationType.");
                    entry["typeId"] = IdValue(t.Id);
                }
                else if (!string.IsNullOrWhiteSpace(typeName))
                {
                    var t = types.FirstOrDefault(x => string.Equals(x.Name, typeName.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (t == null)
                        throw new ToolFailure("Pipe insulation type \"" + typeName.Trim() + "\" was not found. Available: " + (types.Count == 0 ? "(none)" : string.Join(", ", types.Select(x => x.Name))));
                    entry["typeId"] = IdValue(t.Id);
                }
                else
                {
                    ElementType fallback = null;
                    try { fallback = doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.PipeInsulationType)) as ElementType; } catch (Exception) { }
                    if (fallback == null) fallback = types.FirstOrDefault();
                    if (fallback == null)
                        throw new ToolFailure("No PipeInsulationType is defined in the document. Specify typeId/typeName or load a pipe insulation type first.");
                    entry["typeId"] = IdValue(fallback.Id);
                }
                entries.Add(entry);
                if (lines.Count < 25)
                    lines.Add("Insulate host #" + hostId.Value + " (" + host.GetType().Name + "): thickness " + Round(thickness.Value, 2) + " mm");
            }
            return Plan("Create pipe insulations: " + entries.Count, lines, new JObject { ["items"] = entries });
        }

        private JObject ApplyCreatePipeInsulations(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create pipe insulations", () =>
            {
                foreach (JObject item in (payload["items"] as JArray) ?? new JArray())
                {
                    var hostId = MakeId((long)item["hostId"]);
                    var typeId = item["typeId"] != null ? MakeId((long)item["typeId"]) : ElementId.InvalidElementId;
                    try
                    {
                        var ins = PipeInsulation.Create(doc, hostId, typeId, FromMm((double)item["thicknessMm"]));
                        if (ins == null)
                            problems.Add(new JObject { ["hostId"] = IdValue(hostId), ["reason"] = "Revit did not create pipe insulation" });
                        else
                            created.Add(IdValue(ins.Id));
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["hostId"] = IdValue(hostId), ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings, deleteAllWarnings: true);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_warnings ----

        private sealed class WarningClearPreprocessor : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try { accessor.DeleteAllWarnings(); }
                catch (Exception)
                {
                    try
                    {
                        foreach (var message in accessor.GetFailureMessages(FailureSeverity.Warning))
                        {
                            try { accessor.DeleteWarning(message); }
                            catch (Exception) { }
                        }
                    }
                    catch (Exception) { }
                }
                return FailureProcessingResult.Continue;
            }
        }

        private RevitWritePlan PrepareManageWarnings(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim().ToLowerInvariant();
            if (action != "clear")
                throw new ToolFailure("action must be clear.");
            var count = 0;
            try { count = doc.GetWarnings().Count; } catch (Exception) { }
            var lines = new List<string>
            {
                "Warnings currently in the model: " + count,
                "Best-effort cleanup: run a temporary SketchPlane transaction with FailureHandlingOptions + IFailuresPreprocessor.DeleteAllWarnings while warning dialogs are suppressed. Warnings that Revit re-posts outside the transaction may remain.",
            };
            return Plan("Clear model warnings", lines, new JObject { ["action"] = "clear" }, count == 0 ? "The model has no warnings." : null);
        }

        private JObject ApplyManageWarnings(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var before = 0;
            try { before = doc.GetWarnings().Count; } catch (Exception) { }
            var committed = false;
            string error = null;
            using (var tx = new Transaction(doc, "RevitIntelligentChat: clear model warnings"))
            {
                var options = tx.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new WarningClearPreprocessor());
                try { options.SetForcedModalHandling(false); } catch (Exception) { }
                try { options.SetClearAfterRollback(true); } catch (Exception) { }
                try { options.SetDelayedMiniWarnings(false); } catch (Exception) { }
                tx.SetFailureHandlingOptions(options);
                tx.Start();
                // A no-op transaction is not run through failure processing. Create and delete a dedicated temporary
                // SketchPlane element so Revit invokes the preprocessor without touching any existing model element.
                try
                {
                    var temporary = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
                    if (temporary == null)
                        throw new ToolFailure("Revit did not create a temporary SketchPlane element for warning cleanup.");
                    doc.Delete(temporary.Id);
                    var status = tx.Commit();
                    if (status == TransactionStatus.Committed)
                        committed = true;
                    else
                        error = "transaction status: " + status;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    try { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); } catch (Exception) { }
                }
            }
            var after = before;
            try { after = doc.GetWarnings().Count; } catch (Exception) { }
            var removed = Math.Max(0, before - after);
            var result = new JObject
            {
                ["applied"] = committed,
                ["action"] = "clear",
                ["before"] = before,
                ["after"] = after,
                ["removed"] = removed,
            };
            if (error != null) result["error"] = error;
            if (after > 0)
            {
                result["persistent"] = after;
                result["note"] = removed == 0
                    ? "Revit kept the warnings that were posted before this transaction: IFailuresPreprocessor.DeleteAllWarnings only deletes warnings processed for the current transaction. Warning dialogs are still suppressed during tool transactions."
                    : "Remaining warnings were posted before or re-posted outside this transaction; warning dialogs are suppressed during tool transactions.";
            }
            return result;
        }

        // ---- export_families ----

        private static string FamilyFileSafeName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string((name ?? "family").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            if (cleaned.Length > 120) cleaned = cleaned.Substring(0, 120);
            return string.IsNullOrEmpty(cleaned) ? "family" : cleaned;
        }

        private static Document ResolveOpenDocument(UIApplication app, string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return RequireDoc(app);
            foreach (var candidate in app.Application.Documents.Cast<Document>())
            {
                var title = candidate.Title ?? "";
                var path = candidate.PathName ?? "";
                if (title.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return candidate;
            }
            throw new ToolFailure("Open document matching \"" + key + "\" was not found.");
        }

        private RevitWritePlan PrepareExportFamilies(UIApplication app, JObject args)
        {
            var documentKey = Str(args, "document");
            var doc = ResolveOpenDocument(app, documentKey);
            var folder = Path.GetFullPath(RequiredStr(args, "folder"));
            var categoryTexts = Strings(args, "categories");
            var familyNames = Strings(args, "familyNames").Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).ToList();
            var families = new Dictionary<long, Family>();
            if (categoryTexts.Count > 0)
            {
                foreach (var bic in ResolveCategories(doc, categoryTexts))
                {
                    foreach (FamilySymbol fs in new FilteredElementCollector(doc).OfCategory(bic).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
                    {
                        if (fs.Family != null)
                            families[IdValue(fs.Family.Id)] = fs.Family;
                    }
                }
            }
            else
            {
                foreach (Family f in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
                    families[IdValue(f.Id)] = f;
            }
            if (familyNames.Count > 0)
            {
                foreach (var key in families.Keys.ToList())
                {
                    var fam = families[key];
                    if (!familyNames.Any(n => string.Equals(fam.Name, n, StringComparison.OrdinalIgnoreCase)))
                        families.Remove(key);
                }
            }
            if (families.Count == 0)
                throw new ToolFailure("No families matched the export filter.");
            var overwrite = Bool(args, "overwrite", true);
            var entries = new JArray();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fam in families.Values.OrderBy(f => f.Name ?? "").ThenBy(f => IdValue(f.Id)))
            {
                var baseName = FamilyFileSafeName(fam.Name);
                var fileName = baseName + ".rfa";
                if (used.Contains(fileName))
                    fileName = baseName + "_" + IdValue(fam.Id) + ".rfa";
                used.Add(fileName);
                entries.Add(new JObject { ["familyId"] = IdValue(fam.Id), ["familyName"] = fam.Name ?? "", ["fileName"] = fileName });
            }
            var lines = new List<string>
            {
                "Export " + entries.Count + " families to " + folder,
                "First: " + string.Join(", ", entries.Take(8).Select(e => (string)e["familyName"])),
            };
            return Plan("Export families: " + entries.Count, lines, new JObject { ["folder"] = folder, ["families"] = entries, ["overwrite"] = overwrite, ["document"] = documentKey ?? "" });
        }

        private JObject ApplyExportFamilies(UIApplication app, JObject payload)
        {
            var doc = ResolveOpenDocument(app, payload["document"] != null ? (string)payload["document"] : null);
            var folder = (string)payload["folder"];
            var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
            var saved = new JArray();
            var problems = new JArray();
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) { throw new ToolFailure("Could not create folder \"" + folder + "\": " + ex.Message); }
            foreach (JObject entry in (payload["families"] as JArray) ?? new JArray())
            {
                var familyId = MakeId((long)entry["familyId"]);
                var familyName = (string)entry["familyName"];
                var path = Path.Combine(folder, (string)entry["fileName"]);
                if (File.Exists(path) && !overwrite)
                {
                    problems.Add(new JObject { ["family"] = familyName, ["reason"] = "File already exists: " + path });
                    continue;
                }
                var family = doc.GetElement(familyId) as Family;
                if (family == null)
                {
                    problems.Add(new JObject { ["family"] = familyName, ["reason"] = "Family not found" });
                    continue;
                }
                Document familyDoc = null;
                try
                {
                    familyDoc = doc.EditFamily(family);
                    if (familyDoc == null)
                    {
                        problems.Add(new JObject { ["family"] = familyName, ["reason"] = "EditFamily returned null" });
                        continue;
                    }
                    var options = new SaveAsOptions { OverwriteExistingFile = overwrite };
                    familyDoc.SaveAs(path, options);
                    if (!File.Exists(path))
                        problems.Add(new JObject { ["family"] = familyName, ["reason"] = "SaveAs did not create the file" });
                    else
                        saved.Add(new JObject { ["familyId"] = IdValue(familyId), ["family"] = familyName, ["path"] = path, ["sizeBytes"] = new FileInfo(path).Length });
                }
                catch (Exception ex)
                {
                    problems.Add(new JObject { ["family"] = familyName, ["reason"] = ex.Message });
                }
                finally
                {
                    try { if (familyDoc != null) familyDoc.Close(false); } catch (Exception) { }
                }
            }
            var result = new JObject { ["applied"] = saved.Count > 0, ["folder"] = folder, ["saved"] = saved };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
            return result;
        }
    }
}

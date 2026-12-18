using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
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
        private RevitWritePlan PrepareRebuildPipingSystems(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "systems").ToList();
            if (items.Count == 0)
                throw new ToolFailure("No systems specified (systems).");
            var types = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>())
                if (!string.IsNullOrEmpty(t.Name)) types.Add(t.Name);
            var payloadItems = new JArray();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var lines = new List<string>();
            var missingTypes = new HashSet<string>();
            foreach (var item in items)
            {
                var name = Str(item, "name", "");
                var systemType = Str(item, "systemType", "");
                if (string.IsNullOrWhiteSpace(name))
                    throw new ToolFailure("Each system requires a non-empty name.");
                if (string.IsNullOrWhiteSpace(systemType))
                    throw new ToolFailure("System \"" + name + "\" requires systemType.");
                if (!names.Add(name))
                    throw new ToolFailure("Duplicate system name \"" + name + "\".");
                if (!types.Contains(systemType))
                    missingTypes.Add(systemType);
                payloadItems.Add(new JObject { ["name"] = name, ["systemType"] = systemType });
                if (lines.Count < 15) lines.Add(name + " : " + systemType);
            }
            if (items.Count > 15) lines.Add("... and " + (items.Count - 15) + " more systems");
            if (missingTypes.Count > 0)
                throw new ToolFailure("PipingSystemType not found: " + string.Join(", ", missingTypes.Take(10)));
            var existing = new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).GetElementCount();
            lines.Insert(0, "Replace " + existing + " existing PipingSystem element(s) with " + payloadItems.Count + " catalog system(s). Deleting the existing systems drops the system membership of their member pipes, fittings, accessories and equipment; the elements and physical connections themselves are kept.");
            return Plan("Rebuild PipingSystem catalog: " + payloadItems.Count, lines, new JObject { ["systems"] = payloadItems });
        }

        private JObject ApplyRebuildPipingSystems(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = ((payload["systems"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var typeByName = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            foreach (var t in new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>())
                if (!string.IsNullOrEmpty(t.Name)) typeByName[t.Name] = t.Id;
            List<string> warnings;
            var result = InTransaction(doc, "RevitIntelligentChat: rebuild PipingSystem catalog", () =>
            {
                var removed = 0;
                var existingIds = new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).ToElementIds().ToList();
                foreach (var id in existingIds)
                {
                    try
                    {
                        var deleted = doc.Delete(id);
                        if (deleted == null)
                            throw new ToolFailure("Revit did not delete PipingSystem " + IdValue(id) + ".");
                        removed++;
                    }
                    catch (ToolFailure)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        throw new ToolFailure("Could not delete PipingSystem " + IdValue(id) + ": " + ex.Message);
                    }
                }
                doc.Regenerate();
                var created = new JArray();
                var problems = new JArray();
                foreach (var item in items)
                {
                    var name = (string)item["name"];
                    var systemType = (string)item["systemType"];
                    ElementId typeId;
                    if (!typeByName.TryGetValue(systemType, out typeId))
                    {
                        problems.Add(new JObject { ["name"] = name, ["reason"] = "PipingSystemType \"" + systemType + "\" not found" });
                        continue;
                    }
                    try
                    {
                        var ps = PipingSystem.Create(doc, typeId, name);
                        if (ps == null)
                        {
                            problems.Add(new JObject { ["name"] = name, ["reason"] = "Revit did not create the PipingSystem" });
                            continue;
                        }
                        created.Add(new JObject { ["elementId"] = IdValue(ps.Id), ["name"] = ps.Name ?? "", ["systemType"] = systemType });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["name"] = name, ["reason"] = ex.Message });
                    }
                }
                return new JObject
                {
                    ["applied"] = created.Count > 0,
                    ["removed"] = removed,
                    ["requested"] = items.Count,
                    ["createdCount"] = created.Count,
                    ["created"] = created,
                    ["problems"] = new JArray(problems.Take(50)),
                };
            }, out warnings, deleteAllWarnings: true);
            AddWarnings(result, warnings);
            return result;
        }
    }
}

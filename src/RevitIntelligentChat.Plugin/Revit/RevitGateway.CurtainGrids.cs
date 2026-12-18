using System;
using System.Collections.Generic;
using System.Globalization;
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
        // ---- rebuild_curtain_grids ----

        private static ElementType FindPanelType(Document doc, JObject item)
        {
            var id = OptLong(item, "panelTypeId");
            if (id.HasValue)
            {
                var byId = doc.GetElement(MakeId(id.Value)) as ElementType;
                if (byId == null) throw new ToolFailure("Panel type with id " + id.Value + " not found.");
                return byId;
            }
            var name = Str(item, "panelTypeName");
            if (string.IsNullOrWhiteSpace(name)) return null;
            var match = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CurtainWallPanels).WhereElementIsElementType().Cast<ElementType>()
                .FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal))
                ?? new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CurtainWallPanels).WhereElementIsElementType().Cast<ElementType>()
                .FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (match == null) throw new ToolFailure("Panel type \"" + name + "\" not found.");
            return match;
        }

        private RevitWritePlan PrepareRebuildCurtainGrids(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No curtain walls specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var wallId = OptLong(item, "wallId");
                if (!wallId.HasValue) throw new ToolFailure("Every item requires wallId.");
                var wall = doc.GetElement(MakeId(wallId.Value)) as Wall;
                if (wall == null) throw new ToolFailure("Wall with id " + wallId.Value + " not found.");
                var glass = item["gridLines"] as JArray ?? new JArray();
                var gls = new JArray();
                foreach (JObject g in glass)
                {
                    if (g["point"] == null) throw new ToolFailure("Each grid line requires point.");
                    ToXyz(g["point"]);
                    var entry = new JObject { ["u"] = Bool(g, "u", true), ["point"] = g["point"].DeepClone() };
                    if (g["altPoints"] is JArray altPoints && altPoints.Count > 0)
                    {
                        var altOut = new JArray();
                        foreach (var ap in altPoints) { if (ap == null || ap.Type == JTokenType.Null) continue; ToXyz(ap); altOut.Add(ap.DeepClone()); }
                        if (altOut.Count > 0) entry["altPoints"] = altOut;
                    }
                    var skip = g["skippedSegments"] as JArray;
                    if (skip != null && skip.Count > 0)
                    {
                        var skipOut = new JArray();
                        foreach (JObject s in skip)
                        {
                            if (s["a"] == null || s["b"] == null) continue;
                            ToXyz(s["a"]); ToXyz(s["b"]);
                            skipOut.Add(new JObject { ["a"] = s["a"].DeepClone(), ["b"] = s["b"].DeepClone() });
                        }
                        if (skipOut.Count > 0) entry["skippedSegments"] = skipOut;
                    }
                    gls.Add(entry);
                }
                var payloadItem = new JObject
                {
                    ["wallId"] = IdValue(wall.Id),
                    ["clearExisting"] = Bool(item, "clearExisting", true),
                    ["gridLines"] = gls,
                };
                var panelType = FindPanelType(doc, item);
                if (panelType != null) payloadItem["panelTypeId"] = IdValue(panelType.Id);
                payloadItems.Add(payloadItem);
                lines.Add("Curtain wall #" + IdValue(wall.Id) + ": " + gls.Count + " grid lines" + (Bool(item, "clearExisting", true) ? " (clear existing)" : "") + (panelType != null ? ", panel type " + (panelType.Name ?? "") : ""));
            }
            return Plan("Rebuild curtain grids: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyRebuildCurtainGrids(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var rows = new JArray();
            var problems = new JArray();
            List<string> warnings;
            int totalCreated = 0, totalRemoved = 0;
            InTransaction(doc, "RevitIntelligentChat: rebuild curtain grids", () =>
            {
                foreach (JObject item in items)
                {
                    var wallId = (long)item["wallId"];
                    var wall = doc.GetElement(MakeId(wallId)) as Wall;
                    if (wall == null) { problems.Add(new JObject { ["wallId"] = wallId, ["reason"] = "wall not found" }); continue; }
                    var row = new JObject { ["wallId"] = wallId, ["created"] = 0, ["removed"] = 0 };
                    try
                    {
                        var cg = wall.CurtainGrid;
                        if (cg == null) { problems.Add(new JObject { ["wallId"] = wallId, ["reason"] = "wall has no curtain grid (not a curtain wall)" }); continue; }
                        int removed = 0;
                        if (item["clearExisting"] == null || (bool)item["clearExisting"])
                        {
                            var ids = new List<ElementId>();
                            ids.AddRange(cg.GetUGridLineIds().Cast<ElementId>());
                            ids.AddRange(cg.GetVGridLineIds().Cast<ElementId>());
                            foreach (var gid in ids)
                            {
                                try { doc.Delete(gid); removed++; } catch (Exception) { }
                            }
                            if (ids.Count > 0) doc.Regenerate();
                            cg = wall.CurtainGrid;
                        }
                        row["removed"] = removed;
                        totalRemoved += removed;
                        int created = 0;
                        var createdObj = new JObject();
                        var gls = item["gridLines"] as JArray ?? new JArray();
                        foreach (JObject g in gls)
                        {
                            bool u = g["u"] != null && (bool)g["u"];
                            var candidates = new List<JToken>();
                            candidates.Add(g["point"]);
                            if (g["altPoints"] is JArray altPoints) foreach (var ap in altPoints) candidates.Add(ap);
                            bool lineCreated = false;
                            string lastError = "";
                            foreach (var candidate in candidates)
                            {
                                try
                                {
                                    var pt = ToXyz(candidate);
                                    var gl = cg.AddGridLine(u, pt, false);
                                    if (gl != null)
                                    {
                                        created++;
                                        lineCreated = true;
                                        if (g["skippedSegments"] != null)
                                            createdObj[IdValue(gl.Id).ToString()] = new JArray((JArray)g["skippedSegments"]).DeepClone();
                                        break;
                                    }
                                    lastError = "AddGridLine returned null";
                                }
                                catch (Exception ex) { lastError = "AddGridLine failed: " + (string.IsNullOrEmpty(ex.Message) ? ex.GetType().Name : ex.Message); }
                            }
                            if (!lineCreated) problems.Add(new JObject { ["wallId"] = wallId, ["reason"] = (lastError + " for " + (u ? "U" : "V") + " at " + g["point"].ToString(Newtonsoft.Json.Formatting.None)) });
                        }
                        row["created"] = created;
                        totalCreated += created;
                        if (created > 0) doc.Regenerate();
                        if (item["panelTypeId"] != null)
                        {
                            var ptype = doc.GetElement(MakeId((long)item["panelTypeId"])) as ElementType;
                            if (ptype != null)
                            {
                                int changed = 0;
                                cg = wall.CurtainGrid;
                                if (cg != null)
                                {
                                    foreach (var pid in cg.GetPanelIds())
                                    {
                                        var panel = doc.GetElement(pid) as Panel;
                                        if (panel == null) continue;
                                        try
                                        {
                                            if (panel.PanelType != null && panel.PanelType.Id == ptype.Id) continue;
                                            var newPanel = cg.ChangePanelType(panel, ptype);
                                            if (newPanel != null) changed++;
                                        }
                                        catch (Exception) { }
                                    }
                                }
                                row["panelsChanged"] = changed;
                            }
                        }
                        row["ok"] = true;
                    }
                    catch (Exception ex)
                    {
                        row["error"] = ex.Message;
                        problems.Add(new JObject { ["wallId"] = wallId, ["reason"] = ex.Message });
                    }
                    rows.Add(row);
                }
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = totalCreated > 0 || totalRemoved > 0,
                ["createdGridLines"] = totalCreated,
                ["removedGridLines"] = totalRemoved,
                ["walls"] = rows,
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- rebuild_roof_curtain_grids ----

        private static JArray ParseGridLinesForRoof(JArray glsIn, List<string> problems)
        {
            var gls = new JArray();
            foreach (JObject g in glsIn)
            {
                if (g["point"] == null) { problems.Add("grid line without point"); continue; }
                ToXyz(g["point"]);
                var entry = new JObject { ["u"] = Bool(g, "u", true), ["point"] = g["point"].DeepClone() };
                if (g["altPoints"] is JArray altPoints && altPoints.Count > 0)
                {
                    var altOut = new JArray();
                    foreach (var ap in altPoints) { if (ap == null || ap.Type == JTokenType.Null) continue; ToXyz(ap); altOut.Add(ap.DeepClone()); }
                    if (altOut.Count > 0) entry["altPoints"] = altOut;
                }
                var skip = g["skippedSegments"] as JArray;
                if (skip != null && skip.Count > 0)
                {
                    var skipOut = new JArray();
                    foreach (JObject s in skip)
                    {
                        if (s["a"] == null || s["b"] == null) continue;
                        ToXyz(s["a"]); ToXyz(s["b"]);
                        skipOut.Add(new JObject { ["a"] = s["a"].DeepClone(), ["b"] = s["b"].DeepClone() });
                    }
                    if (skipOut.Count > 0) entry["skippedSegments"] = skipOut;
                }
                gls.Add(entry);
            }
            return gls;
        }

        private RevitWritePlan PrepareRebuildRoofCurtainGrids(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No roofs specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var roofId = OptLong(item, "roofId");
                if (!roofId.HasValue) throw new ToolFailure("Every item requires roofId.");
                var roof = doc.GetElement(MakeId(roofId.Value)) as FootPrintRoof;
                if (roof == null) throw new ToolFailure("FootPrintRoof with id " + roofId.Value + " not found.");
                var gridsIn = item["grids"] as JArray ?? new JArray();
                var gridsOut = new JArray();
                foreach (JObject grid in gridsIn)
                {
                    var problems = new List<string>();
                    var gls = ParseGridLinesForRoof(grid["gridLines"] as JArray ?? new JArray(), problems);
                    if (problems.Count > 0) throw new ToolFailure("Invalid roof grid line: " + problems[0]);
                    gridsOut.Add(new JObject { ["gridLines"] = gls });
                }
                payloadItems.Add(new JObject { ["roofId"] = IdValue(roof.Id), ["grids"] = gridsOut });
                lines.Add("Roof #" + IdValue(roof.Id) + ": " + gridsOut.Count + " curtain grids, " + gridsOut.Sum(g => ((JArray)g["gridLines"]).Count) + " grid lines");
            }
            return Plan("Rebuild roof curtain grids: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyRebuildRoofCurtainGrids(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var rows = new JArray();
            var problems = new JArray();
            List<string> warnings;
            int totalCreated = 0, totalRemoved = 0;
            InTransaction(doc, "RevitIntelligentChat: rebuild roof curtain grids", () =>
            {
                foreach (JObject item in items)
                {
                    var roofId = (long)item["roofId"];
                    var roof = doc.GetElement(MakeId(roofId)) as FootPrintRoof;
                    if (roof == null) { problems.Add(new JObject { ["roofId"] = roofId, ["reason"] = "roof not found" }); continue; }
                    var row = new JObject { ["roofId"] = roofId, ["created"] = 0, ["removed"] = 0 };
                    try
                    {
                        var gridsIn = item["grids"] as JArray ?? new JArray();
                        var cgs = new List<CurtainGrid>();
                        var cgSet = roof.CurtainGrids;
                        if (cgSet != null) { foreach (CurtainGrid cg0 in cgSet) cgs.Add(cg0); }
                        row["analogGrids"] = cgs.Count;
                        row["targetGrids"] = gridsIn.Count;
                        if (cgs.Count != gridsIn.Count)
                        {
                            problems.Add(new JObject { ["roofId"] = roofId, ["reason"] = "curtain grid count mismatch: analog " + cgs.Count + " target " + gridsIn.Count });
                        }
                        int created = 0, removed = 0;
                        int count = Math.Min(cgs.Count, gridsIn.Count);
                        for (int gi = 0; gi < count; gi++)
                        {
                            var cg = cgs[gi];
                            var ids = new List<ElementId>();
                            ids.AddRange(cg.GetUGridLineIds().Cast<ElementId>());
                            ids.AddRange(cg.GetVGridLineIds().Cast<ElementId>());
                            foreach (var gid in ids)
                            {
                                try { doc.Delete(gid); removed++; }
                                catch (Exception ex) { problems.Add(new JObject { ["roofId"] = roofId, ["gridIndex"] = gi, ["reason"] = "delete existing grid line failed: " + ex.Message }); }
                            }
                            if (ids.Count > 0) doc.Regenerate();
                            cgs.Clear();
                            if (roof.CurtainGrids != null) { foreach (CurtainGrid cgx in roof.CurtainGrids) cgs.Add(cgx); }
                            if (gi >= cgs.Count) break;
                            cg = cgs[gi];
                            var gls = (gridsIn[gi]["gridLines"] as JArray) ?? new JArray();
                            foreach (JObject g in gls)
                            {
                                bool u = g["u"] != null && (bool)g["u"];
                                var candidates = new List<JToken>();
                                candidates.Add(g["point"]);
                                if (g["altPoints"] is JArray altPoints) foreach (var ap in altPoints) candidates.Add(ap);
                                bool lineCreated = false;
                                string lastError = "";
                                foreach (var candidate in candidates)
                                {
                                    try
                                    {
                                        var pt = ToXyz(candidate);
                                        var gl = cg.AddGridLine(u, pt, false);
                                        if (gl != null) { created++; lineCreated = true; break; }
                                        lastError = "AddGridLine returned null";
                                    }
                                    catch (Exception ex) { lastError = "AddGridLine failed: " + (string.IsNullOrEmpty(ex.Message) ? ex.GetType().Name : ex.Message); }
                                }
                                if (!lineCreated) problems.Add(new JObject { ["roofId"] = roofId, ["gridIndex"] = gi, ["reason"] = lastError + " for " + (u ? "U" : "V") + " at " + g["point"].ToString(Newtonsoft.Json.Formatting.None) });
                            }
                            if (gls.Count > 0) doc.Regenerate();
                        }
                        row["created"] = created;
                        row["removed"] = removed;
                        totalCreated += created; totalRemoved += removed;
                        row["ok"] = true;
                    }
                    catch (Exception ex)
                    {
                        row["error"] = ex.Message;
                        problems.Add(new JObject { ["roofId"] = roofId, ["reason"] = ex.Message });
                    }
                    rows.Add(row);
                }
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = totalCreated > 0 || totalRemoved > 0,
                ["createdGridLines"] = totalCreated,
                ["removedGridLines"] = totalRemoved,
                ["roofs"] = rows,
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}

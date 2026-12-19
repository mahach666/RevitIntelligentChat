using System;
using System.Collections.Generic;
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
        // ---- extrusion roofs ----

        private static ExtrusionRoof CreateExtrusionRoof(Document doc, JObject item, Level level, RoofType roofType)
        {
            var points = ((JArray)item["profile"]).Select(t => ToXyz(t)).ToList();
            var origin = ToXyz(item["planeOrigin"]);
            var xAxis = ToVector(item["planeX"]).Normalize();
            var yAxis = ToVector(item["planeY"]).Normalize();
            if (points.Count < 3) throw new ToolFailure("Extrusion roof profile needs at least three points.");
            var view = ReferencePlaneView(doc);
            if (view == null) throw new ToolFailure("No view is available to create the reference plane for the extrusion roof.");
            ReferencePlane refPlane = null;
            try
            {
                refPlane = doc.Create.NewReferencePlane2(origin, origin + xAxis * FromMm(2000), origin + yAxis * FromMm(2000), view);
                if (refPlane == null) throw new ToolFailure("Revit did not create the reference plane for the extrusion roof.");
                var profile = new CurveArray();
                for (var i = 0; i + 1 < points.Count; i++)
                {
                    var a = points[i];
                    var b = points[i + 1];
                    if (a.IsAlmostEqualTo(b, 1e-6)) continue;
                    profile.Append(Line.CreateBound(a, b));
                }
                if (profile.Size < 1) throw new ToolFailure("Extrusion roof profile has no non-degenerate segments.");
                var start = FromMm((double)item["extrusionStart"]);
                var end = FromMm((double)item["extrusionEnd"]);
                ExtrusionRoof roof;
                try
                {
                    roof = doc.Create.NewExtrusionRoof(profile, refPlane, level, roofType, start, end);
                }
                catch (Exception ex)
                {
                    // try the opposite extrusion sign as a compatibility fallback, and report the original when that fails too
                    try { roof = doc.Create.NewExtrusionRoof(profile, refPlane, level, roofType, end, start); }
                    catch (Exception) { throw new ToolFailure("NewExtrusionRoof failed: " + ex.Message); }
                }
                if (roof == null) throw new ToolFailure("Revit did not create the extrusion roof.");
                if (item["baseOffset"] != null && Math.Abs((double)item["baseOffset"]) > 1e-9)
                {
                    try
                    {
                        var off = roof.get_Parameter(BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM);
                        if (off != null && !off.IsReadOnly) off.Set(FromMm((double)item["baseOffset"]));
                    }
                    catch (Exception) { }
                }
                return roof;
            }
            catch (Exception)
            {
                if (refPlane != null)
                {
                    try { doc.Delete(refPlane.Id); } catch (Exception) { }
                }
                throw;
            }
        }

        // ---- curtain grids / mullions ----

        private static List<CurtainGrid> CurtainGridsOf(Document doc, JObject item, out Element host)
        {
            var wallId = OptLong(item, "wallId");
            var roofId = OptLong(item, "roofId");
            if (wallId.HasValue)
            {
                var wall = doc.GetElement(MakeId(wallId.Value)) as Wall;
                if (wall == null) throw new ToolFailure("Wall with id " + wallId.Value + " not found.");
                var cg = wall.CurtainGrid;
                if (cg == null) throw new ToolFailure("Wall #" + wallId.Value + " is not a curtain wall (it has no CurtainGrid).");
                host = wall;
                return new List<CurtainGrid> { cg };
            }
            if (roofId.HasValue)
            {
                var roof = doc.GetElement(MakeId(roofId.Value)) as FootPrintRoof;
                if (roof == null) throw new ToolFailure("FootPrintRoof with id " + roofId.Value + " not found.");
                var grids = new List<CurtainGrid>();
                if (roof.CurtainGrids != null)
                {
                    foreach (CurtainGrid cg in roof.CurtainGrids) if (cg != null) grids.Add(cg);
                }
                var index = OptInt(item, "gridIndex");
                if (index.HasValue)
                {
                    if (index.Value < 0 || index.Value >= grids.Count)
                        throw new ToolFailure("Roof #" + roofId.Value + " has " + grids.Count + " curtain grid(s); gridIndex " + index.Value + " is out of range.");
                    grids = new List<CurtainGrid> { grids[index.Value] };
                }
                if (grids.Count == 0) throw new ToolFailure("Roof #" + roofId.Value + " has no curtain grids (not a sloped glazing roof).");
                host = roof;
                return grids;
            }
            throw new ToolFailure("Each item requires wallId (curtain wall) or roofId (sloped glazing roof).");
        }

        private static List<CurtainGridLine> SelectCurtainGridLines(Document doc, JObject item, List<CurtainGrid> grids)
        {
            var all = new List<CurtainGridLine>();
            var byId = new HashSet<long>();
            foreach (var cg in grids)
            {
                foreach (var id in cg.GetUGridLineIds()) AddGridLine(doc, id, all, byId);
                foreach (var id in cg.GetVGridLineIds()) AddGridLine(doc, id, all, byId);
            }
            var explicitIds = Ids(item, "gridLineIds");
            List<CurtainGridLine> selected;
            if (explicitIds.Count > 0)
            {
                selected = new List<CurtainGridLine>();
                foreach (var id in explicitIds)
                {
                    var gl = doc.GetElement(MakeId(id)) as CurtainGridLine;
                    if (gl == null) throw new ToolFailure("CurtainGridLine with id " + id + " not found.");
                    if (!byId.Contains(id)) throw new ToolFailure("CurtainGridLine #" + id + " does not belong to the specified curtain host/grid.");
                    if (!selected.Any(x => IdValue(x.Id) == id)) selected.Add(gl);
                }
            }
            else
            {
                var which = (Str(item, "which", "all") ?? "all").Trim().ToLowerInvariant();
                if (which != "all" && which != "u" && which != "v") throw new ToolFailure("which must be all, u, or v.");
                selected = new List<CurtainGridLine>();
                foreach (var cg in grids)
                {
                    if (which == "all" || which == "u")
                        foreach (var id in cg.GetUGridLineIds()) { var gl = doc.GetElement(id) as CurtainGridLine; if (gl != null) selected.Add(gl); }
                    if (which == "all" || which == "v")
                        foreach (var id in cg.GetVGridLineIds()) { var gl = doc.GetElement(id) as CurtainGridLine; if (gl != null) selected.Add(gl); }
                }
                var indices = item["indices"] as JArray;
                if (indices != null && indices.Count > 0)
                {
                    var picked = new List<CurtainGridLine>();
                    foreach (var token in indices)
                    {
                        var idx = token.Value<int>();
                        if (idx < 0 || idx >= selected.Count) throw new ToolFailure("indices contains " + idx + " but only " + selected.Count + " grid lines are selected.");
                        if (!picked.Any(p => IdValue(p.Id) == IdValue(selected[idx].Id))) picked.Add(selected[idx]);
                    }
                    selected = picked;
                }
            }
            return selected;
        }

        private static void AddGridLine(Document doc, ElementId id, List<CurtainGridLine> all, HashSet<long> byId)
        {
            var gl = doc.GetElement(id) as CurtainGridLine;
            if (gl == null) return;
            var v = IdValue(gl.Id);
            if (byId.Add(v)) all.Add(gl);
        }

        private static bool MullionOnGridLine(Mullion mullion, CurtainGridLine gridLine)
        {
            try
            {
                var mc = mullion.LocationCurve;
                if (mc == null) return false;
                var a = mc.GetEndPoint(0);
                var b = mc.GetEndPoint(1);
                var tol = FromMm(2.0);
                if (gridLine.AllSegmentCurves != null)
                {
                    foreach (Curve seg in gridLine.AllSegmentCurves)
                    {
                        if (seg == null) continue;
                        var p0 = seg.GetEndPoint(0);
                        var p1 = seg.GetEndPoint(1);
                        if ((a.IsAlmostEqualTo(p0, tol) && b.IsAlmostEqualTo(p1, tol)) || (a.IsAlmostEqualTo(p1, tol) && b.IsAlmostEqualTo(p0, tol)))
                            return true;
                    }
                }
                var full = gridLine.FullCurve;
                if (full != null)
                {
                    var mid = (a + b) / 2.0;
                    try
                    {
                        var res = full.Project(mid);
                        if (res != null && res.Distance < tol) return true;
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return false;
        }

        private static List<Mullion> MullionsOnGridLines(Document doc, List<CurtainGrid> grids, List<CurtainGridLine> selected)
        {
            var selectedIds = new HashSet<long>(selected.Select(g => IdValue(g.Id)));
            var result = new List<Mullion>();
            var seen = new HashSet<long>();
            foreach (var cg in grids)
            {
                foreach (var mid in cg.GetMullionIds())
                {
                    var m = doc.GetElement(mid) as Mullion;
                    if (m == null) continue;
                    if (!seen.Add(IdValue(m.Id))) continue;
                    foreach (var gl in selected)
                    {
                        if (MullionOnGridLine(m, gl))
                        {
                            result.Add(m);
                            break;
                        }
                    }
                }
            }
            return result;
        }

        private RevitWritePlan PrepareManageCurtainMullions(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            if (action != "add" && action != "remove" && action != "setType")
                throw new ToolFailure("action must be add, remove, or setType.");
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No items specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                Element host;
                var grids = CurtainGridsOf(doc, item, out host);
                var selected = SelectCurtainGridLines(doc, item, grids);
                if (selected.Count == 0) throw new ToolFailure("No grid lines selected on host #" + IdValue(host.Id) + ".");
                var entry = new JObject
                {
                    ["hostId"] = IdValue(host.Id),
                    ["gridLineIds"] = new JArray(selected.Select(g => IdValue(g.Id))),
                    ["oneSegmentOnly"] = Bool(item, "oneSegmentOnly", false),
                };
                if (item["wallId"] != null && item["wallId"].Type != JTokenType.Null) entry["wallId"] = item["wallId"].DeepClone();
                if (item["roofId"] != null && item["roofId"].Type != JTokenType.Null) entry["roofId"] = item["roofId"].DeepClone();
                if (item["gridIndex"] != null && item["gridIndex"].Type != JTokenType.Null) entry["gridIndex"] = item["gridIndex"].DeepClone();
                MullionType mullionType = null;
                if (action != "remove")
                {
                    mullionType = ResolveType(doc, item, typeof(MullionType), allowDefault: false, typeNameField: "mullionTypeName", typeIdField: "mullionTypeId", what: "mullion type") as MullionType;
                    if (mullionType == null) throw new ToolFailure("Mullion type not found.");
                    entry["mullionTypeId"] = IdValue(mullionType.Id);
                }
                if (action == "add") entry["replaceExisting"] = Bool(item, "replaceExisting", false);
                payloadItems.Add(entry);
                lines.Add((action == "add" ? "Add mullions" : action == "remove" ? "Remove mullions" : "Set mullion type") + " on " + DescribeElement(doc, host) + ": " + selected.Count + " grid line(s)" + (mullionType != null ? ", type «" + (mullionType.Name ?? "") + "»" : "") + (action == "add" && Bool(item, "replaceExisting", false) ? ", replace existing on selection" : ""));
            }
            return Plan("Curtain mullions: " + action, lines.Take(20), new JObject { ["action"] = action, ["items"] = payloadItems });
        }

        private JObject ApplyManageCurtainMullions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "";
            var items = payload["items"] as JArray ?? new JArray();
            var rows = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: curtain mullions", () =>
            {
                foreach (JObject item in items.OfType<JObject>())
                {
                    var row = new JObject { ["hostId"] = item["hostId"] };
                    SubTransaction sub = null;
                    try
                    {
                        Element host;
                        var grids = CurtainGridsOf(doc, item, out host);
                        var selected = new List<CurtainGridLine>();
                        foreach (var gid in Ids(item, "gridLineIds"))
                        {
                            var gl = doc.GetElement(MakeId(gid)) as CurtainGridLine;
                            if (gl == null) throw new ToolFailure("CurtainGridLine #" + gid + " disappeared.");
                            selected.Add(gl);
                        }
                        MullionType mullionType = item["mullionTypeId"] != null ? doc.GetElement(MakeId((long)item["mullionTypeId"])) as MullionType : null;
                        if (action == "add" || action == "setType")
                        {
                            if (mullionType == null) throw new ToolFailure("MullionType is required for " + action + ".");
                        }
                        sub = new SubTransaction(doc);
                        sub.Start();
                        if (action == "remove")
                        {
                            var mullions = MullionsOnGridLines(doc, grids, selected);
                            var removed = 0;
                            var errors = new List<string>();
                            foreach (var m in mullions)
                            {
                                try { var del = doc.Delete(m.Id); if (del != null && del.Count > 0) removed++; }
                                catch (Exception ex) { errors.Add(ex.Message); }
                            }
                            row["removed"] = removed;
                            if (errors.Count > 0) row["errors"] = new JArray(errors.Distinct().Take(5));
                        }
                        else if (action == "setType")
                        {
                            var mullions = MullionsOnGridLines(doc, grids, selected);
                            var changed = 0;
                            foreach (var m in mullions)
                            {
                                try
                                {
                                    if (m.MullionType == null || IdValue(m.MullionType.Id) != IdValue(mullionType.Id))
                                    {
                                        m.MullionType = mullionType;
                                        changed++;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    problems.Add(new JObject { ["hostId"] = item["hostId"], ["mullionId"] = IdValue(m.Id), ["reason"] = ex.Message });
                                }
                            }
                            row["totalMullions"] = mullions.Count;
                            row["changed"] = changed;
                        }
                        else
                        {
                            var replaceExisting = item["replaceExisting"] != null && (bool)item["replaceExisting"];
                            var existingCount = 0;
                            if (replaceExisting)
                            {
                                var existing = MullionsOnGridLines(doc, grids, selected);
                                existingCount = existing.Count;
                                var removed = 0;
                                var deleteErrors = new List<string>();
                                foreach (var m in existing)
                                {
                                    try { var del = doc.Delete(m.Id); if (del != null && del.Count > 0) removed++; }
                                    catch (Exception ex) { deleteErrors.Add(ex.Message); }
                                }
                                row["removed"] = removed;
                                if (deleteErrors.Count > 0) row["deleteErrors"] = new JArray(deleteErrors.Distinct().Take(5));
                            }
                            var oneSegment = item["oneSegmentOnly"] != null && (bool)item["oneSegmentOnly"];
                            var createdIds = new List<long>();
                            var errorsList = new List<string>();
                            foreach (var gl in selected)
                            {
                                var segments = new List<Curve>();
                                try { if (gl.AllSegmentCurves != null) foreach (Curve c in gl.AllSegmentCurves) if (c != null) segments.Add(c); } catch (Exception) { }
                                Curve full = null;
                                try { full = gl.FullCurve; } catch (Exception) { }
                                if (segments.Count == 0 && full != null) segments.Add(full);
                                if (oneSegment && segments.Count > 0) segments = new List<Curve> { segments[0] };
                                var addedForLine = 0;
                                foreach (var seg in segments)
                                {
                                    try
                                    {
                                        var set = gl.AddMullions(seg, mullionType, true);
                                        if (set == null) continue;
                                        foreach (Element mullionEl in set)
                                        {
                                            if (mullionEl == null) continue;
                                            var v = IdValue(mullionEl.Id);
                                            if (createdIds.Contains(v)) continue;
                                            createdIds.Add(v);
                                            addedForLine++;
                                        }
                                    }
                                    catch (Exception ex) { errorsList.Add(ex.Message); }
                                }
                                if (addedForLine == 0 && errorsList.Count > 0 && segments.Count > 0)
                                {
                                    // try full-curve mode as a fallback when segment curves are not accepted
                                    try
                                    {
                                        if (full != null)
                                        {
                                            var set = gl.AddMullions(full, mullionType, oneSegment);
                                            if (set != null)
                                            {
                                                foreach (Element mullionEl in set)
                                                {
                                                    if (mullionEl == null) continue;
                                                    var v = IdValue(mullionEl.Id);
                                                    if (!createdIds.Contains(v)) { createdIds.Add(v); addedForLine++; }
                                                }
                                            }
                                        }
                                    }
                                    catch (Exception ex) { errorsList.Add(ex.Message); }
                                }
                            }
                            row["created"] = createdIds.Count;
                            row["createdIds"] = new JArray(createdIds);
                            if (errorsList.Count > 0) row["errors"] = new JArray(errorsList.Distinct().Take(5));
                            if (RevitToolLogic.ShouldRollbackMullionReplacement(replaceExisting, existingCount, createdIds.Count))
                            {
                                // Atomic replacement: roll back deletions and partial adds so the existing mullions remain
                                // whenever fewer replacements were created than existed (including zero).
                                if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                                sub = null;
                                row["removed"] = 0;
                                row["restoredExisting"] = existingCount;
                                row["ok"] = false;
                                var reason = "Replacement created fewer mullions than existed (" + createdIds.Count + " of " + existingCount + "); the existing mullions were restored." + (errorsList.Count > 0 ? " " + errorsList[0] : "");
                                row["error"] = reason;
                                problems.Add(new JObject { ["hostId"] = item["hostId"], ["reason"] = reason });
                                rows.Add(row);
                                continue;
                            }
                            if (createdIds.Count == 0 && errorsList.Count > 0)
                                problems.Add(new JObject { ["hostId"] = item["hostId"], ["reason"] = errorsList[0] });
                        }
                        sub.Commit();
                        sub = null;
                        row["ok"] = true;
                    }
                    catch (Exception ex)
                    {
                        if (sub != null)
                        {
                            try { if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack(); } catch (Exception) { }
                        }
                        row["ok"] = false;
                        row["error"] = ex.Message;
                        problems.Add(new JObject { ["hostId"] = item["hostId"], ["reason"] = ex.Message });
                    }
                    rows.Add(row);
                }
                return 0;
            }, out warnings);
            var applied = rows.OfType<JObject>().Any(r => r["ok"] != null && (bool)r["ok"]);
            var result = new JObject { ["applied"] = applied, ["action"] = action, ["items"] = rows };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private static List<ElementId> GetMullionIdsSafe(Document doc, List<CurtainGrid> grids)
        {
            var ids = new List<ElementId>();
            foreach (var cg in grids)
            {
                try { foreach (var id in cg.GetMullionIds()) if (id != null) ids.Add(id); }
                catch (Exception) { }
            }
            return ids;
        }

        private RevitReadResult GetCurtainGrid(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            Element host;
            var grids = CurtainGridsOf(doc, args, out host);
            var gridRows = new JArray();
            int totalUGridLines = 0, totalVGridLines = 0, totalMullions = 0, totalPanels = 0;
            for (var gi = 0; gi < grids.Count; gi++)
            {
                var cg = grids[gi];
                var row = new JObject { ["gridIndex"] = gi };
                var uLines = new JArray();
                var vLines = new JArray();
                foreach (var id in cg.GetUGridLineIds())
                {
                    var gl = doc.GetElement(id) as CurtainGridLine;
                    if (gl == null) continue;
                    uLines.Add(new JObject { ["id"] = IdValue(gl.Id), ["lengthMm"] = Round(ToMm(SafeCurveLength(gl.FullCurve)), 2), ["a"] = PointJson(SafeCurvePoint(gl.FullCurve, 0)), ["b"] = PointJson(SafeCurvePoint(gl.FullCurve, 1)) });
                }
                foreach (var id in cg.GetVGridLineIds())
                {
                    var gl = doc.GetElement(id) as CurtainGridLine;
                    if (gl == null) continue;
                    vLines.Add(new JObject { ["id"] = IdValue(gl.Id), ["lengthMm"] = Round(ToMm(SafeCurveLength(gl.FullCurve)), 2), ["a"] = PointJson(SafeCurvePoint(gl.FullCurve, 0)), ["b"] = PointJson(SafeCurvePoint(gl.FullCurve, 1)) });
                }
                var mullions = new JArray();
                foreach (var mid in cg.GetMullionIds())
                {
                    var m = doc.GetElement(mid) as Mullion;
                    if (m == null) continue;
                    var mObj = new JObject
                    {
                        ["id"] = IdValue(m.Id),
                        ["typeId"] = m.MullionType != null ? IdValue(m.MullionType.Id) : -1,
                        ["typeName"] = m.MullionType != null ? (m.MullionType.Name ?? "") : "",
                    };
                    try
                    {
                        if (m.LocationCurve != null)
                        {
                            mObj["a"] = PointJson(m.LocationCurve.GetEndPoint(0));
                            mObj["b"] = PointJson(m.LocationCurve.GetEndPoint(1));
                        }
                    }
                    catch (Exception) { }
                    mullions.Add(mObj);
                }
                var panels = new JArray();
                foreach (var pid in cg.GetPanelIds())
                {
                    var p = doc.GetElement(pid) as Panel;
                    if (p == null) continue;
                    panels.Add(new JObject { ["id"] = IdValue(p.Id), ["typeId"] = p.PanelType != null ? IdValue(p.PanelType.Id) : -1, ["typeName"] = p.PanelType != null ? (p.PanelType.Name ?? "") : "" });
                }
                row["uGridLines"] = uLines;
                row["vGridLines"] = vLines;
                row["mullions"] = mullions;
                row["panels"] = panels;
                row["counts"] = new JObject { ["uGridLines"] = uLines.Count, ["vGridLines"] = vLines.Count, ["gridLines"] = uLines.Count + vLines.Count, ["mullions"] = mullions.Count, ["panels"] = panels.Count };
                totalUGridLines += uLines.Count;
                totalVGridLines += vLines.Count;
                totalMullions += mullions.Count;
                totalPanels += panels.Count;
                gridRows.Add(row);
            }
            var hostObj = new JObject
            {
                ["id"] = IdValue(host.Id),
                ["category"] = CategoryName(host),
                ["name"] = SafeName(host),
                ["isWall"] = host is Wall,
                ["isRoof"] = host is FootPrintRoof,
            };
            return RevitReadResult.FromJson(new JObject
            {
                ["host"] = hostObj,
                ["grids"] = gridRows,
                ["counts"] = new JObject
                {
                    ["grids"] = gridRows.Count,
                    ["uGridLines"] = totalUGridLines,
                    ["vGridLines"] = totalVGridLines,
                    ["gridLines"] = totalUGridLines + totalVGridLines,
                    ["mullions"] = totalMullions,
                    ["panels"] = totalPanels,
                },
            });
        }

        private static double SafeCurveLength(Curve curve)
        {
            try { return curve != null ? curve.Length : 0; } catch (Exception) { return 0; }
        }

        private static XYZ SafeCurvePoint(Curve curve, int index)
        {
            try { return curve != null ? curve.GetEndPoint(index) : null; } catch (Exception) { return null; }
        }
    }
}

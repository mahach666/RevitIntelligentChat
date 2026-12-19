using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        // ---- room diagnostics (shared with create_rooms) ----

        private static string RoomBaseName(Room room)
        {
            if (room == null) return "";
            try
            {
                var p = room.LookupParameter("Name");
                if (p != null) return p.AsString() ?? "";
            }
            catch (Exception) { }
            var full = room.Name ?? "";
            var number = room.Number ?? "";
            if (!string.IsNullOrEmpty(number) && full.EndsWith(" " + number, StringComparison.Ordinal))
                return full.Substring(0, full.Length - number.Length - 1);
            return full;
        }

        private static JObject RoomDiagnosticsJson(Room room)
        {
            var obj = new JObject
            {
                ["id"] = IdValue(room.Id),
                ["name"] = room.Name ?? "",
                ["baseName"] = RoomBaseName(room),
                ["number"] = room.Number ?? "",
                ["level"] = room.Level != null ? room.Level.Name ?? "" : "",
                ["placed"] = room.Area > 1e-9 && room.Level != null,
                ["area_m2"] = Round(room.Area * 0.09290304, 3),
                ["perimeter_mm"] = Round(ToMm(room.Perimeter), 2),
            };
            try
            {
                var options = new SpatialElementBoundaryOptions();
                var loops = room.GetBoundarySegments(options) ?? new List<IList<BoundarySegment>>();
                var closed = 0;
                foreach (var loop in loops)
                {
                    var segs = loop as IList<BoundarySegment> ?? loop.ToList();
                    if (segs.Count == 0) continue;
                    var isClosed = true;
                    try
                    {
                        for (var i = 0; i < segs.Count; i++)
                        {
                            var a = segs[i].GetCurve();
                            var b = segs[(i + 1) % segs.Count].GetCurve();
                            var end = a.GetEndPoint(1);
                            var start = b.GetEndPoint(0);
                            if (!end.IsAlmostEqualTo(start, 1e-4))
                            {
                                // try reversed curve orientation
                                var end2 = a.GetEndPoint(0);
                                var start2 = b.GetEndPoint(1);
                                if (!end2.IsAlmostEqualTo(start2, 1e-4)) { isClosed = false; break; }
                            }
                        }
                    }
                    catch (Exception) { isClosed = false; }
                    if (isClosed) closed++;
                }
                obj["boundaryLoops"] = loops.Count;
                obj["closedLoops"] = closed;
                obj["boundaryClosed"] = loops.Count > 0 && closed == loops.Count;
            }
            catch (Exception ex)
            {
                obj["boundaryError"] = ex.Message;
            }
            return obj;
        }

        // ---- create_topography ----

        private RevitWritePlan PrepareCreateTopography(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No topography items specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var pointsIn = item["points"] as JArray;
                if (pointsIn == null || pointsIn.Count < 3) throw new ToolFailure("Topography requires points with at least three {x,y,z} entries in mm.");
                var points = new List<XYZ>();
                foreach (var token in pointsIn) points.Add(ToXyz(token));
                var distinct = points.Where((p, i) => points.FindIndex(q => q.IsAlmostEqualTo(p, 1e-5)) == i).ToList();
                if (distinct.Count < 3) throw new ToolFailure("Topography points must contain at least three distinct points.");
                // check non-collinearity using XY and XZ/YZ projections
                var nonCollinear = false;
                for (var i = 1; i < distinct.Count && !nonCollinear; i++)
                {
                    for (var j = i + 1; j < distinct.Count; j++)
                    {
                        if ((distinct[i] - distinct[0]).CrossProduct(distinct[j] - distinct[0]).GetLength() > 1e-7)
                        {
                            nonCollinear = true;
                            break;
                        }
                    }
                }
                if (!nonCollinear) throw new ToolFailure("Topography points are collinear.");
                var kindText = Str(item, "kind");
#if REVIT2024_OR_LATER
                var kind = string.IsNullOrWhiteSpace(kindText) ? "Toposolid" : kindText.Trim();
#else
                var kind = string.IsNullOrWhiteSpace(kindText) ? "TopographySurface" : kindText.Trim();
#endif
                if (string.Equals(kind, "TopographySurface", StringComparison.OrdinalIgnoreCase)) kind = "TopographySurface";
                else if (string.Equals(kind, "Toposolid", StringComparison.OrdinalIgnoreCase)) kind = "Toposolid";
                else throw new ToolFailure("Topography kind must be Toposolid or TopographySurface.");
#if !REVIT2024_OR_LATER
                if (kind == "Toposolid")
                    throw new ToolFailure("Toposolid requires Revit 2024 or later; in this Revit version use kind=TopographySurface.");
#endif
                var entry = new JObject
                {
                    ["kind"] = kind,
                    ["name"] = Str(item, "name") ?? "",
                    ["points"] = new JArray(points.Select(PointJson)),
                };
#if REVIT2024_OR_LATER
                if (kind == "Toposolid")
                {
                    ElementType type;
                    try
                    {
                        type = ResolveType(doc, item, typeof(ToposolidType), allowDefault: true, what: "toposolid type");
                    }
                    catch (Exception ex)
                    {
                        throw new ToolFailure("Toposolid type could not be resolved: " + ex.Message + " Create a ToposolidType in the project or use kind=TopographySurface.");
                    }
                    Level level;
                    if (!string.IsNullOrWhiteSpace(Str(item, "level")))
                        level = ResolveLevel(doc, Str(item, "level"));
                    else
                    {
                        var minZ = points.Min(p => p.Z);
                        level = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => Math.Abs(l.Elevation - minZ)).FirstOrDefault() ?? DefaultLevel(doc);
                    }
                    entry["typeId"] = IdValue(type.Id);
                    entry["levelId"] = IdValue(level.Id);
                }
#endif
                payloadItems.Add(entry);
                var line = kind + " topography: " + points.Count + " points";
                var name = Str(item, "name");
                if (!string.IsNullOrWhiteSpace(name)) line += ", name «" + name + "»";
                lines.Add(line);
            }
            return Plan("Create topography: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyCreateTopography(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create topography", () =>
            {
                foreach (JObject item in items.OfType<JObject>())
                {
                    try
                    {
                        var pointArr = (JArray)item["points"];
                        var points = pointArr.Select(t => ToXyz(t)).ToList();
                        var kind = (string)item["kind"] ?? "TopographySurface";
                        Element element = null;
                        if (kind == "Toposolid")
                        {
#if REVIT2024_OR_LATER
                            var typeId = MakeId((long)item["typeId"]);
                            var levelId = MakeId((long)item["levelId"]);
                            element = Toposolid.Create(doc, points, typeId, levelId);
#endif
                        }
                        else
                        {
                            element = TopographySurface.Create(doc, points);
                        }
                        if (element == null) throw new ToolFailure("Revit did not create the " + kind + " element.");
                        var name = (string)item["name"] ?? "";
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            try { element.Name = name; } catch (Exception) { }
                        }
                        var min = new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z));
                        var max = new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z));
                        created.Add(new JObject
                        {
                            ["id"] = IdValue(element.Id),
                            ["kind"] = kind,
                            ["name"] = SafeName(element),
                            ["pointCount"] = points.Count,
                            ["bbox"] = new JObject { ["min"] = PointJson(min), ["max"] = PointJson(max) },
                        });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["kind"] = item["kind"], ["name"] = item["name"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_building_pads ----

        private static List<List<XYZ>> ParsePadLoops(JObject item)
        {
            var loops = new List<List<XYZ>>();
            var loopsIn = item["loops"] as JArray;
            if (loopsIn != null && loopsIn.Count > 0)
            {
                foreach (var loopToken in loopsIn)
                {
                    var lp = loopToken as JArray;
                    if (lp == null) throw new ToolFailure("Each pad loop must be an array of points.");
                    var pts = ReadLoopPoints(lp);
                    if (pts.Count < 3) throw new ToolFailure("The pad loop must contain at least three distinct points.");
                    loops.Add(pts);
                }
            }
            else
            {
                var pts = item["points"] as JArray;
                if (pts == null) throw new ToolFailure("Building pad requires points or loops.");
                var lp = ReadLoopPoints(pts);
                if (lp.Count < 3) throw new ToolFailure("The pad boundary must contain at least three distinct points.");
                loops.Add(lp);
            }
            for (var i = 0; i < loops.Count; i++)
            {
                var area = SignedArea(loops[i]);
                if (Math.Abs(area) < 1e-6) throw new ToolFailure("The pad loop has zero area.");
                if (i == 0 && area < 0) loops[i].Reverse();
                if (i > 0 && area > 0) loops[i].Reverse();
            }
            return loops;
        }

        private RevitWritePlan PrepareCreateBuildingPads(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No building pads specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var level = ResolveLevel(doc, RequiredStr(item, "level"));
                var loops = ParsePadLoops(item);
                var entry = new JObject
                {
                    ["levelId"] = IdValue(level.Id),
                    ["loops"] = new JArray(loops.Select(lp => (JToken)new JArray(lp.Select(p => new JArray(Round(ToMm(p.X), 2), Round(ToMm(p.Y), 2)))))),
                };
                var typeId = OptLong(item, "typeId");
                var typeName = Str(item, "typeName");
                BuildingPadType type = null;
                if (typeId.HasValue)
                {
                    type = doc.GetElement(MakeId(typeId.Value)) as BuildingPadType;
                    if (type == null) throw new ToolFailure("BuildingPadType with id " + typeId.Value + " not found.");
                }
                else if (!string.IsNullOrWhiteSpace(typeName))
                {
                    type = new FilteredElementCollector(doc).OfClass(typeof(BuildingPadType)).Cast<BuildingPadType>()
                        .FirstOrDefault(t => string.Equals(t.Name ?? "", typeName, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(FamilyName(doc, t) + ": " + (t.Name ?? ""), typeName, StringComparison.OrdinalIgnoreCase));
                    if (type == null) throw new ToolFailure("BuildingPadType \"" + typeName + "\" not found.");
                }
                if (type != null) entry["typeId"] = IdValue(type.Id);
                payloadItems.Add(entry);
                lines.Add("Building pad on level " + level.Name + ", " + loops.Sum(l => l.Count) + " point(s) in " + loops.Count + " loop(s)" + (type != null ? ", type «" + (type.Name ?? "") + "»" : ", default pad type"));
            }
            return Plan("Create building pads: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyCreateBuildingPads(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create building pads", () =>
            {
                foreach (JObject item in items.OfType<JObject>())
                {
                    try
                    {
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        if (level == null) throw new ToolFailure("Level not found.");
                        BuildingPadType type = item["typeId"] != null ? doc.GetElement(MakeId((long)item["typeId"])) as BuildingPadType : null;
                        if (type == null)
                            type = new FilteredElementCollector(doc).OfClass(typeof(BuildingPadType)).Cast<BuildingPadType>().FirstOrDefault();
                        if (type == null)
                        {
                            type = BuildingPadType.CreateDefault(doc);
                            if (type == null) throw new ToolFailure("The project has no BuildingPadType and Revit did not create a default one.");
                        }
                        var loopsIn = (JArray)item["loops"];
                        var loops = new List<CurveLoop>();
                        foreach (JArray lp in loopsIn.OfType<JArray>())
                        {
                            var xyz = new List<XYZ>();
                            foreach (JArray p in lp.OfType<JArray>())
                                xyz.Add(new XYZ(FromMm(p[0].Value<double>()), FromMm(p[1].Value<double>()), level.Elevation));
                            var curves = new List<Curve>();
                            for (var i = 0; i < xyz.Count; i++)
                            {
                                var a = xyz[i];
                                var b = xyz[(i + 1) % xyz.Count];
                                if (!a.IsAlmostEqualTo(b)) curves.Add(Line.CreateBound(a, b));
                            }
                            if (curves.Count >= 3) loops.Add(CurveLoop.Create(curves));
                        }
                        if (loops.Count == 0) throw new ToolFailure("No valid pad boundary loops.");
                        var pad = BuildingPad.Create(doc, type.Id, level.Id, loops);
                        if (pad == null) throw new ToolFailure("Revit did not create the building pad.");
                        var bbox = pad.get_BoundingBox(null);
                        created.Add(new JObject
                        {
                            ["id"] = IdValue(pad.Id),
                            ["typeId"] = IdValue(type.Id),
                            ["typeName"] = type.Name ?? "",
                            ["level"] = level.Name ?? "",
                            ["loops"] = loops.Count,
                            ["bbox"] = bbox != null ? new JObject { ["min"] = PointJson(bbox.Min), ["max"] = PointJson(bbox.Max) } : null,
                        });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_room_separation_lines ----

        private static View FindFloorPlanForLevel(Document doc, Level level, JObject args = null)
        {
            var viewId = args != null ? OptLong(args, "viewId") : null;
            if (viewId.HasValue)
            {
                var byId = doc.GetElement(MakeId(viewId.Value)) as ViewPlan;
                if (byId == null) throw new ToolFailure("View with id " + viewId.Value + " not found or is not a plan view.");
                return byId;
            }
            var viewName = args != null ? Str(args, "viewName") : null;
            var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan).ToList();
            if (!string.IsNullOrWhiteSpace(viewName))
            {
                var exact = plans.FirstOrDefault(v => string.Equals(v.Name ?? "", viewName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
                var partial = plans.Where(v => (v.Name ?? "").IndexOf(viewName, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (partial.Count == 1) return partial[0];
                throw new ToolFailure("Floor plan view \"" + viewName + "\" " + (partial.Count == 0 ? "not found." : "is ambiguous."));
            }
            var match = plans.FirstOrDefault(v => v.GenLevel != null && IdValue(v.GenLevel.Id) == IdValue(level.Id));
            if (match != null) return match;
            return plans.FirstOrDefault();
        }

        private RevitWritePlan PrepareCreateRoomSeparationLines(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No room separation lines specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var level = ResolveLevel(doc, RequiredStr(item, "level"));
                var view = FindFloorPlanForLevel(doc, level, item);
                if (view == null) throw new ToolFailure("No non-template floor plan view is available for level " + level.Name + ". Create a floor plan view first.");
                var pathsIn = item["paths"] as JArray;
                if (pathsIn == null || pathsIn.Count == 0) throw new ToolFailure("Room separation item requires paths array.");
                var pathsOut = new JArray();
                var totalSegments = 0;
                foreach (var pathToken in pathsIn)
                {
                    var path = pathToken as JArray;
                    if (path == null || path.Count < 2) throw new ToolFailure("Each room separation path must contain at least two points.");
                    var pts = new List<JToken>();
                    foreach (var p in path)
                    {
                        var xyz = ToXyz(p);
                        pts.Add(new JArray(Round(ToMm(xyz.X), 3), Round(ToMm(xyz.Y), 3)));
                    }
                    // drop consecutive duplicates
                    var clean = new List<JArray>();
                    foreach (JArray p in pts.OfType<JArray>())
                    {
                        if (clean.Count == 0 || !(Math.Abs(clean[clean.Count - 1][0].Value<double>() - p[0].Value<double>()) < 1e-4 && Math.Abs(clean[clean.Count - 1][1].Value<double>() - p[1].Value<double>()) < 1e-4))
                            clean.Add(p);
                    }
                    if (clean.Count < 2) continue;
                    pathsOut.Add(new JArray(clean));
                    totalSegments += clean.Count - 1;
                }
                if (pathsOut.Count == 0) throw new ToolFailure("Room separation paths have no valid segments.");
                payloadItems.Add(new JObject
                {
                    ["levelId"] = IdValue(level.Id),
                    ["viewId"] = IdValue(view.Id),
                    ["paths"] = pathsOut,
                });
                lines.Add("Room separation lines on level " + level.Name + " (view «" + (view.Name ?? "") + "»): " + pathsOut.Count + " path(s), " + totalSegments + " segment(s)");
            }
            return Plan("Create room separation lines: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyCreateRoomSeparationLines(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: room separation lines", () =>
            {
                foreach (JObject item in items.OfType<JObject>())
                {
                    var row = new JObject();
                    try
                    {
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as ViewPlan;
                        if (level == null || view == null) throw new ToolFailure("Level or floor plan view not found.");
                        row["level"] = level.Name ?? "";
                        row["viewId"] = IdValue(view.Id);
                        var plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, level.Elevation));
                        var sketchPlane = SketchPlane.Create(doc, plane);
                        if (sketchPlane == null) throw new ToolFailure("Revit did not create a sketch plane for the room boundary lines.");
                        var curves = new CurveArray();
                        var segmentCount = 0;
                        foreach (JArray path in ((JArray)item["paths"]).OfType<JArray>())
                        {
                            var pts = path.OfType<JArray>().Select(p => new XYZ(FromMm(p[0].Value<double>()), FromMm(p[1].Value<double>()), level.Elevation)).ToList();
                            for (var i = 0; i + 1 < pts.Count; i++)
                            {
                                if (pts[i].IsAlmostEqualTo(pts[i + 1])) continue;
                                curves.Append(Line.CreateBound(pts[i], pts[i + 1]));
                                segmentCount++;
                            }
                        }
                        if (curves.Size == 0) throw new ToolFailure("No valid room separation segments.");
                        var modelCurves = doc.Create.NewRoomBoundaryLines(sketchPlane, curves, view);
                        var ids = new List<long>();
                        if (modelCurves != null)
                        {
                            foreach (ModelCurve mc in modelCurves)
                                if (mc != null) ids.Add(IdValue(mc.Id));
                        }
                        row["created"] = ids.Count;
                        row["segmentCount"] = segmentCount;
                        row["ids"] = new JArray(ids);
                        if (ids.Count == 0) throw new ToolFailure("Revit did not create room separation lines (check that the view is a floor plan and the level elevation matches).");
                        created.Add(row);
                    }
                    catch (Exception ex)
                    {
                        row["error"] = ex.Message;
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["items"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- repair_rooms ----

        private RevitWritePlan PrepareRepairRooms(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No rooms to repair specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var roomId = OptLong(item, "roomId");
                if (!roomId.HasValue) throw new ToolFailure("Every repair_rooms item requires roomId.");
                var room = doc.GetElement(MakeId(roomId.Value)) as Room;
                if (room == null) throw new ToolFailure("Room with id " + roomId.Value + " not found.");
                if (item["point"] == null) throw new ToolFailure("repair_rooms item for room " + roomId.Value + " requires point (new placement point in mm).");
                var point = ToXyz(item["point"]);
                var level = !string.IsNullOrWhiteSpace(Str(item, "level")) ? ResolveLevel(doc, Str(item, "level")) : room.Level;
                if (level == null) throw new ToolFailure("Room " + roomId.Value + " has no level; specify level.");
                var name = Str(item, "name") ?? RoomBaseName(room);
                var number = Str(item, "number") ?? room.Number ?? "";
                payloadItems.Add(new JObject
                {
                    ["roomId"] = roomId.Value,
                    ["levelId"] = IdValue(level.Id),
                    ["x"] = Round(ToMm(point.X), 3),
                    ["y"] = Round(ToMm(point.Y), 3),
                    ["name"] = name,
                    ["number"] = number,
                });
                lines.Add("Recreate room #" + roomId.Value + " «" + (room.Name ?? "") + "» on level " + level.Name + " at " + Round(ToMm(point.X), 0) + "; " + Round(ToMm(point.Y), 0) + " mm → «" + name + "»");
            }
            return Plan("Recreate rooms: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyRepairRooms(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: recreate rooms", () =>
            {
                foreach (JObject item in items.OfType<JObject>())
                {
                    try
                    {
                        var oldId = MakeId((long)item["roomId"]);
                        var oldRoom = doc.GetElement(oldId) as Room;
                        if (oldRoom == null) throw new ToolFailure("Existing room not found.");
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        if (level == null) throw new ToolFailure("Level not found.");
                        var oldName = oldRoom.Name;
                        doc.Delete(oldId);
                        var room = doc.Create.NewRoom(level, new UV(FromMm((double)item["x"]), FromMm((double)item["y"])));
                        if (room == null) throw new ToolFailure("Revit did not create the replacement room.");
                        var name = (string)item["name"];
                        var number = (string)item["number"];
                        if (!string.IsNullOrWhiteSpace(number)) { try { room.Number = number; } catch (Exception) { } }
                        if (!string.IsNullOrWhiteSpace(name)) { try { room.Name = name; } catch (Exception) { } }
                        var info = RoomDiagnosticsJson(room);
                        info["removedRoomId"] = IdValue(oldId);
                        info["oldName"] = oldName ?? "";
                        created.Add(info);
                        if (!(info["placed"] != null && (bool)info["placed"]))
                            problems.Add(new JObject { ["roomId"] = IdValue(room.Id), ["reason"] = "Replacement room is not placed at the specified point (point is outside enclosed boundaries or walls have gaps). Add/fix walls and room separation lines, then retry." });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["roomId"] = item["roomId"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}

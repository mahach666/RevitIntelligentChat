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
        private static ViewFamilyType FindViewFamilyType(Document doc, ViewFamily family)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == family);
        }

        private static View ResolveTemplate(Document doc, JObject args, string idField, string nameField)
        {
            var id = OptLong(args, idField);
            if (id.HasValue)
            {
                var byId = doc.GetElement(MakeId(id.Value)) as View;
                if (byId == null || !byId.IsTemplate)
                    throw new ToolFailure("View template with id " + id.Value + " not found.");
                return byId;
            }
            var name = Str(args, nameField);
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var templates = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v.IsTemplate).ToList();
            var exact = templates.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;
            var partial = templates.Where(v => (v.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1)
                return partial[0];
            throw new ToolFailure("View template «" + name + "» " + (partial.Count == 0 ? "not found." : "is ambiguous: " + string.Join(", ", partial.Take(8).Select(v => v.Name))));
        }

        private static ViewDetailLevel ParseDetailLevel(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "fine": return ViewDetailLevel.Fine;
                case "medium": return ViewDetailLevel.Medium;
                default: return ViewDetailLevel.Coarse;
            }
        }

        private static ViewDiscipline ParseDiscipline(string text)
        {
            ViewDiscipline value;
            if (!Enum.TryParse(text, true, out value))
                throw new ToolFailure("discipline must be Architectural, Structural, Mechanical, Electrical, Plumbing, or Coordination.");
            return value;
        }

        // ---- create_view ----

        private RevitWritePlan PrepareCreateView(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "views").ToList();
            if (items.Count == 0) throw new ToolFailure("No views (views) specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = RequiredStr(item, "kind");
                var name = Str(item, "name");
                var entry = new JObject { ["kind"] = kind, ["name"] = name ?? "" };
                var scale = OptInt(item, "scale");
                if (scale.HasValue)
                {
                    if (scale.Value < 1) throw new ToolFailure("scale must be a positive number (1:N).");
                    entry["scale"] = scale.Value;
                }
                var detail = Str(item, "detailLevel");
                if (!string.IsNullOrWhiteSpace(detail))
                {
                    ParseDetailLevel(detail);
                    entry["detailLevel"] = detail;
                }
                var template = ResolveTemplate(doc, item, "templateId", "templateName");
                if (template != null)
                    entry["templateId"] = IdValue(template.Id);
                string line;
                if (string.Equals(kind, "FloorPlan", StringComparison.OrdinalIgnoreCase) || string.Equals(kind, "CeilingPlan", StringComparison.OrdinalIgnoreCase))
                {
                    var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                    entry["levelId"] = IdValue(level.Id);
                    line = kind + " on level «" + level.Name + "»" + (string.IsNullOrEmpty(name) ? "" : " named «" + name + "»");
                }
                else if (string.Equals(kind, "ThreeD", StringComparison.OrdinalIgnoreCase))
                    line = "3D view (isometric)" + (string.IsNullOrEmpty(name) ? "" : " «" + name + "»");
                else if (string.Equals(kind, "DraftingView", StringComparison.OrdinalIgnoreCase))
                    line = "Drafting view" + (string.IsNullOrEmpty(name) ? "" : " «" + name + "»");
                else if (string.Equals(kind, "Section", StringComparison.OrdinalIgnoreCase))
                {
                    if (item["bboxMin"] == null || item["bboxMax"] == null)
                        throw new ToolFailure("Section requires bboxMin and bboxMax (mm) — the extents of the section volume.");
                    var min = ToXyz(item["bboxMin"]);
                    var max = ToXyz(item["bboxMax"]);
                    var direction = (Str(item, "direction", "south") ?? "south").ToLowerInvariant();
                    if (direction != "north" && direction != "south" && direction != "east" && direction != "west")
                        throw new ToolFailure("direction must be north, south, east, or west.");
                    entry["bboxMin"] = item["bboxMin"].DeepClone();
                    entry["bboxMax"] = item["bboxMax"].DeepClone();
                    entry["direction"] = direction;
                    line = "Section " + direction + ": " + PointJson(min).ToString(Newtonsoft.Json.Formatting.None) + " — " + PointJson(max).ToString(Newtonsoft.Json.Formatting.None) + " mm";
                }
                else if (string.Equals(kind, "Elevation", StringComparison.OrdinalIgnoreCase))
                {
                    if (item["point"] == null) throw new ToolFailure("Elevation requires a point (mm) on the plan.");
                    ToXyz(item["point"]);
                    var direction = (Str(item, "direction", "north") ?? "north").ToLowerInvariant();
                    if (direction != "north" && direction != "south" && direction != "east" && direction != "west")
                        throw new ToolFailure("direction must be north, south, east, or west.");
                    entry["point"] = item["point"].DeepClone();
                    entry["direction"] = direction;
                    line = "Elevation " + direction + " at point " + item["point"].ToString(Newtonsoft.Json.Formatting.None);
                }
                else
                    throw new ToolFailure("kind must be FloorPlan, CeilingPlan, Section, Elevation, ThreeD, or DraftingView.");
                lines.Add(line);
                payloadItems.Add(entry);
            }
            return Plan("Create views: " + payloadItems.Count, lines.Take(20), new JObject { ["views"] = payloadItems });
        }

        private JObject ApplyCreateView(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["views"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create views", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var kind = ((string)item["kind"] ?? "").ToLowerInvariant();
                        View view = null;
                        if (kind == "floorplan")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.FloorPlan);
                            var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                            if (vft == null || level == null) throw new ToolFailure("No floor plan view type or level found.");
                            view = ViewPlan.Create(doc, vft.Id, level.Id);
                        }
                        else if (kind == "ceilingplan")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.CeilingPlan);
                            var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                            if (vft == null || level == null) throw new ToolFailure("No ceiling plan view type or level found.");
                            view = ViewPlan.Create(doc, vft.Id, level.Id);
                        }
                        else if (kind == "threed")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.ThreeDimensional);
                            if (vft == null) throw new ToolFailure("No 3D view type in the project.");
                            view = View3D.CreateIsometric(doc, vft.Id);
                        }
                        else if (kind == "draftingview")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.Drafting);
                            if (vft == null) throw new ToolFailure("No drafting view type in the project.");
                            view = ViewDrafting.Create(doc, vft.Id);
                        }
                        else if (kind == "section")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.Section);
                            if (vft == null) throw new ToolFailure("No section view type in the project.");
                            var min = ToXyz(item["bboxMin"]);
                            var max = ToXyz(item["bboxMax"]);
                            var center = (min + max) / 2.0;
                            var direction = ((string)item["direction"] ?? "south").ToLowerInvariant();
                            var alongY = direction == "east" || direction == "west";
                            var width = alongY ? Math.Abs(max.Y - min.Y) : Math.Abs(max.X - min.X);
                            var height = Math.Abs(max.Z - min.Z);
                            var depth = Math.Max(alongY ? Math.Abs(max.X - min.X) : Math.Abs(max.Y - min.Y), 1.0);
                            XYZ right, up, viewDir;
                            switch (direction)
                            {
                                case "south": right = -XYZ.BasisX; up = XYZ.BasisZ; viewDir = XYZ.BasisY; break;
                                case "east": right = XYZ.BasisY; up = XYZ.BasisZ; viewDir = -XYZ.BasisX; break;
                                case "west": right = -XYZ.BasisY; up = XYZ.BasisZ; viewDir = XYZ.BasisX; break;
                                default: right = XYZ.BasisX; up = XYZ.BasisZ; viewDir = -XYZ.BasisY; break;
                            }
                            var transform = Transform.Identity;
                            transform.Origin = center - viewDir * (depth / 2.0);
                            transform.BasisX = right;
                            transform.BasisY = up;
                            transform.BasisZ = viewDir;
                            var bb = new BoundingBoxXYZ
                            {
                                Min = new XYZ(-width / 2.0, -height / 2.0, 0),
                                Max = new XYZ(width / 2.0, height / 2.0, depth),
                                Transform = transform,
                            };
                            view = ViewSection.CreateSection(doc, vft.Id, bb);
                        }
                        else if (kind == "elevation")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.Elevation);
                            if (vft == null) throw new ToolFailure("No elevation view type in the project.");
                            var ownerPlan = doc.ActiveView as ViewPlan;
                            if (ownerPlan == null || ownerPlan.IsTemplate)
                                ownerPlan = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);
                            if (ownerPlan == null) throw new ToolFailure("Creating an elevation requires a floor plan in the project.");
                            var origin = ToXyz(item["point"]);
                            if (!(item["point"] is JObject po && po["z"] != null))
                                origin = new XYZ(origin.X, origin.Y, ownerPlan.GenLevel != null ? ownerPlan.GenLevel.Elevation : 0);
                            var scale = item["scale"] != null ? (int)item["scale"] : 100;
                            var marker = ElevationMarker.CreateElevationMarker(doc, vft.Id, origin, scale);
                            if (marker == null) throw new ToolFailure("Revit did not create the elevation marker.");
                            var dir = (string)item["direction"] ?? "north";
                            var index = dir == "east" ? 1 : dir == "south" ? 2 : dir == "west" ? 3 : 0;
                            view = marker.CreateElevation(doc, ownerPlan.Id, index);
                        }
                        if (view == null)
                        {
                            problems.Add(new JObject { ["kind"] = item["kind"], ["reason"] = "Revit did not create the view" });
                            continue;
                        }
                        var name = (string)item["name"];
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            try { view.Name = name; } catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["reason"] = "failed to set name: " + ex.Message }); }
                        }
                        if (item["scale"] != null)
                        {
                            try { view.Scale = (int)item["scale"]; } catch (Exception) { }
                        }
                        if (item["detailLevel"] != null)
                        {
                            try { view.DetailLevel = ParseDetailLevel((string)item["detailLevel"]); } catch (Exception) { }
                        }
                        if (item["templateId"] != null)
                        {
                            try { view.ViewTemplateId = MakeId((long)item["templateId"]); } catch (Exception) { }
                        }
                        created.Add(new JObject { ["id"] = IdValue(view.Id), ["name"] = view.Name ?? "", ["type"] = ViewTypeName(view) });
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

        // ---- duplicate_view ----

        private RevitWritePlan PrepareDuplicateView(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args, "viewIds");
            var views = ids.Select(id => doc.GetElement(MakeId(id)) as View).Where(v => v != null).ToList();
            if (views.Count == 0) throw new ToolFailure("The specified views were not found.");
            var option = (Str(args, "option", "withDetailing") ?? "withDetailing").ToLowerInvariant();
            if (option != "duplicate" && option != "dependent" && option != "withdetailing")
                throw new ToolFailure("option must be duplicate, dependent, or withDetailing.");
            var name = Str(args, "name");
            if (!string.IsNullOrWhiteSpace(name) && views.Count != 1)
                throw new ToolFailure("name can only be set for a single view; for multiple views, use prefix/suffix.");
            var prefix = Str(args, "prefix", "");
            var suffix = Str(args, "suffix", "");
            var lines = new List<string>
            {
                "Views to duplicate: " + views.Count + ", option: " + option,
            };
            lines.AddRange(views.Take(5).Select(v => "«" + v.Name + "» (" + ViewTypeName(v) + ") → " + (!string.IsNullOrWhiteSpace(name) ? "«" + name + "»" : "«" + prefix + v.Name + suffix + "»")));
            if (views.Count > 5) lines.Add("…and " + (views.Count - 5) + " more");
            return Plan("Duplicate views: " + views.Count, lines, new JObject
            {
                ["viewIds"] = ToJArray(views.Select(v => IdValue(v.Id))),
                ["option"] = option,
                ["name"] = name ?? "",
                ["prefix"] = prefix ?? "",
                ["suffix"] = suffix ?? "",
            });
        }

        private JObject ApplyDuplicateView(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var optionText = (string)payload["option"];
            var option = optionText == "duplicate" ? ViewDuplicateOption.Duplicate : optionText == "dependent" ? ViewDuplicateOption.AsDependent : ViewDuplicateOption.WithDetailing;
            var name = (string)payload["name"];
            var prefix = (string)payload["prefix"] ?? "";
            var suffix = (string)payload["suffix"] ?? "";
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: duplicate views", () =>
            {
                foreach (var id in Ids(payload, "viewIds"))
                {
                    var view = doc.GetElement(MakeId(id)) as View;
                    if (view == null)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = "view not found" });
                        continue;
                    }
                    try
                    {
                        var newId = view.Duplicate(option);
                        var newView = doc.GetElement(newId) as View;
                        if (newView == null)
                        {
                            problems.Add(new JObject { ["viewId"] = id, ["reason"] = "Revit did not create the view" });
                            continue;
                        }
                        var targetName = !string.IsNullOrWhiteSpace(name) ? name : prefix + (view.Name ?? "") + suffix;
                        if (!string.IsNullOrWhiteSpace(targetName))
                        {
                            try { newView.Name = targetName; } catch (Exception) { }
                        }
                        created.Add(new JObject { ["sourceViewId"] = id, ["id"] = IdValue(newView.Id), ["name"] = newView.Name ?? "" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- apply_view_template / create_view_template ----

        private RevitWritePlan PrepareApplyViewTemplate(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args, "viewIds");
            var views = ids.Select(id => doc.GetElement(MakeId(id)) as View).Where(v => v != null).ToList();
            if (views.Count == 0) throw new ToolFailure("The specified views were not found.");
            var action = (Str(args, "action", "") ?? "").ToLowerInvariant();
            View template = ResolveTemplate(doc, args, "templateId", "templateName");
            if (action == "remove" || (action.Length == 0 && template == null))
            {
                return Plan("Remove view template from " + views.Count + " views", views.Take(5).Select(v => "«" + v.Name + "»").ToList(), new JObject
                {
                    ["viewIds"] = ToJArray(views.Select(v => IdValue(v.Id))),
                    ["remove"] = true,
                });
            }
            if (template == null)
                throw new ToolFailure("Specify the templateId or templateName of the template (or action=remove to remove the template).");
            var lines = new List<string> { "Template: «" + template.Name + "» (id " + IdValue(template.Id) + ")", "Views: " + views.Count };
            lines.AddRange(views.Take(5).Select(v => "«" + v.Name + "» (" + ViewTypeName(v) + ")"));
            return Plan("Apply view template: " + views.Count, lines, new JObject
            {
                ["viewIds"] = ToJArray(views.Select(v => IdValue(v.Id))),
                ["remove"] = false,
                ["templateId"] = IdValue(template.Id),
            });
        }

        private JObject ApplyApplyViewTemplate(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var remove = payload["remove"] != null && (bool)payload["remove"];
            var templateId = remove ? ElementId.InvalidElementId : MakeId((long)payload["templateId"]);
            var applied = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: view template", () =>
            {
                foreach (var id in Ids(payload, "viewIds"))
                {
                    var view = doc.GetElement(MakeId(id)) as View;
                    if (view == null)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = "view not found" });
                        continue;
                    }
                    try
                    {
                        view.ViewTemplateId = templateId;
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied, ["failed"] = problems.Count };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareCreateViewTemplate(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var sourceId = OptLong(args, "sourceViewId");
            if (!sourceId.HasValue) throw new ToolFailure("sourceViewId not specified.");
            var source = doc.GetElement(MakeId(sourceId.Value)) as View;
            if (source == null) throw new ToolFailure("Source view with id " + sourceId.Value + " not found.");
            if (source.IsTemplate) throw new ToolFailure("View " + sourceId.Value + " is already a template.");
            var name = RequiredStr(args, "templateName");
            return Plan("Create view template «" + name + "»", new[] { "From view «" + source.Name + "» (" + ViewTypeName(source) + ")" }, new JObject
            {
                ["sourceViewId"] = sourceId.Value,
                ["templateName"] = name,
            });
        }

        private JObject ApplyCreateViewTemplate(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var source = doc.GetElement(MakeId((long)payload["sourceViewId"])) as View;
            if (source == null) throw new ToolFailure("Source view not found.");
            List<string> warnings;
            View template = null;
            InTransaction(doc, "RevitIntelligentChat: create view template", () =>
            {
                template = source.CreateViewTemplate();
                if (template == null) throw new ToolFailure("Revit did not create a view template from «" + (source.Name ?? "") + "».");
                template.Name = (string)payload["templateName"];
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["templateId"] = IdValue(template.Id), ["name"] = template.Name ?? "" };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- set_view_properties ----

        private RevitWritePlan PrepareSetViewProperties(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Could not determine the view.");
            var payload = new JObject { ["viewId"] = IdValue(view.Id) };
            var lines = new List<string>();
            var name = Str(args, "name");
            if (!string.IsNullOrWhiteSpace(name)) { payload["name"] = name; lines.Add("Name: «" + view.Name + "» → «" + name + "»"); }
            var scale = OptInt(args, "scale");
            if (scale.HasValue) { if (scale.Value < 1) throw new ToolFailure("scale must be positive (1:N)."); payload["scale"] = scale.Value; lines.Add("Scale: 1:" + scale.Value); }
            var detail = Str(args, "detailLevel");
            if (!string.IsNullOrWhiteSpace(detail)) { ParseDetailLevel(detail); payload["detailLevel"] = detail; lines.Add("Detail level: " + detail); }
            var discipline = Str(args, "discipline");
            if (!string.IsNullOrWhiteSpace(discipline)) { ParseDiscipline(discipline); payload["discipline"] = discipline; lines.Add("Discipline: " + discipline); }
            var phaseText = Str(args, "phase");
            if (!string.IsNullOrWhiteSpace(phaseText))
            {
                var phase = ResolvePhase(doc, phaseText);
                payload["phaseId"] = IdValue(phase.Id);
                lines.Add("Phase: " + phase.Name);
            }
            foreach (var flag in new[] { "cropActive", "cropVisible" })
            {
                if (args[flag] != null && args[flag].Type != JTokenType.Null)
                {
                    var value = Bool(args, flag);
                    payload[flag] = value;
                    lines.Add((flag == "cropActive" ? "Crop region active: " : "Show crop region: ") + (value ? "yes" : "no"));
                }
            }
            if (args["cropBoxMin"] != null || args["cropBoxMax"] != null)
            {
                if (args["cropBoxMin"] == null || args["cropBoxMax"] == null)
                    throw new ToolFailure("A view crop box requires both points: cropBoxMin and cropBoxMax.");
                if (view is ViewSheet) throw new ToolFailure("A crop box cannot be set on a sheet.");
                var min = ToXyz(args["cropBoxMin"]);
                var max = ToXyz(args["cropBoxMax"]);
                payload["cropBoxMin"] = args["cropBoxMin"].DeepClone();
                payload["cropBoxMax"] = args["cropBoxMax"].DeepClone();
                lines.Add("Crop box: " + PointJson(min).ToString(Newtonsoft.Json.Formatting.None) + " - " + PointJson(max).ToString(Newtonsoft.Json.Formatting.None) + " mm");
            }
            foreach (var key in new[] { "viewRangeTopOffset", "viewRangeCutOffset", "viewRangeBottomOffset", "viewRangeDepthOffset" })
            {
                if (args[key] == null || args[key].Type == JTokenType.Null) continue;
                if (!(view is ViewPlan)) throw new ToolFailure("View range offsets can only be set on floor plan views.");
                var value = Num(args, key, 0);
                payload[key] = value;
                lines.Add(key + ": " + value.ToString("0.###", CultureInfo.InvariantCulture) + " mm");
            }
            if (args["sectionBoxMin"] != null || args["sectionBoxMax"] != null)
            {
                if (args["sectionBoxMin"] == null || args["sectionBoxMax"] == null)
                    throw new ToolFailure("A section box requires both points: sectionBoxMin and sectionBoxMax.");
                if (!(view is View3D)) throw new ToolFailure("A section box can only be set on a 3D view.");
                var min = ToXyz(args["sectionBoxMin"]);
                var max = ToXyz(args["sectionBoxMax"]);
                payload["sectionBoxMin"] = args["sectionBoxMin"].DeepClone();
                payload["sectionBoxMax"] = args["sectionBoxMax"].DeepClone();
                lines.Add("Section box: " + PointJson(min).ToString(Newtonsoft.Json.Formatting.None) + " - " + PointJson(max).ToString(Newtonsoft.Json.Formatting.None) + " mm");
            }
            if (lines.Count == 0) throw new ToolFailure("No view properties specified.");
            lines.Insert(0, "View: «" + view.Name + "» (" + ViewTypeName(view) + ", id " + IdValue(view.Id) + ")");
            return Plan("Modify view properties", lines, payload);
        }

        private JObject ApplySetViewProperties(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("View not found.");
            var changed = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: view properties", () =>
            {
                if (payload["name"] != null) { view.Name = (string)payload["name"]; changed.Add("name"); }
                if (payload["scale"] != null) { view.Scale = (int)payload["scale"]; changed.Add("scale"); }
                if (payload["detailLevel"] != null) { view.DetailLevel = ParseDetailLevel((string)payload["detailLevel"]); changed.Add("detailLevel"); }
                if (payload["discipline"] != null) { view.Discipline = ParseDiscipline((string)payload["discipline"]); changed.Add("discipline"); }
                if (payload["phaseId"] != null)
                {
                    var p = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
                    if (p != null && !p.IsReadOnly)
                    {
                        p.Set(MakeId((long)payload["phaseId"]));
                        changed.Add("phase");
                    }
                }
                if (payload["cropActive"] != null) { view.CropBoxActive = (bool)payload["cropActive"]; changed.Add("cropActive"); }
                if (payload["cropVisible"] != null) { view.CropBoxVisible = (bool)payload["cropVisible"]; changed.Add("cropVisible"); }
                if (payload["cropBoxMin"] != null && payload["cropBoxMax"] != null)
                {
                    var min = ToXyz(payload["cropBoxMin"]);
                    var max = ToXyz(payload["cropBoxMax"]);
                    view.CropBox = new BoundingBoxXYZ { Min = min, Max = max, Transform = Transform.Identity };
                    changed.Add("cropBox");
                }
                if (view is ViewPlan planForRange)
                {
                    var range = planForRange.GetViewRange();
                    var any = false;
                    var mapping = new[]
                    {
                        Tuple.Create("viewRangeTopOffset", PlanViewPlane.TopClipPlane),
                        Tuple.Create("viewRangeCutOffset", PlanViewPlane.CutPlane),
                        Tuple.Create("viewRangeBottomOffset", PlanViewPlane.BottomClipPlane),
                        Tuple.Create("viewRangeDepthOffset", PlanViewPlane.ViewDepthPlane),
                    };
                    foreach (var pair in mapping)
                    {
                        if (payload[pair.Item1] == null) continue;
                        range.SetOffset(pair.Item2, FromMm((double)payload[pair.Item1]));
                        any = true;
                    }
                    if (any)
                    {
                        planForRange.SetViewRange(range);
                        changed.Add("viewRange");
                    }
                }
                if (payload["sectionBoxMin"] != null && payload["sectionBoxMax"] != null && view is View3D)
                {
                    var min = ToXyz(payload["sectionBoxMin"]);
                    var max = ToXyz(payload["sectionBoxMax"]);
                    var box = new BoundingBoxXYZ { Min = min, Max = max, Transform = Transform.Identity };
                    ((View3D)view).SetSectionBox(box);
                    changed.Add("sectionBox");
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["viewId"] = IdValue(view.Id), ["changed"] = changed };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_view_visibility ----

        private RevitWritePlan PrepareManageViewVisibility(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Could not determine the view.");
            var payload = new JObject { ["viewId"] = IdValue(view.Id) };
            var lines = new List<string>();
            List<long> ResolveCategoryIds(string name, string label)
            {
                var ids = new List<long>();
                foreach (var text in Strings(args, name))
                {
                    var bic = ResolveCategory(doc, text);
                    var id = CategoryId(doc, bic);
                    if (id == ElementId.InvalidElementId || !ids.Contains(IdValue(id)))
                        ids.Add(IdValue(id));
                }
                if (ids.Count > 0) lines.Add(label + ": " + string.Join(", ", ids.Select(id => ((BuiltInCategory)id).ToString())));
                return ids;
            }
            var hideCats = ResolveCategoryIds("hideCategories", "Hide categories");
            var showCats = ResolveCategoryIds("showCategories", "Show categories");
            if (hideCats.Count > 0) payload["hideCategories"] = ToJArray(hideCats);
            if (showCats.Count > 0) payload["showCategories"] = ToJArray(showCats);
            var hideElements = Ids(args, "hideElements");
            var showElements = Ids(args, "showElements");
            if (hideElements.Count > 0) { payload["hideElements"] = ToJArray(hideElements); lines.Add("Hide elements: " + hideElements.Count); }
            if (showElements.Count > 0) { payload["showElements"] = ToJArray(showElements); lines.Add("Show elements: " + showElements.Count); }
            if (doc.IsWorkshared)
            {
                foreach (var pair in new[] { Tuple.Create("hideWorksets", "hideWorksets", "Hide worksets"), Tuple.Create("showWorksets", "showWorksets", "Show worksets") })
                {
                    var names = Strings(args, pair.Item1);
                    if (names.Count == 0) continue;
                    var ids = new List<long>();
                    var table = doc.GetWorksetTable();
                    foreach (var n in names)
                    {
                        var ws = new FilteredWorksetCollector(doc).WherePasses(new WorksetKindFilter(WorksetKind.UserWorkset)).ToWorksets()
                            .FirstOrDefault(w => string.Equals(w.Name, n, StringComparison.OrdinalIgnoreCase) || w.Id.IntegerValue.ToString(CultureInfo.InvariantCulture) == n);
                        if (ws == null) throw new ToolFailure("Workset «" + n + "» not found.");
                        ids.Add(ws.Id.IntegerValue);
                    }
                    payload[pair.Item2] = ToJArray(ids);
                    lines.Add(pair.Item3 + ": " + string.Join(", ", names));
                }
            }
            foreach (var pair in new[] { Tuple.Create("addFilters", "addFilters", "Add filters"), Tuple.Create("removeFilters", "removeFilters", "Remove filters") })
            {
                var names = Strings(args, pair.Item1);
                if (names.Count == 0) continue;
                var ids = new List<long>();
                var filters = new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>().ToList();
                foreach (var n in names)
                {
                    var f = filters.FirstOrDefault(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))
                        ?? filters.FirstOrDefault(x => (x.Name ?? "").IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (f == null) throw new ToolFailure("Filter «" + n + "» not found. List: list_view_filters.");
                    ids.Add(IdValue(f.Id));
                }
                payload[pair.Item2] = ToJArray(ids);
                lines.Add(pair.Item3 + ": " + string.Join(", ", names));
            }
            if (lines.Count == 0) throw new ToolFailure("No visibility changes specified.");
            lines.Insert(0, "View: «" + view.Name + "» (id " + IdValue(view.Id) + ")");
            return Plan("Visibility in view «" + view.Name + "»", lines, payload);
        }

        private JObject ApplyManageViewVisibility(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("View not found.");
            var changes = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: view visibility", () =>
            {
                foreach (var id in Ids(payload, "hideCategories")) { view.SetCategoryHidden(MakeId(id), true); changes++; }
                foreach (var id in Ids(payload, "showCategories")) { view.SetCategoryHidden(MakeId(id), false); changes++; }
                var hideElements = Ids(payload, "hideElements");
                if (hideElements.Count > 0) { view.HideElements(hideElements.Select(MakeId).ToList()); changes++; }
                var showElements = Ids(payload, "showElements");
                if (showElements.Count > 0) { view.UnhideElements(showElements.Select(MakeId).ToList()); changes++; }
                if (doc.IsWorkshared)
                {
                    foreach (var id in Ids(payload, "hideWorksets")) { view.SetWorksetVisibility(new WorksetId((int)id), WorksetVisibility.Hidden); changes++; }
                    foreach (var id in Ids(payload, "showWorksets")) { view.SetWorksetVisibility(new WorksetId((int)id), WorksetVisibility.Visible); changes++; }
                }
                foreach (var id in Ids(payload, "addFilters")) { view.AddFilter(MakeId(id)); changes++; }
                foreach (var id in Ids(payload, "removeFilters")) { view.RemoveFilter(MakeId(id)); changes++; }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["changes"] = changes };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- graphics overrides ----

        private static OverrideGraphicSettings BuildOverrideSettings(JObject obj)
        {
            var ogs = new OverrideGraphicSettings();
            if (obj == null)
                return ogs;
            var colorText = Str(obj, "color");
            byte r, g, b;
            if (!string.IsNullOrWhiteSpace(colorText) && TryParseHexColor(colorText, out r, out g, out b))
            {
                var color = new Color(r, g, b);
                ogs.SetProjectionLineColor(color);
                ogs.SetCutLineColor(color);
                ogs.SetSurfaceForegroundPatternColor(color);
                ogs.SetCutForegroundPatternColor(color);
            }
            if (obj["transparency"] != null && obj["transparency"].Type != JTokenType.Null)
                ogs.SetSurfaceTransparency(Math.Max(0, Math.Min(100, Int(obj, "transparency", 0))));
            if (obj["halftone"] != null && obj["halftone"].Type != JTokenType.Null)
                ogs.SetHalftone(Bool(obj, "halftone", false));
            return ogs;
        }

        private static long ResolveParameterId(Document doc, IEnumerable<BuiltInCategory> categories, string parameterName)
        {
            if (string.IsNullOrWhiteSpace(parameterName))
                throw new ToolFailure("No parameter specified for the filter rule.");
            BuiltInCategory? sampleCategory = categories != null ? categories.Cast<BuiltInCategory?>().FirstOrDefault() : null;
            Element sample = null;
            if (sampleCategory.HasValue)
            {
                sample = new FilteredElementCollector(doc).OfCategory(sampleCategory.Value).WhereElementIsNotElementType().FirstElement();
            }
            else
                sample = new FilteredElementCollector(doc).WhereElementIsNotElementType().FirstElement();
            if (sample == null)
                throw new ToolFailure("No elements available to determine parameter «" + parameterName + "»: add a category with elements.");
            var match = FindParameter(doc, sample, parameterName);
            if (match.Parameter == null)
                throw new ToolFailure("Parameter «" + parameterName + "» not found on elements of category " + CategoryName(sample) + ".");
            return IdValue(match.Parameter.Id);
        }

        private static FilterRule BuildParameterFilterRule(Document doc, IEnumerable<BuiltInCategory> categories, JObject rule)
        {
            var parameter = RequiredStr(rule, "parameter");
            var op = NormalizeOp(Str(rule, "op", "equals"));
            var paramId = MakeId(ResolveParameterId(doc, categories, parameter));
            if (op == "has_value") return ParameterFilterRuleFactory.CreateHasValueParameterRule(paramId);
            if (op == "no_value") return ParameterFilterRuleFactory.CreateHasNoValueParameterRule(paramId);
            var value = Str(rule, "value", "") ?? "";
#if REVIT2023_OR_LATER
            switch (op)
            {
                case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(paramId, value);
                case "not_equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(paramId, value);
                case "contains": return ParameterFilterRuleFactory.CreateContainsRule(paramId, value);
                case "not_contains": return ParameterFilterRuleFactory.CreateNotContainsRule(paramId, value);
                case "starts_with": return ParameterFilterRuleFactory.CreateBeginsWithRule(paramId, value);
                case "ends_with": return ParameterFilterRuleFactory.CreateEndsWithRule(paramId, value);
                case "gt": return ParameterFilterRuleFactory.CreateGreaterRule(paramId, value);
                case "gte": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(paramId, value);
                case "lt": return ParameterFilterRuleFactory.CreateLessRule(paramId, value);
                case "lte": return ParameterFilterRuleFactory.CreateLessOrEqualRule(paramId, value);
                default: throw new ToolFailure("Unknown filter condition: " + op);
            }
#else
            switch (op)
            {
                case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(paramId, value, false);
                case "not_equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(paramId, value, false);
                case "contains": return ParameterFilterRuleFactory.CreateContainsRule(paramId, value, false);
                case "not_contains": return ParameterFilterRuleFactory.CreateNotContainsRule(paramId, value, false);
                case "starts_with": return ParameterFilterRuleFactory.CreateBeginsWithRule(paramId, value, false);
                case "ends_with": return ParameterFilterRuleFactory.CreateEndsWithRule(paramId, value, false);
                case "gt": return ParameterFilterRuleFactory.CreateGreaterRule(paramId, value, false);
                case "gte": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(paramId, value, false);
                case "lt": return ParameterFilterRuleFactory.CreateLessRule(paramId, value, false);
                case "lte": return ParameterFilterRuleFactory.CreateLessOrEqualRule(paramId, value, false);
                default: throw new ToolFailure("Unknown filter condition: " + op);
            }
#endif
        }

        // ---- manage_view_filters ----

        private RevitWritePlan PrepareManageViewFilters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "create" && action != "apply" && action != "remove" && action != "delete")
                throw new ToolFailure("action must be create, apply, remove, or delete.");
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (action == "create")
            {
                var name = RequiredStr(args, "name");
                var categories = ResolveCategories(doc, Strings(args, "categories"));
                if (categories.Count == 0) throw new ToolFailure("Specify the filter categories.");
                var rules = Objects(args, "rules").ToList();
                if (rules.Count == 0) throw new ToolFailure("Specify at least one rule in rules ({parameter, op, value}).");
                var view = ResolveView(doc, args, "viewId", "viewName");
                payload["name"] = name;
                payload["categories"] = ToJArray(categories.Select(c => (long)(int)c));
                payload["rules"] = new JArray(rules.Select(r => r.DeepClone()));
                if (view != null) payload["viewId"] = IdValue(view.Id);
                if (args["override"] is JObject o) payload["override"] = o.DeepClone();
                lines.Add("Create filter «" + name + "»");
                lines.Add("Categories: " + string.Join(", ", categories.Select(c => Category.GetCategory(doc, c)?.Name ?? c.ToString())));
                lines.Add("Rules: " + rules.Count + (view != null ? ", apply to view «" + view.Name + "»" : ""));
            }
            else
            {
                ParameterFilterElement filter = null;
                var filterId = OptLong(args, "filterId");
                if (filterId.HasValue)
                    filter = doc.GetElement(MakeId(filterId.Value)) as ParameterFilterElement;
                var filterName = Str(args, "filterName");
                if (filter == null && !string.IsNullOrWhiteSpace(filterName))
                    filter = new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>()
                        .FirstOrDefault(f => string.Equals(f.Name, filterName, StringComparison.OrdinalIgnoreCase))
                        ?? new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>()
                        .FirstOrDefault(f => (f.Name ?? "").IndexOf(filterName, StringComparison.OrdinalIgnoreCase) >= 0);
                if (filter == null)
                    throw new ToolFailure("Filter not found: specify filterId (ElementId) or filterName. List: list_view_filters.");
                payload["filterId"] = IdValue(filter.Id);
                lines.Add("Filter: «" + filter.Name + "» (id " + IdValue(filter.Id) + ")");
                if (action != "delete")
                {
                    var view = ResolveView(doc, args);
                    if (view == null) throw new ToolFailure("Could not determine the view.");
                    payload["viewId"] = IdValue(view.Id);
                    lines.Add("View: «" + view.Name + "»");
                    if (action == "apply" && args["override"] is JObject o) payload["override"] = o.DeepClone();
                }
            }
            var title = action == "create" ? "Create view filter" : action == "apply" ? "Apply filter to view" : action == "remove" ? "Remove filter from view" : "Delete filter from project";
            return Plan(title, lines, payload);
        }

        private JObject ApplyManageViewFilters(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: view filters", () =>
            {
                if (action == "create")
                {
                    var categories = Ids(payload, "categories").Select(c => MakeId(c)).ToList();
                    var rules = new List<FilterRule>();
                    foreach (JObject rule in (JArray)payload["rules"])
                        rules.Add(BuildParameterFilterRule(doc, categories.Select(id => (BuiltInCategory)IdValue(id)), rule));
                    var filter = ParameterFilterElement.Create(doc, (string)payload["name"], categories, new ElementParameterFilter(rules));
                    if (filter == null) throw new ToolFailure("Revit did not create the filter (the name may already be taken or the rule may be incompatible with the category).");
                    result["filterId"] = IdValue(filter.Id);
                    if (payload["viewId"] != null)
                    {
                        var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                        if (view == null) throw new ToolFailure("View not found.");
                        view.AddFilter(filter.Id);
                        if (payload["override"] is JObject o)
                            view.SetFilterOverrides(filter.Id, BuildOverrideSettings(o));
                    }
                }
                else if (action == "apply")
                {
                    var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                    var filter = doc.GetElement(MakeId((long)payload["filterId"])) as ParameterFilterElement;
                    if (view == null || filter == null) throw new ToolFailure("View or filter not found.");
                    view.AddFilter(filter.Id);
                    if (payload["override"] is JObject o)
                        view.SetFilterOverrides(filter.Id, BuildOverrideSettings(o));
                }
                else if (action == "remove")
                {
                    var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                    if (view == null) throw new ToolFailure("View not found.");
                    view.RemoveFilter(MakeId((long)payload["filterId"]));
                }
                else if (action == "delete")
                {
                    doc.Delete(MakeId((long)payload["filterId"]));
                    result["deleted"] = true;
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- override_graphics / color_by_parameter ----

        private RevitWritePlan PrepareOverrideGraphics(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Could not determine the view.");
            var elementIds = Ids(args, "elementIds");
            var categories = ResolveCategories(doc, Strings(args, "categories"));
            if (elementIds.Count == 0 && categories.Count == 0)
                throw new ToolFailure("Specify elementIds and/or categories.");
            if (args["color"] != null)
            {
                byte r, g, b;
                if (args["color"].Type != JTokenType.Null && !TryParseHexColor((string)args["color"], out r, out g, out b))
                    throw new ToolFailure("color must be in #RRGGBB format.");
            }
            var lines = new List<string> { "View: «" + view.Name + "»" };
            if (elementIds.Count > 0) lines.Add("Elements: " + elementIds.Count);
            if (categories.Count > 0) lines.Add("Categories: " + string.Join(", ", categories.Select(c => Category.GetCategory(doc, c)?.Name ?? c.ToString())));
            lines.Add("Override: color " + (Str(args, "color") ?? "unchanged") + ", transparency " + (args["transparency"] != null ? args["transparency"].ToString() : "unchanged") + ", halftone " + (args["halftone"] != null ? args["halftone"].ToString() : "unchanged"));
            return Plan("Override graphics in view", lines, new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["elementIds"] = ToJArray(elementIds),
                ["categories"] = ToJArray(categories.Select(c => (long)(int)c)),
                ["settings"] = new JObject
                {
                    ["color"] = args["color"] != null ? args["color"].DeepClone() : JValue.CreateNull(),
                    ["transparency"] = args["transparency"] != null ? args["transparency"].DeepClone() : JValue.CreateNull(),
                    ["halftone"] = args["halftone"] != null ? args["halftone"].DeepClone() : JValue.CreateNull(),
                },
            });
        }

        private JObject ApplyOverrideGraphics(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("View not found.");
            var ogs = BuildOverrideSettings((JObject)payload["settings"]);
            var appliedElements = 0;
            var appliedCategories = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: graphics overrides", () =>
            {
                foreach (var id in Ids(payload, "elementIds"))
                {
                    if (doc.GetElement(MakeId(id)) == null) continue;
                    view.SetElementOverrides(MakeId(id), ogs);
                    appliedElements++;
                }
                foreach (var id in Ids(payload, "categories"))
                {
                    view.SetCategoryOverrides(MakeId(id), ogs);
                    appliedCategories++;
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["elements"] = appliedElements, ["categories"] = appliedCategories };
            AddWarnings(result, warnings);
            return result;
        }

        private static readonly string[] DefaultPalette = { "#E64B35", "#4DBBD5", "#00A087", "#3C5488", "#F39B7F", "#8491B4", "#91D1C2", "#DC0000", "#7E6148", "#B09C85" };

        private RevitWritePlan PrepareColorByParameter(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Could not determine the view.");
            var categories = ResolveCategories(doc, Strings(args, "categories"));
            if (categories.Count == 0) throw new ToolFailure("Specify categories.");
            var parameter = RequiredStr(args, "parameter");
            var palette = Strings(args, "palette");
            if (palette.Count == 0) palette = DefaultPalette.ToList();
            foreach (var p in palette)
            {
                byte r, g, b;
                if (!TryParseHexColor(p, out r, out g, out b))
                    throw new ToolFailure("Palette color «" + p + "» is not in #RRGGBB format.");
            }
            bool truncated;
            var query = new JObject { ["categories"] = new JArray(categories.Select(c => (string)c.ToString())) };
            var elements = CollectMatchingElements(doc, query, 20000, out truncated);
            var groups = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
            foreach (var element in elements)
            {
                var match = FindParameter(doc, element, parameter);
                if (match.Parameter == null) continue;
                var value = (ParameterText(match.Parameter) ?? "").Trim();
                if (value.Length == 0) continue;
                List<long> list;
                if (!groups.TryGetValue(value, out list)) { list = new List<long>(); groups[value] = list; }
                list.Add(IdValue(element.Id));
            }
            if (groups.Count == 0) throw new ToolFailure("None of the found elements have values for parameter «" + parameter + "».");
            var mapping = new JArray();
            var payloadGroups = new JArray();
            var lines = new List<string> { "View: «" + view.Name + "», parameter: «" + parameter + "»" };
            var index = 0;
            foreach (var group in groups.OrderByDescending(g => g.Value.Count))
            {
                var color = palette[index % palette.Count];
                index++;
                payloadGroups.Add(new JObject { ["value"] = group.Key, ["color"] = color, ["elementIds"] = ToJArray(group.Value) });
                mapping.Add(new JObject { ["value"] = group.Key, ["color"] = color, ["elements"] = group.Value.Count });
                if (lines.Count < 15) lines.Add("«" + group.Key + "» → " + color + " (" + group.Value.Count + " elements)");
            }
            if (truncated) lines.Add("Processed the first 20000 elements of the categories.");
            return Plan("Color by parameter «" + parameter + "»: " + groups.Count + " values", lines, new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["groups"] = payloadGroups,
            });
        }

        private JObject ApplyColorByParameter(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("View not found.");
            var mapping = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: color by parameter", () =>
            {
                foreach (JObject group in (JArray)payload["groups"])
                {
                    byte r, g, b;
                    TryParseHexColor((string)group["color"], out r, out g, out b);
                    var color = new Color(r, g, b);
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineColor(color);
                    ogs.SetCutLineColor(color);
                    ogs.SetSurfaceForegroundPatternColor(color);
                    ogs.SetCutForegroundPatternColor(color);
                    var count = 0;
                    foreach (var id in Ids(group, "elementIds"))
                    {
                        view.SetElementOverrides(MakeId(id), ogs);
                        count++;
                    }
                    mapping.Add(new JObject { ["value"] = group["value"], ["color"] = group["color"], ["elements"] = count });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["mapping"] = mapping };
            AddWarnings(result, warnings);
            return result;
        }
    }
}


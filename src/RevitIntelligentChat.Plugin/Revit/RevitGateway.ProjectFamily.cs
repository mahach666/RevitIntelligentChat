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
        // ---- create_project ----

        private static string RevitTemplatesRoot(UIApplication app)
        {
            var version = app.Application.VersionNumber ?? "";
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT " + version, "Templates");
            if (Directory.Exists(root))
                return root;
            var alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT " + version, "Family Templates");
            return alt;
        }

        private static bool IsPathUnderRoot(string fullPath, string root)
        {
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRootedTemplateInput(string input, string what)
        {
            try
            {
                return Path.IsPathRooted(input);
            }
            catch (Exception)
            {
                throw new ToolFailure(what + " contains invalid path characters.");
            }
        }

        private static string ResolveTemplateFile(string root, string name, string extension)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var trimmed = name.Trim();
            var rooted = IsRootedTemplateInput(trimmed, "Template");
            if (rooted)
            {
                if (!string.Equals(Path.GetExtension(trimmed), extension, StringComparison.OrdinalIgnoreCase))
                    throw new ToolFailure("Template must have the " + extension + " extension: " + trimmed);
                var fullRooted = Path.GetFullPath(trimmed);
                return File.Exists(fullRooted) ? fullRooted : null;
            }
            else
            {
                if (trimmed.IndexOf("..", StringComparison.Ordinal) >= 0
                    || trimmed.IndexOf('\\') >= 0 || trimmed.IndexOf('/') >= 0 || trimmed.IndexOf(':') >= 0
                    || trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                    throw new ToolFailure("Template must be a file name in the Revit templates folder or a full path to an existing template file.");
            }
            if (!Directory.Exists(root))
                return null;
            var searchRoots = new List<string> { Path.Combine(root, "English"), root };
            foreach (var dir in searchRoots)
            {
                var candidate = Path.Combine(dir, trimmed);
                if (File.Exists(candidate))
                {
                    var full = Path.GetFullPath(candidate);
                    if (!IsPathUnderRoot(full, root))
                        throw new ToolFailure("Template resolved outside the Revit templates folder.");
                    if (!string.Equals(Path.GetExtension(full), extension, StringComparison.OrdinalIgnoreCase))
                        throw new ToolFailure("Template must have the " + extension + " extension: " + full);
                    return full;
                }
            }
            var files = Directory.GetFiles(root, "*" + extension, SearchOption.AllDirectories);
            var exact = files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), trimmed, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                var full = Path.GetFullPath(exact);
                if (!IsPathUnderRoot(full, root))
                    throw new ToolFailure("Template resolved outside the Revit templates folder.");
                return full;
            }
            var partial = files.Where(f => Path.GetFileName(f).IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1)
                return Path.GetFullPath(partial[0]);
            if (partial.Count > 1)
            {
                var english = partial.FirstOrDefault(f => f.IndexOf("\\English\\", StringComparison.OrdinalIgnoreCase) >= 0);
                return Path.GetFullPath(english ?? partial[0]);
            }
            return null;
        }

        private static string ResolveProjectTemplatePath(UIApplication app, string template)
        {
            var root = RevitTemplatesRoot(app);
            if (!string.IsNullOrWhiteSpace(template))
            {
                var path = ResolveTemplateFile(root, template, ".rte");
                if (path == null)
                    throw new ToolFailure("Project template <" + template + "> was not found in " + root + ".");
                return path;
            }
            foreach (var name in new[] { "Default_M_ENU.rte", "Default_M_RUS.rte" })
            {
                var path = ResolveTemplateFile(root, name, ".rte");
                if (path != null)
                    return path;
            }
            if (Directory.Exists(root))
            {
                var first = Directory.GetFiles(root, "*.rte", SearchOption.TopDirectoryOnly).OrderBy(f => f).FirstOrDefault();
                if (first != null)
                    return first;
            }
            throw new ToolFailure("No project templates were found in " + root + ".");
        }

        private RevitWritePlan PrepareCreateProject(UIApplication app, JObject args)
        {
            var path = Path.GetFullPath(RequiredStr(args, "path"));
            if (!path.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("The new project path must end with .rvt.");
            var overwrite = Bool(args, "overwrite", false);
            if (File.Exists(path) && !overwrite)
                throw new ToolFailure("The file already exists: " + path + ". Specify overwrite=true to replace it, or choose a different path.");
            var template = ResolveProjectTemplatePath(app, Str(args, "template"));
            var lines = new List<string>
            {
                "Create project from template: " + template,
                "Save new project as: " + path + (overwrite ? " (overwriting the existing file)" : ""),
            };
            return Plan("Create project \"" + Path.GetFileName(path) + "\"", lines, new JObject
            {
                ["path"] = path,
                ["template"] = template,
                ["overwrite"] = overwrite,
            });
        }

        private JObject ApplyCreateProject(UIApplication app, JObject payload)
        {
            var path = (string)payload["path"];
            var template = (string)payload["template"];
            var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
            Document document = null;
            try
            {
                document = app.Application.NewProjectDocument(template);
                if (document == null)
                    throw new ToolFailure("Revit did not create a project from template " + template + ".");
                var title = document.Title ?? "";
                var options = new SaveAsOptions { OverwriteExistingFile = overwrite };
                document.SaveAs(path, options);
                document.Close(false);
                document = null;
                var info = new FileInfo(path);
                return new JObject
                {
                    ["created"] = true,
                    ["path"] = path,
                    ["title"] = title,
                    ["sizeBytes"] = info.Exists ? info.Length : 0,
                };
            }
            catch (Exception ex)
            {
                if (document != null)
                {
                    try { document.Close(false); } catch (Exception) { }
                }
                if (ex is ToolFailure)
                    throw;
                throw new ToolFailure("Revit could not create project " + path + ": " + ex.Message);
            }
        }

        // ---- set_project_info ----

        private RevitWritePlan PrepareSetProjectInfo(UIApplication app, JObject args)
        {
            RequireDoc(app);
            var payload = new JObject();
            var lines = new List<string>();
            var fields = new[]
            {
                Tuple.Create("name", "Project name"),
                Tuple.Create("number", "Project number"),
                Tuple.Create("status", "Status"),
                Tuple.Create("clientName", "Client"),
                Tuple.Create("address", "Address"),
                Tuple.Create("author", "Author"),
                Tuple.Create("issueDate", "Issue date"),
                Tuple.Create("organizationName", "Organization name"),
                Tuple.Create("organizationDescription", "Organization description"),
                Tuple.Create("buildingName", "Building name"),
            };
            foreach (var field in fields)
            {
                if (args[field.Item1] == null || args[field.Item1].Type == JTokenType.Null)
                    continue;
                var value = args[field.Item1].ToString();
                payload[field.Item1] = value;
                lines.Add(field.Item2 + ": \"" + value + "\"");
            }
            if (lines.Count == 0)
                throw new ToolFailure("No project information fields specified.");
            return Plan("Update project information", lines, payload);
        }

        private JObject ApplySetProjectInfo(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: project information", () =>
            {
                var info = doc.ProjectInformation;
                if (info == null)
                    throw new ToolFailure("Project information is not available in the active document.");
                if (payload["name"] != null) info.Name = (string)payload["name"];
                if (payload["number"] != null) info.Number = (string)payload["number"];
                if (payload["status"] != null) info.Status = (string)payload["status"];
                if (payload["clientName"] != null) info.ClientName = (string)payload["clientName"];
                if (payload["address"] != null) info.Address = (string)payload["address"];
                if (payload["author"] != null) info.Author = (string)payload["author"];
                if (payload["issueDate"] != null) info.IssueDate = (string)payload["issueDate"];
                if (payload["organizationName"] != null) info.OrganizationName = (string)payload["organizationName"];
                if (payload["organizationDescription"] != null) info.OrganizationDescription = (string)payload["organizationDescription"];
                if (payload["buildingName"] != null) info.BuildingName = (string)payload["buildingName"];
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_family ----

        private static string ResolveFamilyTemplatePath(UIApplication app, string template)
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT " + (app.Application.VersionNumber ?? ""), "Family Templates");
            var name = string.IsNullOrWhiteSpace(template) ? "Metric Generic Model.rft" : template.Trim();
            var path = ResolveTemplateFile(root, name, ".rft");
            if (path == null)
                throw new ToolFailure("Family template <" + name + "> was not found in " + root + ".");
            return path;
        }

        private RevitWritePlan PrepareCreateFamily(UIApplication app, JObject args)
        {
            RequireDoc(app);
            var name = RequiredStr(args, "name");
            var path = Path.GetFullPath(RequiredStr(args, "path"));
            if (!path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("The family path must end with .rfa.");
            var overwrite = Bool(args, "overwrite", false);
            if (File.Exists(path) && !overwrite)
                throw new ToolFailure("The file already exists: " + path + ". Specify overwrite=true to replace it, or choose a different path.");
            var template = ResolveFamilyTemplatePath(app, Str(args, "template"));
            var parameters = Objects(args, "parameters").ToList();
            var shapes = Objects(args, "shapes").ToList();
            var lines = new List<string>
            {
                "Create family <" + name + "> from template: " + template,
                "Save to: " + path + (overwrite ? " (overwriting the existing file)" : ""),
                "Parameters: " + parameters.Count + ", shapes: " + shapes.Count,
                Bool(args, "load", true) ? "Load into the active project: yes" : "Load into the active project: no",
            };
            return Plan("Create family <" + name + ">", lines, new JObject
            {
                ["name"] = name,
                ["path"] = path,
                ["template"] = template,
                ["overwrite"] = overwrite,
                ["typeName"] = Str(args, "typeName") ?? name,
                ["load"] = Bool(args, "load", true),
                ["parameters"] = new JArray(parameters.Select(p => p.DeepClone())),
                ["shapes"] = new JArray(shapes.Select(s => s.DeepClone())),
            });
        }

#if REVIT2022_OR_LATER
        private static ForgeTypeId FamilySpecTypeId(string type)
        {
            switch ((type ?? "Text").Trim().ToLowerInvariant())
            {
                case "number": return SpecTypeId.Number;
                case "integer": return SpecTypeId.Int.Integer;
                case "length": return SpecTypeId.Length;
                case "area": return SpecTypeId.Area;
                case "volume": return SpecTypeId.Volume;
                case "angle": return SpecTypeId.Angle;
                case "yesno": return SpecTypeId.Boolean.YesNo;
                default: return SpecTypeId.String.Text;
            }
        }
#else
        private static ParameterType FamilyParameterType(string type)
        {
            switch ((type ?? "Text").Trim().ToLowerInvariant())
            {
                case "number": return ParameterType.Number;
                case "integer": return ParameterType.Integer;
                case "length": return ParameterType.Length;
                case "area": return ParameterType.Area;
                case "volume": return ParameterType.Volume;
                case "angle": return ParameterType.Angle;
                case "yesno": return ParameterType.YesNo;
                default: return ParameterType.Text;
            }
        }
#endif

        private static double ParseFamilyNumber(JToken value, string what)
        {
            if (value == null || value.Type == JTokenType.Null)
                return 0;
            if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float)
                return value.Value<double>();
            var text = (value.Type == JTokenType.String ? (string)value : value.ToString(Newtonsoft.Json.Formatting.None)) ?? "";
            double number;
            if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                throw new ToolFailure("Parameter value <" + text + "> for " + what + " is not a number.");
            return number;
        }

        private static void SetFamilyParameterValue(FamilyManager manager, FamilyParameter parameter, string type, JToken value, string name)
        {
            if (value == null || value.Type == JTokenType.Null)
                return;
            switch ((type ?? "Text").Trim().ToLowerInvariant())
            {
                case "number":
                    manager.Set(parameter, ParseFamilyNumber(value, name));
                    break;
                case "integer":
                    manager.Set(parameter, (int)Math.Round(ParseFamilyNumber(value, name)));
                    break;
                case "length":
                    manager.Set(parameter, FromMm(ParseFamilyNumber(value, name)));
                    break;
                case "area":
                    manager.Set(parameter, ParseFamilyNumber(value, name) * Math.Pow(FromMm(1000), 2));
                    break;
                case "volume":
                    manager.Set(parameter, ParseFamilyNumber(value, name) * Math.Pow(FromMm(1000), 3));
                    break;
                case "angle":
                    manager.Set(parameter, ParseFamilyNumber(value, name) * Math.PI / 180.0);
                    break;
                case "yesno":
                    var text = value.Type == JTokenType.Boolean ? (value.Value<bool>() ? "true" : "false") : (value.ToString() ?? "");
                    manager.Set(parameter, string.Equals(text.Trim(), "true", StringComparison.OrdinalIgnoreCase) || text.Trim() == "1" || text.Trim() == "да" ? 1 : 0);
                    break;
                default:
                    manager.Set(parameter, value.Type == JTokenType.String ? (string)value : value.ToString(Newtonsoft.Json.Formatting.None));
                    break;
            }
        }

        private static CurveArray RectangleCurveArray(XYZ min, XYZ max)
        {
            var array = new CurveArray();
            var p0 = new XYZ(min.X, min.Y, min.Z);
            var p1 = new XYZ(max.X, min.Y, min.Z);
            var p2 = new XYZ(max.X, max.Y, min.Z);
            var p3 = new XYZ(min.X, max.Y, min.Z);
            array.Append(Line.CreateBound(p0, p1));
            array.Append(Line.CreateBound(p1, p2));
            array.Append(Line.CreateBound(p2, p3));
            array.Append(Line.CreateBound(p3, p0));
            return array;
        }

        private static CurveArray PolygonCurveArray(IList<XYZ> points, double z)
        {
            if (points.Count < 3)
                throw new ToolFailure("A prism requires at least three profile points.");
            // Ensure counter-clockwise orientation in the XY plane.
            double area = 0;
            for (var i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                area += a.X * b.Y - b.X * a.Y;
            }
            var ordered = area < 0 ? points.Reverse().ToList() : points.ToList();
            var array = new CurveArray();
            for (var i = 0; i < ordered.Count; i++)
            {
                var a = ordered[i];
                var b = ordered[(i + 1) % ordered.Count];
                array.Append(Line.CreateBound(new XYZ(a.X, a.Y, z), new XYZ(b.X, b.Y, z)));
            }
            return array;
        }

        private static void AddCircleCurveArray(CurveArrArray array, XYZ center, double radius)
        {
            var curves = new CurveArray();
            curves.Append(Arc.Create(new XYZ(center.X, center.Y, center.Z), radius, 0, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY));
            array.Append(curves);
        }

        private static int AddFamilyShapes(Document familyDoc, IEnumerable<JObject> shapes)
        {
            var count = 0;
            foreach (var shape in shapes)
            {
                var type = (Str(shape, "type", "box") ?? "box").ToLowerInvariant();
                var isSolid = !Bool(shape, "void", false);
                CurveArrArray profileArray;
                double baseZ;
                double height;
                if (type == "box")
                {
                    if (shape["min"] == null || shape["max"] == null)
                        throw new ToolFailure("A box shape requires min and max points (mm).");
                    var min = ToXyz(shape["min"]);
                    var max = ToXyz(shape["max"]);
                    var lo = new XYZ(Math.Min(min.X, max.X), Math.Min(min.Y, max.Y), Math.Min(min.Z, max.Z));
                    var hi = new XYZ(Math.Max(min.X, max.X), Math.Max(min.Y, max.Y), Math.Max(min.Z, max.Z));
                    if (hi.X - lo.X <= 1e-6 || hi.Y - lo.Y <= 1e-6 || hi.Z - lo.Z <= 1e-6)
                        throw new ToolFailure("A box shape must have positive size in all directions.");
                    baseZ = lo.Z;
                    height = hi.Z - lo.Z;
                    profileArray = new CurveArrArray();
                    profileArray.Append(RectangleCurveArray(lo, hi));
                }
                else if (type == "cylinder")
                {
                    if (shape["center"] == null)
                        throw new ToolFailure("A cylinder shape requires center (mm).");
                    var center = ToXyz(shape["center"]);
                    var radius = FromMm(Num(shape, "radius", 0));
                    height = FromMm(Num(shape, "height", 0));
                    if (radius <= 0 || height <= 0)
                        throw new ToolFailure("A cylinder shape requires positive radius and height (mm).");
                    baseZ = center.Z;
                    profileArray = new CurveArrArray();
                    AddCircleCurveArray(profileArray, center, radius);
                }
                else if (type == "prism")
                {
                    var points = new List<XYZ>();
                    var token = shape["points"];
                    if (token is JArray arr)
                    {
                        foreach (var item in arr)
                            points.Add(ToXyz(item));
                    }
                    if (points.Count < 3)
                        throw new ToolFailure("A prism shape requires points (at least three XY points in mm).");
                    baseZ = FromMm(Num(shape, "baseZ", 0));
                    height = FromMm(Num(shape, "height", 0));
                    if (height <= 0)
                        throw new ToolFailure("A prism shape requires positive height (mm).");
                    profileArray = new CurveArrArray();
                    profileArray.Append(PolygonCurveArray(points, baseZ));
                }
                else
                {
                    throw new ToolFailure("Unknown shape type <" + type + ">. Supported types: box, cylinder, prism.");
                }
                var sketchPlane = SketchPlane.Create(familyDoc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, baseZ)));
                familyDoc.FamilyCreate.NewExtrusion(isSolid, profileArray, sketchPlane, height);
                count++;
            }
            return count;
        }

        private JObject ApplyCreateFamily(UIApplication app, JObject payload)
        {
            var projectDoc = RequireDoc(app);
            var path = (string)payload["path"];
            var template = (string)payload["template"];
            var name = (string)payload["name"];
            var typeName = Str(payload, "typeName") ?? name;
            var load = payload["load"] == null || (bool)payload["load"];
            Document familyDoc = null;
            List<string> warnings = new List<string>();
            try
            {
                familyDoc = app.Application.NewFamilyDocument(template);
                if (familyDoc == null)
                    throw new ToolFailure("Revit did not create a family document from template " + template + ".");
                var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
                var shapeCount = 0;
                InTransaction(familyDoc, "RevitIntelligentChat: create family", () =>
                {
                    var manager = familyDoc.FamilyManager;
                    if (manager.CurrentType == null)
                        manager.NewType(string.IsNullOrWhiteSpace(typeName) ? name : typeName);
                    else if (!string.IsNullOrWhiteSpace(typeName) && !string.Equals(manager.CurrentType.Name, typeName, StringComparison.Ordinal))
                    {
                        try { manager.RenameCurrentType(typeName); }
                        catch (Exception)
                        {
                            // The template may already use this type name or forbid renaming: keep the existing type name.
                        }
                    }
                    var added = new List<KeyValuePair<FamilyParameter, JObject>>();
                    foreach (var item in Objects(payload, "parameters"))
                    {
                        var parameterName = RequiredStr(item, "name");
                        var parameterType = Str(item, "type", "Text") ?? "Text";
                        var instance = Bool(item, "instance", false);
#if REVIT2022_OR_LATER
                        var parameter = manager.AddParameter(parameterName, GroupTypeId.Data, FamilySpecTypeId(parameterType), instance);
#else
                        var parameter = manager.AddParameter(parameterName, BuiltInParameterGroup.PG_DATA, FamilyParameterType(parameterType), instance);
#endif
                        SetFamilyParameterValue(manager, parameter, parameterType, item["value"], parameterName);
                        added.Add(new KeyValuePair<FamilyParameter, JObject>(parameter, item));
                    }
                    foreach (var pair in added)
                    {
                        var formula = Str(pair.Value, "formula");
                        if (!string.IsNullOrWhiteSpace(formula))
                            manager.SetFormula(pair.Key, formula);
                    }
                    shapeCount = AddFamilyShapes(familyDoc, Objects(payload, "shapes"));
                    return 0;
                }, out warnings);
                var options = new SaveAsOptions { OverwriteExistingFile = overwrite };
                familyDoc.SaveAs(path, options);
                familyDoc.Close(false);
                familyDoc = null;
                var result = new JObject
                {
                    ["applied"] = true,
                    ["path"] = path,
                    ["name"] = name,
                    ["shapes"] = shapeCount,
                    ["loaded"] = false,
                };
                if (load)
                {
                    Family family = null;
                    var loadWarnings = new List<string>();
                    InTransaction(projectDoc, "RevitIntelligentChat: load created family", () =>
                    {
                        projectDoc.LoadFamily(path, out family);
                        return 0;
                    }, out loadWarnings);
                    warnings.AddRange(loadWarnings);
                    if (family == null)
                    {
                        family = new FilteredElementCollector(projectDoc).OfClass(typeof(Family)).Cast<Family>()
                            .FirstOrDefault(f => string.Equals(f.Name, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)
                                || string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                    }
                    if (family == null)
                        throw new ToolFailure("The family was saved to " + path + " but Revit did not load it into the active project.");
                    var types = new JArray();
                    foreach (var id in family.GetFamilySymbolIds())
                    {
                        var symbol = projectDoc.GetElement(id) as FamilySymbol;
                        if (symbol != null)
                            types.Add(new JObject { ["id"] = IdValue(symbol.Id), ["name"] = symbol.Name ?? "" });
                    }
                    result["loaded"] = true;
                    result["familyId"] = IdValue(family.Id);
                    result["familyName"] = family.Name ?? "";
                    result["types"] = types;
                }
                AddWarnings(result, warnings);
                return result;
            }
            catch (Exception ex)
            {
                if (familyDoc != null)
                {
                    try { familyDoc.Close(false); } catch (Exception) { }
                }
                if (ex is ToolFailure)
                    throw;
                throw new ToolFailure("Revit could not create family " + name + ": " + ex.Message);
            }
        }

        // ---- place_schedules_on_sheet ----

        private RevitWritePlan PreparePlaceSchedulesOnSheet(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var placements = Objects(args, "placements").ToList();
            if (placements.Count == 0)
                throw new ToolFailure("No placements (placements) specified.");
            var items = new JArray();
            var lines = new List<string>();
            foreach (var item in placements)
            {
                var sheetId = OptLong(item, "sheetId");
                if (!sheetId.HasValue)
                    throw new ToolFailure("Each placement must have sheetId.");
                var sheet = doc.GetElement(MakeId(sheetId.Value)) as ViewSheet;
                if (sheet == null)
                    throw new ToolFailure("Sheet with id " + sheetId.Value + " not found.");
                var schedule = ResolveSchedule(doc, item);
                var entry = new JObject { ["sheetId"] = IdValue(sheet.Id), ["scheduleId"] = IdValue(schedule.Id) };
                if (item["point"] != null && item["point"].Type != JTokenType.Null)
                {
                    ToXyz(item["point"]);
                    entry["point"] = item["point"].DeepClone();
                }
                items.Add(entry);
                lines.Add("Schedule <" + schedule.Name + "> to sheet <" + sheet.SheetNumber + " " + sheet.Name + ">" + (entry["point"] != null ? " at point " + item["point"].ToString(Newtonsoft.Json.Formatting.None) : " (auto placement)"));
            }
            return Plan("Place schedules on sheets: " + items.Count, lines.Take(20), new JObject { ["placements"] = items });
        }

        private JObject ApplyPlaceSchedulesOnSheet(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["placements"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: place schedules on sheets", () =>
            {
                var autoIndex = 0;
                foreach (JObject item in items)
                {
                    try
                    {
                        var sheetId = (long)item["sheetId"];
                        var sheet = doc.GetElement(MakeId(sheetId)) as ViewSheet;
                        var schedule = doc.GetElement(MakeId((long)item["scheduleId"])) as ViewSchedule;
                        if (sheet == null || schedule == null)
                        {
                            problems.Add(new JObject { ["sheetId"] = sheetId, ["reason"] = "sheet or schedule not found" });
                            continue;
                        }
                        XYZ point;
                        if (item["point"] != null && item["point"].Type != JTokenType.Null)
                            point = ToXyz(item["point"]);
                        else
                        {
                            point = new XYZ(FromMm(20), FromMm(250) - autoIndex * FromMm(80), 0);
                            autoIndex++;
                        }
                        var instance = ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, point);
                        if (instance != null)
                            created.Add(new JObject
                            {
                                ["scheduleInstanceId"] = IdValue(instance.Id),
                                ["sheetId"] = sheetId,
                                ["scheduleId"] = IdValue(schedule.Id),
                                ["scheduleName"] = schedule.Name ?? "",
                                ["point"] = PointJson(instance.Point),
                            });
                        else
                            problems.Add(new JObject { ["sheetId"] = sheetId, ["scheduleId"] = IdValue(schedule.Id), ["reason"] = "Revit did not place the schedule on the sheet" });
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
    }
}

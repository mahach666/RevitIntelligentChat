using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

        private static string ResolveTemplateFile(string root, string name, string extension)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var trimmed = name.Trim();
            var rooted = RevitTemplatePaths.IsRooted(trimmed, "Template");
            if (rooted)
            {
                if (!string.Equals(Path.GetExtension(trimmed), extension, StringComparison.OrdinalIgnoreCase))
                    throw new ToolFailure("Template must have the " + extension + " extension: " + trimmed);
                var fullRooted = Path.GetFullPath(trimmed);
                return File.Exists(fullRooted) ? fullRooted : null;
            }
            RevitTemplatePaths.ValidateTemplateArgument(trimmed, false);
            if (!Directory.Exists(root))
                return null;
            var searchRoots = new List<string> { Path.Combine(root, "English"), root };
            foreach (var dir in searchRoots)
            {
                var candidate = Path.Combine(dir, trimmed);
                if (File.Exists(candidate))
                {
                    var full = Path.GetFullPath(candidate);
                    if (!RevitTemplatePaths.IsUnderRoot(full, root))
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
                if (!RevitTemplatePaths.IsUnderRoot(full, root))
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
            var root = FamilyTemplatesRoot(app);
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
            JObject definition = null;
            var definitionPathToken = args["definitionPath"];
            if (definitionPathToken != null && definitionPathToken.Type != JTokenType.Null && definitionPathToken.Type != JTokenType.String)
                throw new ToolFailure("Family definition path field \"definitionPath\" must be a string.");
            var definitionPath = Str(args, "definitionPath");
            var definitionFromFile = false;
            if (!string.IsNullOrWhiteSpace(definitionPath))
            {
                definitionPath = Path.GetFullPath(definitionPath);
                var pathError = RevitFamilyDefinitionLimits.ValidateDefinitionFile(definitionPath);
                if (pathError != null) throw new ToolFailure(pathError);
                try { definition = JObject.Parse(File.ReadAllText(definitionPath, Encoding.UTF8)); }
                catch (Exception ex) { throw new ToolFailure("Could not read family definition " + definitionPath + ": " + ex.Message); }
                var defError = RevitFamilyDefinitionLimits.ValidateDefinition(definition, true);
                if (defError != null) throw new ToolFailure(defError);
                definitionFromFile = true;
            }
            else if (args["definition"] != null && args["definition"].Type != JTokenType.Null)
            {
                var inlineDefinition = args["definition"] as JObject;
                if (inlineDefinition == null)
                    throw new ToolFailure("Family definition field \"definition\" must be a JSON object returned by get_family_definition.");
                definition = (JObject)inlineDefinition.DeepClone();
                var defError = RevitFamilyDefinitionLimits.ValidateDefinition(definition, false);
                if (defError != null) throw new ToolFailure(defError);
            }
            var explicitTemplate = Str(args, "template");
            long? parsedCategoryId = null;
            var categoryText = Str(args, "category");
            if (!string.IsNullOrWhiteSpace(categoryText))
            {
                long categoryId;
                if (!long.TryParse(categoryText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out categoryId))
                {
                    BuiltInCategory bic;
                    if (!Enum.TryParse(categoryText.Trim(), true, out bic))
                        throw new ToolFailure("category \"" + categoryText + "\" is not a BuiltInCategory name (OST_Doors, OST_Windows, ...) or numeric category id.");
                    categoryId = (long)bic;
                }
                parsedCategoryId = categoryId;
            }
            // Only tag-fallback categories are assigned explicitly on the family document: dedicated
            // templates already carry their category and arbitrary reassignment can be rejected by Revit.
            long? requestedCategoryId = definition == null && parsedCategoryId.HasValue && RevitFamilyTemplateCatalog.IsTagFallbackCategory(parsedCategoryId.Value)
                ? parsedCategoryId
                : null;
            string template;
            string templateNotice = null;
            if (!string.IsNullOrWhiteSpace(explicitTemplate))
                template = ResolveFamilyTemplatePath(app, explicitTemplate);
            else if (definition != null)
                template = ResolveTemplateForDefinition(app, definition, out templateNotice);
            else if (parsedCategoryId.HasValue)
            {
                var placementText = Str(args, "placementType") ?? "";
                if (string.IsNullOrWhiteSpace(placementText) && RevitFamilyTemplateCatalog.IsTagFallbackCategory(parsedCategoryId.Value))
                    placementText = "ViewBased";
                var pseudoDefinition = new JObject
                {
                    ["categoryId"] = parsedCategoryId.Value,
                    ["placementType"] = placementText,
                };
                template = ResolveTemplateForDefinition(app, pseudoDefinition, out templateNotice);
            }
            else
                template = ResolveFamilyTemplatePath(app, null);
            var parameters = Objects(args, "parameters").ToList();
            var shapes = Objects(args, "shapes").ToList();
            var lines = new List<string>
            {
                "Create family <" + name + "> from template: " + template,
                "Save to: " + path + (overwrite ? " (overwriting the existing file)" : ""),
            };
            if (definition != null)
            {
                var defParams = definition["parameters"] as JArray;
                var defTypes = definition["types"] as JArray;
                var defForms = definition["forms"] as JArray;
                var defCurves = definition["curves"] as JArray;
                var defRefs = definition["referencePlanes"] as JArray;
                var defConn = definition["connectors"] as JArray;
                lines.Add("Recreate from definition: " + (defTypes != null ? defTypes.Count : 0) + " type(s), "
                    + (defParams != null ? defParams.Count : 0) + " parameter(s), "
                    + (defRefs != null ? defRefs.Count : 0) + " reference plane(s), "
                    + (defCurves != null ? defCurves.Count : 0) + " curve(s), "
                    + (defForms != null ? defForms.Count : 0) + " form(s), "
                    + (defConn != null ? defConn.Count : 0) + " connector(s)");
            }
            else
            {
                lines.Add("Parameters: " + parameters.Count + ", shapes: " + shapes.Count);
            }
            if (!string.IsNullOrWhiteSpace(templateNotice)) lines.Add(templateNotice);
            if (definition != null) lines.Add("Strict mode: " + (Bool(args, "strict", false) ? "fail and do not save on any reported problem" : "off"));
            lines.Add(Bool(args, "load", true) ? "Load into the active project: yes" : "Load into the active project: no");
            var payload = new JObject
            {
                ["name"] = name,
                ["path"] = path,
                ["template"] = template,
                ["overwrite"] = overwrite,
                ["typeName"] = Str(args, "typeName") ?? name,
                ["load"] = Bool(args, "load", true),
                ["strict"] = Bool(args, "strict", false),
                ["parameters"] = new JArray(parameters.Select(p => p.DeepClone())),
                ["shapes"] = new JArray(shapes.Select(s => s.DeepClone())),
            };
            if (!string.IsNullOrWhiteSpace(templateNotice)) payload["templateNotice"] = templateNotice;
            if (requestedCategoryId.HasValue) payload["categoryId"] = requestedCategoryId.Value;
            if (definition != null)
            {
                if (definitionFromFile) payload["definitionPath"] = definitionPath;
                else payload["definition"] = definition;
            }
            return Plan("Create family <" + name + ">", lines, payload);
        }

        private static string FamilyTemplatesRoot(UIApplication app)
        {
            try
            {
                var configured = app.Application.FamilyTemplatePath;
                if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
                    return configured;
            }
            catch (Exception) { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT " + (app.Application.VersionNumber ?? ""), "Family Templates");
        }

        private static string ResolveFamilyTemplateFromMap(UIApplication app, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative)) return null;
            var root = FamilyTemplatesRoot(app);
            if (!Directory.Exists(root)) return null;
            var candidates = new List<string>();
            try
            {
                candidates.Add(Path.GetFullPath(Path.Combine(root, relative)));
                foreach (var languageDir in Directory.GetDirectories(root))
                    candidates.Add(Path.GetFullPath(Path.Combine(languageDir, relative)));
                var englishDir = Path.Combine(root, "English");
                if (Directory.Exists(englishDir))
                    candidates.Add(Path.GetFullPath(Path.Combine(englishDir, relative)));
            }
            catch (Exception)
            {
                return null;
            }
            foreach (var candidate in candidates)
            {
                if (RevitTemplatePaths.IsUnderRoot(candidate, root) && File.Exists(candidate))
                    return candidate;
            }
            var byName = ResolveTemplateFile(root, Path.GetFileName(relative), ".rft");
            if (byName != null) return byName;
            return null;
        }

        private static string ResolveGenericTemplateForPlacement(UIApplication app, string placement)
        {
            var relative = RevitFamilyTemplateCatalog.GetGenericForPlacement(placement);
            return ResolveFamilyTemplateFromMap(app, relative)
                ?? ResolveFamilyTemplateFromMap(app, RevitFamilyTemplateCatalog.GetGenericForPlacement(""));
        }

        private static string ResolveTemplateForDefinition(UIApplication app, JObject definition, out string notice, bool allowGeneric = true)
        {
            notice = null;
            long categoryId = 0;
            var categoryToken = definition != null ? definition["categoryId"] : null;
            if (categoryToken != null && categoryToken.Type == JTokenType.Integer)
                long.TryParse(categoryToken.ToString(), out categoryId);
            var placement = definition != null ? ((string)definition["placementType"] ?? "") : "";
            string relative;
            if (categoryId != 0 && RevitFamilyTemplateCatalog.TryGetExact(categoryId, placement, out relative))
            {
                var exact = ResolveFamilyTemplateFromMap(app, relative);
                if (exact != null) return exact;
                notice = "Template note: exact template for category " + categoryId + " / " + placement + " was not found; searching fallbacks.";
            }
            if (categoryId != 0)
            {
                foreach (var same in RevitFamilyTemplateCatalog.GetSameCategory(categoryId))
                {
                    var sameCategory = ResolveFamilyTemplateFromMap(app, same);
                    if (sameCategory != null)
                    {
                        notice = "Template note: no exact template for category " + categoryId + " / " + placement + "; using same-category template " + Path.GetFileName(sameCategory) + " (placement may differ).";
                        return sameCategory;
                    }
                }
            }
            if (allowGeneric)
            {
                var generic = ResolveGenericTemplateForPlacement(app, placement);
                if (generic != null)
                {
                    notice = "Template note: category template not found; using generic placement template " + Path.GetFileName(generic) + " (category will be adjusted if allowed).";
                    return generic;
                }
            }
            return ResolveFamilyTemplatePath(app, null);
        }

        private static string ResolveTemplateForDefinition(UIApplication app, JObject definition)
        {
            string notice;
            return ResolveTemplateForDefinition(app, definition, out notice);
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

        private JObject ApplyCreateFamily(UIApplication app, JObject payload, CancellationToken ct = default)
        {
            var projectDoc = RequireDoc(app);
            var path = (string)payload["path"];
            var template = (string)payload["template"];
            var name = (string)payload["name"];
            var typeName = Str(payload, "typeName") ?? name;
            var load = payload["load"] == null || (bool)payload["load"];
            var definition = payload["definition"] as JObject;
            var definitionPath = Str(payload, "definitionPath");
            if (definition == null && !string.IsNullOrWhiteSpace(definitionPath))
            {
                definitionPath = Path.GetFullPath(definitionPath);
                var pathError = RevitFamilyDefinitionLimits.ValidateDefinitionFile(definitionPath);
                if (pathError != null) throw new ToolFailure(pathError);
                try { definition = JObject.Parse(File.ReadAllText(definitionPath, Encoding.UTF8)); }
                catch (Exception ex) { throw new ToolFailure("Could not read family definition " + definitionPath + ": " + ex.Message); }
                var defError = RevitFamilyDefinitionLimits.ValidateDefinition(definition, true);
                if (defError != null) throw new ToolFailure(defError);
            }
            var strict = payload["strict"] != null && payload["strict"].Type != JTokenType.Null && payload["strict"].Value<bool>();
            var templateNotice = Str(payload, "templateNotice");
            Document familyDoc = null;
            List<string> warnings = new List<string>();
            var definitionWarnings = new List<string>();
            var definitionProblems = new List<string>();
            var categoryWarnings = new List<string>();
            JObject definitionSummary = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(templateNotice)) warnings.Add(templateNotice);
                familyDoc = app.Application.NewFamilyDocument(template);
                if (familyDoc == null)
                    throw new ToolFailure("Revit did not create a family document from template " + template + ".");
                var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
                var shapeCount = 0;
                if (definition != null)
                {
                    ct.ThrowIfCancellationRequested();
                    definitionSummary = ApplyFamilyDefinition(app, projectDoc, familyDoc, definition, payload, definitionWarnings, definitionProblems, 0, ct);
                    if (definitionSummary["formsCreated"] != null) shapeCount = (int)definitionSummary["formsCreated"];
                    if (strict && definitionProblems.Count > 0)
                        throw new ToolFailure("Strict mode: family recreation reported " + definitionProblems.Count + " problem(s); the family was not saved. First problems: " + string.Join(" | ", definitionProblems.Take(5)));
                }
                else
                {
                    InTransaction(familyDoc, "RevitIntelligentChat: create family", () =>
                    {
                        if (payload["categoryId"] != null)
                        {
                            var wantedCategoryId = MakeId((long)payload["categoryId"]);
                            var ownerFamily = familyDoc.OwnerFamily;
                            if (ownerFamily != null && (ownerFamily.FamilyCategory == null || IdValue(ownerFamily.FamilyCategory.Id) != IdValue(wantedCategoryId)))
                            {
                                try
                                {
                                    ownerFamily.FamilyCategoryId = wantedCategoryId;
                                }
                                catch (Exception ex)
                                {
                                    categoryWarnings.Add("Could not assign family category " + IdValue(wantedCategoryId) + ": " + ex.Message + "; the family keeps the template category " + (ownerFamily.FamilyCategory != null ? ownerFamily.FamilyCategory.Name : "(none)") + ".");
                                }
                            }
                        }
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
                    if (categoryWarnings.Count > 0) warnings.AddRange(categoryWarnings);
                }
                ct.ThrowIfCancellationRequested();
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
                if (definitionSummary != null) result["definitionSummary"] = definitionSummary;
                if (load)
                {
                    ct.ThrowIfCancellationRequested();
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
                var allWarnings = new List<string>(warnings);
                allWarnings.AddRange(definitionWarnings);
                if (definition != null)
                {
                    var complete = definitionProblems.Count == 0;
                    result["complete"] = complete;
                    result["status"] = complete ? "complete" : "partial";
                    result["problemCount"] = definitionProblems.Count;
                    result["warningCount"] = allWarnings.Count;
                    if (definitionProblems.Count > 100) result["problemsTruncated"] = definitionProblems.Count - 100;
                    if (definitionProblems.Count > 0) result["problems"] = new JArray(definitionProblems.Take(100));
                }
                if (allWarnings.Count > 50) result["warningsTruncated"] = allWarnings.Count - 50;
                AddWarnings(result, allWarnings.Take(50).ToList());
                return result;
            }
            catch (Exception ex)
            {
                if (familyDoc != null)
                {
                    try { familyDoc.Close(false); } catch (Exception) { }
                }
                if (ex is ToolFailure) throw;
                if (ex is OperationCanceledException) throw;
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

        /// <summary>Moves a new schedule to the first free place inside the sheet. Returns why there is none, or null.</summary>
        private static string MoveScheduleToFreePlace(Document doc, ViewSheet sheet, ScheduleSheetInstance instance, BoundingBoxXYZ bounds)
        {
            var box = instance.get_BoundingBox(sheet);
            if (box == null) return "Not placed: Revit did not report the size of the schedule. Pass point to place it.";
            var gap = FromMm(5);
            var occupied = new List<double[]>();
            foreach (Viewport viewport in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(Viewport)))
            {
                var outline = viewport.GetBoxOutline();
                occupied.Add(new[] { outline.MinimumPoint.X - gap, outline.MinimumPoint.Y - gap, outline.MaximumPoint.X + gap, outline.MaximumPoint.Y + gap });
            }
            foreach (ScheduleSheetInstance other in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(ScheduleSheetInstance)))
            {
                if (other.Id == instance.Id || other.IsTitleblockRevisionSchedule) continue;
                var b = other.get_BoundingBox(sheet);
                if (b != null) occupied.Add(new[] { b.Min.X - gap, b.Min.Y - gap, b.Max.X + gap, b.Max.Y + gap });
            }
            var width = box.Max.X - box.Min.X;
            var height = box.Max.Y - box.Min.Y;
            var margin = FromMm(10);
            var place = SheetDrawingRules.FindFreeTopLeft(bounds.Min.X + margin, bounds.Min.Y + margin, bounds.Max.X - margin, bounds.Max.Y - margin,
                width, height, FromMm(10), occupied);
            if (place == null)
                return "Not placed: no free place inside the sheet for a schedule of " + (width * 304.8).ToString("0.#", CultureInfo.InvariantCulture) + " x " +
                    (height * 304.8).ToString("0.#", CultureInfo.InvariantCulture) + " mm. Filter or split it, use another sheet, or pass point.";
            instance.Point = instance.Point + new XYZ(place[0] - box.Min.X, place[1] - box.Max.Y, 0);
            return null;
        }

        private JObject ApplyPlaceSchedulesOnSheet(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["placements"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            var autoWarnings = new List<string>();
            var affectedSheets = new HashSet<long>();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: place schedules on sheets", () =>
            {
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
                        var bounds = SheetViewportBounds(doc, sheet);
                        var explicitPoint = item["point"] != null && item["point"].Type != JTokenType.Null;
                        var point = explicitPoint ? ToXyz(item["point"]) : new XYZ(bounds.Min.X, bounds.Max.Y, 0);
                        var instance = ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, point);
                        if (instance != null)
                        {
                            // The size of a schedule is known only after it is on the sheet.
                            doc.Regenerate();
                            var refusal = explicitPoint ? null : MoveScheduleToFreePlace(doc, sheet, instance, bounds);
                            if (refusal != null)
                            {
                                doc.Delete(instance.Id);
                                problems.Add(new JObject { ["sheetId"] = sheetId, ["scheduleId"] = IdValue(schedule.Id), ["scheduleName"] = schedule.Name ?? "", ["reason"] = refusal });
                                continue;
                            }
                            affectedSheets.Add(sheetId);
                            created.Add(new JObject
                            {
                                ["scheduleInstanceId"] = IdValue(instance.Id),
                                ["sheetId"] = sheetId,
                                ["scheduleId"] = IdValue(schedule.Id),
                                ["scheduleName"] = schedule.Name ?? "",
                                ["point"] = PointJson(instance.Point),
                            });
                            try
                            {
                                var bb = explicitPoint ? instance.get_BoundingBox(sheet) : null;
                                if (bb != null && bounds != null)
                                {
                                    var eps = 1e-4;
                                    if (bb.Min.X < bounds.Min.X - eps || bb.Min.Y < bounds.Min.Y - eps || bb.Max.X > bounds.Max.X + eps || bb.Max.Y > bounds.Max.Y + eps)
                                        autoWarnings.Add("Schedule '" + (schedule.Name ?? "") + "' on sheet " + sheet.SheetNumber + " extends outside the sheet bounds");
                                }
                            }
                            catch (Exception)
                            {
                            }
                        }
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
            warnings = warnings ?? new List<string>();
            warnings.AddRange(autoWarnings);
            foreach (var sid in affectedSheets)
            {
                try
                {
                    var sheet = doc.GetElement(MakeId(sid)) as ViewSheet;
                    if (sheet != null) warnings.AddRange(SheetLayoutWarnings(doc, sheet));
                }
                catch (Exception)
                {
                }
            }
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings.Distinct().ToList());
            return result;
        }
    }
}

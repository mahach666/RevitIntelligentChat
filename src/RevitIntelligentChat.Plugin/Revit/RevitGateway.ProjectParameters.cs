using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        // ---- project parameter type/group helpers (compatible with Revit 2020-2027) ----

#if REVIT2022_OR_LATER
        private static ForgeTypeId ResolveSpecTypeId(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "text": return SpecTypeId.String.Text;
                case "integer": return SpecTypeId.Int.Integer;
                case "number": return SpecTypeId.Number;
                case "length": return SpecTypeId.Length;
                case "area": return SpecTypeId.Area;
                case "volume": return SpecTypeId.Volume;
                case "angle": return SpecTypeId.Angle;
                case "url": return SpecTypeId.String.Url;
                case "multilinetext": return SpecTypeId.String.MultilineText;
                case "yesno": return SpecTypeId.Boolean.YesNo;
                case "pipesize": return SpecTypeId.PipeSize;
                case "pipingslope": return SpecTypeId.PipingSlope;
                case "mass": return SpecTypeId.Mass;
                case "massperunitlength": return SpecTypeId.MassPerUnitLength;
                case "areaforce": return SpecTypeId.AreaForce;
                case "force": return SpecTypeId.Force;
                case "hvacairflow": return SpecTypeId.AirFlow;
                case "hvacvelocity": return SpecTypeId.HvacVelocity;
                case "hvactemperature": return SpecTypeId.HvacTemperature;
                case "hvacpressure": return SpecTypeId.HvacPressure;
                case "hvacpower": return SpecTypeId.HvacPower;
                case "forceperlength": return SpecTypeId.PointSpringCoefficient;
                case "moment": return SpecTypeId.Moment;
                case "currency": return SpecTypeId.Currency;
                default:
                    throw new ToolFailure("Unknown parameterType \"" + text + "\". Use Text, Integer, Number, Length, Area, Volume, Angle, URL, MultilineText, YesNo, PipeSize, PipingSlope, Mass, MassPerUnitLength, AreaForce, Force, ForcePerLength, Moment, Currency, Image, HVACAirflow, HVACVelocity, HVACTemperature, HVACPressure or HVACPower.");
            }
        }

        private static string DescribeSpecTypeId(ForgeTypeId id)
        {
            if (id == null) return "";
            var tokens = new[]
            {
                "Text", "Integer", "Number", "Length", "Area", "Volume", "Angle", "URL", "MultilineText", "YesNo",
                "PipeSize", "PipingSlope", "Mass", "MassPerUnitLength", "AreaForce", "Force", "HVACAirflow",
                "HVACVelocity", "HVACTemperature", "HVACPressure", "HVACPower",
                "ForcePerLength", "Moment", "Currency",
            };
            foreach (var token in tokens)
            {
                try
                {
                    if (ResolveSpecTypeId(token).TypeId == id.TypeId) return token;
                }
                catch (Exception) { }
            }
            try { return LabelUtils.GetLabelForSpec(id); }
            catch (Exception) { return id.TypeId; }
        }
#endif

        private static string NormalizeGroupKey(string name)
        {
            var text = (name ?? "").Trim();
            if (text.StartsWith("PG_", StringComparison.OrdinalIgnoreCase)) text = text.Substring(3);
            return new string(text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        private static readonly Dictionary<string, string> GroupAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "curtaingrid1", "CurtainGridn1" },
            { "curtaingrid2", "CurtainGridn2" },
            { "curtainmullion1", "CurtainMullionn1" },
            { "curtainmullion2", "CurtainMullionn2" },
            { "profile1", "Profilen1" },
            { "profile2", "Profilen2" },
        };

#if REVIT2024_OR_LATER
        private static IEnumerable<PropertyInfo> GroupTypeIdProperties()
        {
            return typeof(GroupTypeId).GetProperties(BindingFlags.Public | BindingFlags.Static)
                .Where(p => p.PropertyType == typeof(ForgeTypeId));
        }

        private static ForgeTypeId ResolveGroupTypeId(string text)
        {
            var raw = string.IsNullOrWhiteSpace(text) ? "PG_DATA" : text.Trim();
            var key = NormalizeGroupKey(raw);
            string modern = null;
            if (GroupAliases.TryGetValue(key, out var alias)) modern = alias;
            if (modern == null)
            {
                foreach (var prop in GroupTypeIdProperties())
                {
                    if (string.Equals(prop.Name, raw, StringComparison.OrdinalIgnoreCase) || NormalizeGroupKey(prop.Name) == key)
                    {
                        modern = prop.Name;
                        break;
                    }
                }
            }
            if (modern == null)
                throw new ToolFailure("Unknown parameter group \"" + text + "\" (use a BuiltInParameterGroup name such as PG_DATA or a GroupTypeId name such as Data).");
            var found = GroupTypeIdProperties().FirstOrDefault(p => string.Equals(p.Name, modern, StringComparison.OrdinalIgnoreCase));
            if (found == null)
                throw new ToolFailure("Unknown parameter group \"" + text + "\".");
            return (ForgeTypeId)found.GetValue(null);
        }

        private static string DescribeGroupTypeId(ForgeTypeId id)
        {
            if (id == null) return "";
            foreach (var prop in GroupTypeIdProperties())
            {
                var value = prop.GetValue(null) as ForgeTypeId;
                if (value != null && value.TypeId == id.TypeId)
                {
                    var chars = new List<char>();
                    foreach (var c in prop.Name)
                    {
                        if (char.IsUpper(c) && chars.Count > 0) chars.Add('_');
                        chars.Add(char.ToUpperInvariant(c));
                    }
                    return "PG_" + new string(chars.ToArray());
                }
            }
            return id.TypeId;
        }
#endif

#if !REVIT2025_OR_LATER
#pragma warning disable CS0618
        private static BuiltInParameterGroup ParseLegacyGroup(string text)
        {
            var raw = string.IsNullOrWhiteSpace(text) ? "PG_DATA" : text.Trim();
            BuiltInParameterGroup group;
            if (Enum.TryParse(raw, true, out group)) return group;
            var key = NormalizeGroupKey(raw);
            if (GroupAliases.TryGetValue(key, out var modernKey)) key = NormalizeGroupKey(modernKey);
            foreach (BuiltInParameterGroup candidate in Enum.GetValues(typeof(BuiltInParameterGroup)))
            {
                if (NormalizeGroupKey(candidate.ToString()) == key) return candidate;
            }
            throw new ToolFailure("Unknown parameter group \"" + text + "\" (use a BuiltInParameterGroup name such as PG_DATA, PG_TEXT or PG_IDENTITY_DATA).");
        }
#pragma warning restore CS0618
#endif

        // ---- get_project_parameters ----

        private RevitReadResult GetProjectParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var rows = new List<object[]>();
            var it = doc.ParameterBindings.ForwardIterator();
            while (it.MoveNext())
            {
                try
                {
                    var def = it.Key;
                    var binding = it.Current as Binding;
                    var idef = def as InternalDefinition;
                    var edef = def as ExternalDefinition;
                    var guid = "";
                    try
                    {
                        if (edef != null) guid = edef.GUID.ToString();
                        else if (idef != null)
                        {
                            // SharedParameterElement definitions expose their GUID through the element.
                            foreach (var spe in new FilteredElementCollector(doc).OfClass(typeof(SharedParameterElement)).Cast<SharedParameterElement>())
                            {
                                if (string.Equals(spe.Name, def.Name, StringComparison.OrdinalIgnoreCase))
                                {
                                    var sdef = spe.GetDefinition() as InternalDefinition;
                                    if (sdef != null && idef != null && sdef.Id == idef.Id) { guid = spe.GuidValue.ToString(); break; }
                                }
                            }
                        }
                    }
                    catch (Exception) { }
                    var catNames = new List<string>();
                    var eb = binding as ElementBinding;
                    if (eb != null)
                    {
                        try
                        {
                            foreach (Category c in eb.Categories)
                                catNames.Add(c.Name ?? IdValue(c.Id).ToString());
                        }
                        catch (Exception) { }
                    }
                    string typeLabel, groupLabel;
#if REVIT2022_OR_LATER
                    typeLabel = DescribeSpecTypeId(def.GetDataType());
#if REVIT2024_OR_LATER
                    groupLabel = DescribeGroupTypeId(def.GetGroupTypeId());
#else
                    var groupTypeId = def.GetGroupTypeId();
                    groupLabel = groupTypeId == null ? "" : groupTypeId.TypeId;
#endif
#else
                    typeLabel = idef != null ? idef.ParameterType.ToString() : "";
                    groupLabel = idef != null ? idef.ParameterGroup.ToString() : "";
#endif
                    rows.Add(new object[]
                    {
                        def.Name ?? "",
                        typeLabel,
                        binding is TypeBinding ? "type" : binding is InstanceBinding ? "instance" : "",
                        groupLabel,
                        guid,
                        catNames.Count,
                        string.Join("; ", catNames),
                    });
                }
                catch (Exception)
                {
                }
            }
            rows = rows.OrderBy(r => (string)r[0], StringComparer.OrdinalIgnoreCase).ToList();
            return RevitReadResult.FromTable(new RevitTable("Project parameters", new[] { "name", "parameterType", "binding", "group", "guid", "categoryCount", "categories" }, rows));
        }

        // ---- manage_project_parameters ----

        private static BuiltInCategory ParseBuiltInCategory(string text, string what)
        {
            BuiltInCategory bic;
            if (!Enum.TryParse(text, true, out bic))
                throw new ToolFailure(what + ": unknown category \"" + text + "\".");
            return bic;
        }

        private RevitWritePlan PrepareManageProjectParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "bind").ToLowerInvariant();
            if (action == "unbind")
            {
                var names = Strings(args, "names").Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (names.Count == 0) throw new ToolFailure("names array is required for unbind.");
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var it0 = doc.ParameterBindings.ForwardIterator();
                while (it0.MoveNext())
                {
                    var def0 = it0.Key as Definition;
                    if (def0 != null && names.Contains((def0.Name ?? "").Trim(), StringComparer.OrdinalIgnoreCase)) present.Add((def0.Name ?? "").Trim());
                }
                if (present.Count == 0) throw new ToolFailure("No project parameter binding matches: " + string.Join(", ", names) + ".");
                return Plan("Unbind project parameters: " + present.Count, present.Select(n => "Unbind \"" + n + "\"").ToList(), new JObject { ["action"] = "unbind", ["names"] = new JArray(present.Cast<object>().ToArray()) });
            }
            if (action != "bind")
                throw new ToolFailure("action must be bind or unbind.");
            var file = RequiredStr(args, "sharedParametersFile");
            if (string.IsNullOrWhiteSpace(file))
                throw new ToolFailure("sharedParametersFile is required.");
            file = Path.GetFullPath(file);
            var groupName = Str(args, "groupName", "RevitIntelligentChat");
            var specs = Objects(args, "parameters").ToList();
            if (specs.Count == 0)
                throw new ToolFailure("parameters array is required.");
            var entries = new JArray();
            var lines = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in specs)
            {
                var name = (RequiredStr(item, "name") ?? "").Trim();
                if (name.Length == 0)
                    throw new ToolFailure("Each parameter requires a non-empty name.");
                if (!seen.Add(name))
                    throw new ToolFailure("Duplicate parameter name in the request: " + name + ".");
                var typeText = RequiredStr(item, "parameterType");
                string canonicalType;
#if REVIT2022_OR_LATER
                if (string.Equals(typeText, "image", StringComparison.OrdinalIgnoreCase)) canonicalType = "Image";
                else
                try { canonicalType = DescribeSpecTypeId(ResolveSpecTypeId(typeText)); }
                catch (ToolFailure e) { throw new ToolFailure("Parameter \"" + name + "\": " + e.Message); }
#else
                ParameterType ptype;
                if (!Enum.TryParse(typeText, true, out ptype) || ptype == ParameterType.Invalid)
                    throw new ToolFailure("Parameter \"" + name + "\": unknown parameterType \"" + typeText + "\".");
                canonicalType = ptype.ToString();
#endif
                var bindingText = (Str(item, "binding", "instance") ?? "instance").ToLowerInvariant();
                if (bindingText != "instance" && bindingText != "type")
                    throw new ToolFailure("Parameter \"" + name + "\": binding must be instance or type.");
                var categories = ResolveCategories(doc, Strings(item, "categories"));
                if (categories.Count == 0)
                    throw new ToolFailure("Parameter \"" + name + "\": at least one valid category is required.");
                var groupText = Str(item, "group", "PG_DATA");
                string canonicalGroup;
#if REVIT2025_OR_LATER
                try { ResolveGroupTypeId(groupText); canonicalGroup = groupText; }
                catch (ToolFailure e) { throw new ToolFailure("Parameter \"" + name + "\": " + e.Message); }
#else
                canonicalGroup = ParseLegacyGroup(groupText).ToString();
#endif
                var guid = Guid.Empty;
                var guidText = OptStr(item, "guid");
                if (!string.IsNullOrWhiteSpace(guidText) && !Guid.TryParse(guidText, out guid))
                    throw new ToolFailure("Parameter \"" + name + "\": guid is not a valid GUID.");
                var entry = new JObject
                {
                    ["name"] = name,
                    ["parameterType"] = canonicalType,
                    ["binding"] = bindingText,
                    ["categories"] = new JArray(categories.Select(c => (object)c.ToString())),
                    ["group"] = canonicalGroup,
                    ["description"] = OptStr(item, "description") ?? "",
                    ["userModifiable"] = Bool(item, "userModifiable", true),
                    ["hideWhenNoValue"] = Bool(item, "hideWhenNoValue", false),
                };
                if (guid != Guid.Empty) entry["guid"] = guid.ToString();
                entries.Add(entry);
                if (lines.Count < 25)
                    lines.Add(name + " (" + canonicalType + ", " + bindingText + ", " + categories.Count + " categories, " + canonicalGroup + ")");
            }
            if (lines.Count == 0) lines.Add("No parameters to bind.");
            return Plan("Bind project parameters: " + entries.Count + " → " + file,
                lines, new JObject { ["sharedParametersFile"] = file, ["groupName"] = groupName, ["entries"] = entries });
        }

        private static Category FindCategory(Document doc, BuiltInCategory bic)
        {
            try
            {
                var cat = doc.Settings.Categories.get_Item(bic);
                if (cat != null) return cat;
            }
            catch (Exception) { }
            foreach (Category c in doc.Settings.Categories)
                if (IdValue(c.Id) == (long)(int)bic) return c;
            return null;
        }

        private JObject ApplyManageProjectParameters(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            if (string.Equals((string)payload["action"], "unbind", StringComparison.OrdinalIgnoreCase))
            {
                var names = ((JArray)payload["names"]).Select(t => (string)t).ToList();
                var unbound = new JArray();
                var missing = new JArray();
                List<string> unbindWarnings;
                InTransaction(doc, "RevitIntelligentChat: unbind project parameters", () =>
                {
                    var toRemove = new List<Definition>();
                    var map = doc.ParameterBindings;
                    var it = map.ForwardIterator();
                    var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while (it.MoveNext())
                    {
                        var def = it.Key as Definition;
                        if (def == null) continue;
                        var nm = (def.Name ?? "").Trim();
                        if (names.Contains(nm, StringComparer.OrdinalIgnoreCase)) { toRemove.Add(def); found.Add(nm); }
                    }
                    foreach (var def in toRemove)
                    {
                        if (map.Remove(def)) unbound.Add(def.Name ?? "");
                        else missing.Add(def.Name ?? "");
                    }
                    foreach (var n in names) if (!found.Contains(n)) missing.Add(n);
                    return 0;
                }, out unbindWarnings);
                var ur = new JObject { ["applied"] = unbound.Count > 0, ["action"] = "unbind", ["unbound"] = unbound };
                if (missing.Count > 0) ur["missing"] = missing;
                AddWarnings(ur, unbindWarnings);
                return ur;
            }
            var revitApp = app.Application;
            var previousSharedParametersFilename = revitApp.SharedParametersFilename;
            try
            {
                var file = Path.GetFullPath((string)payload["sharedParametersFile"]);
                var groupName = (string)payload["groupName"] ?? "RevitIntelligentChat";
                var dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (!File.Exists(file) || new FileInfo(file).Length == 0)
                    File.WriteAllText(file, "");
                revitApp.SharedParametersFilename = file;
                var defFile = revitApp.OpenSharedParameterFile();
                if (defFile == null)
                    throw new ToolFailure("Revit could not open the shared parameters file: " + file);
                var problems = new JArray();
                var work = new List<Tuple<JObject, ExternalDefinition>>();
                int createdDefs = 0;
                foreach (JObject entry in (JArray)payload["entries"])
                {
                    try
                    {
                        var name = (string)entry["name"];
                        ExternalDefinition def = null;
                        foreach (DefinitionGroup g in defFile.Groups)
                        {
                            foreach (ExternalDefinition d in g.Definitions)
                            {
                                if (string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
                                {
                                    def = d;
                                    break;
                                }
                            }
                            if (def != null) break;
                        }
                        if (def == null)
                        {
                            DefinitionGroup group = null;
                            foreach (DefinitionGroup g in defFile.Groups)
                                if (string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase)) { group = g; break; }
                            if (group == null)
                                group = defFile.Groups.Create(groupName);
    #if REVIT2022_OR_LATER
                            ExternalDefinitionCreationOptions options = null;
                            if (string.Equals((string)entry["parameterType"], "Image", StringComparison.OrdinalIgnoreCase))
                            {
                                try
                                {
                                    var ptType = Type.GetType("Autodesk.Revit.DB.ParameterType, RevitAPI");
                                    var ctor = ptType != null ? typeof(ExternalDefinitionCreationOptions).GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(string), ptType }, null) : null;
                                    if (ctor != null)
                                    {
                                        var imageValue = Enum.Parse(ptType, "Image");
                                        options = ctor.Invoke(new object[] { name, imageValue }) as ExternalDefinitionCreationOptions;
                                    }
                                }
                                catch (Exception) { options = null; }
                            }
                            if (options == null) options = new ExternalDefinitionCreationOptions(name, ResolveSpecTypeId((string)entry["parameterType"]));
    #else
                            var ptype = (ParameterType)Enum.Parse(typeof(ParameterType), (string)entry["parameterType"], true);
                            var options = new ExternalDefinitionCreationOptions(name, ptype);
    #endif
                            Guid guid;
                            if (entry["guid"] != null && Guid.TryParse((string)entry["guid"], out guid) && guid != Guid.Empty)
                                options.GUID = guid;
                            var desc = (string)entry["description"];
                            if (!string.IsNullOrEmpty(desc)) options.Description = desc;
                            options.UserModifiable = entry["userModifiable"] == null || (bool)entry["userModifiable"];
                            options.HideWhenNoValue = entry["hideWhenNoValue"] != null && (bool)entry["hideWhenNoValue"];
                            def = group.Definitions.Create(options) as ExternalDefinition;
                            if (def == null)
                                throw new ToolFailure("Revit did not create shared parameter definition \"" + name + "\".");
                            createdDefs++;
                        }
                        work.Add(Tuple.Create(entry, def));
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["name"] = (string)entry["name"], ["reason"] = ex.Message });
                    }
                }
                int added = 0, updated = 0, failed = 0;
                List<string> warnings;
                InTransaction(doc, "RevitIntelligentChat: bind project parameters", () =>
                {
                    foreach (var pair in work)
                    {
                        var entry = pair.Item1; var def = pair.Item2;
                        try
                        {
                            var bindingText = (string)entry["binding"];
    #if REVIT2025_OR_LATER
                            var groupId = ResolveGroupTypeId((string)entry["group"]);
    #else
                            var group = ParseLegacyGroup((string)entry["group"]);
    #endif
                            var set = revitApp.Create.NewCategorySet();
                            foreach (var catText in (JArray)entry["categories"])
                            {
                                var bic = ParseBuiltInCategory((string)catText, "binding " + (string)entry["name"]);
                                var cat = FindCategory(doc, bic);
                                if (cat == null)
                                    throw new ToolFailure("Category " + catText + " is not present in the document.");
                                set.Insert(cat);
                            }
                            Binding binding = bindingText == "type"
                                ? (Binding)new TypeBinding(set)
                                : (Binding)new InstanceBinding(set);
    #if REVIT2025_OR_LATER
                            if (doc.ParameterBindings.Contains(def))
                            {
                                doc.ParameterBindings.ReInsert(def, binding, groupId);
                                updated++;
                            }
                            else
                            {
                                doc.ParameterBindings.Insert(def, binding, groupId);
                                added++;
                            }
    #else
    #pragma warning disable CS0618
                            if (doc.ParameterBindings.Contains(def))
                            {
                                doc.ParameterBindings.ReInsert(def, binding, group);
                                updated++;
                            }
                            else
                            {
                                doc.ParameterBindings.Insert(def, binding, group);
                                added++;
                            }
    #pragma warning restore CS0618
    #endif
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            problems.Add(new JObject { ["name"] = (string)entry["name"], ["reason"] = ex.Message });
                        }
                    }
                    return 0;
                }, out warnings);
                var result = new JObject
                {
                    ["applied"] = added + updated > 0,
                    ["parameters"] = (int)((JArray)payload["entries"]).Count,
                    ["createdDefinitions"] = createdDefs,
                    ["addedBindings"] = added,
                    ["updatedBindings"] = updated,
                    ["failed"] = failed,
                    ["sharedParametersFile"] = file,
                };
                if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
                AddWarnings(result, warnings);
                return result;
            }
            finally
            {
                try { revitApp.SharedParametersFilename = previousSharedParametersFilename; } catch (Exception) { }
            }
        }
    }
}

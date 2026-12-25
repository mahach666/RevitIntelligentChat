using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private sealed class FilterCondition
        {
            public string Parameter;
            public string Op;
            public string Value;
        }

        private static List<FilterCondition> ParseFilterConditions(JToken token)
        {
            var result = new List<FilterCondition>();
            if (token == null || token.Type == JTokenType.Null)
                return result;
            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                {
                    var value = prop.Value == null || prop.Value.Type == JTokenType.Null ? "" : prop.Value.ToString(Newtonsoft.Json.Formatting.None);
                    if (prop.Value != null && prop.Value.Type == JTokenType.String)
                        value = (string)prop.Value;
                    result.Add(new FilterCondition { Parameter = prop.Name, Op = prop.Value == null || prop.Value.Type == JTokenType.Null ? "no_value" : "equals", Value = value });
                }
                return result;
            }
            if (token is JArray array)
            {
                foreach (var item in array)
                {
                    var o = item as JObject;
                    if (o == null)
                        throw new ToolFailure("filters: each item must be an object {parameter, op, value}.");
                    var parameter = (string)o["parameter"] ?? (string)o["name"];
                    if (string.IsNullOrWhiteSpace(parameter))
                        throw new ToolFailure("filters: condition has no parameter specified.");
                    var op = ((string)o["op"] ?? "equals").Trim().ToLowerInvariant();
                    var valueToken = o["value"];
                    var value = valueToken == null || valueToken.Type == JTokenType.Null ? "" :
                        valueToken.Type == JTokenType.String ? (string)valueToken : valueToken.ToString(Newtonsoft.Json.Formatting.None);
                    result.Add(new FilterCondition { Parameter = parameter.Trim(), Op = op, Value = value });
                }
                return result;
            }
            throw new ToolFailure("filters must be an object {parameter: value} or an array of conditions {parameter, op, value}.");
        }

        private static string NormalizeOp(string op)
        {
            switch ((op ?? "equals").Trim().ToLowerInvariant())
            {
                case "=":
                case "==":
                case "eq":
                case "equals": return "equals";
                case "!=":
                case "<>":
                case "ne":
                case "not_equals":
                case "notequals": return "not_equals";
                case "contains": return "contains";
                case "not_contains":
                case "notcontains": return "not_contains";
                case "starts_with":
                case "startswith":
                case "begins_with": return "starts_with";
                case "not_starts_with":
                case "notstarts_with":
                case "not_startswith":
                case "notbeginswith":
                case "not_begins_with": return "not_starts_with";
                case "ends_with":
                case "endswith": return "ends_with";
                case "not_ends_with":
                case "notends_with":
                case "not_endswith": return "not_ends_with";
                case ">":
                case "gt":
                case "greater": return "gt";
                case ">=":
                case "gte": return "gte";
                case "<":
                case "lt":
                case "less": return "lt";
                case "<=":
                case "lte": return "lte";
                case "has_value":
                case "not_empty": return "has_value";
                case "no_value":
                case "is_empty":
                case "empty": return "no_value";
                default: return "equals";
            }
        }

        private static bool TryNumber(string text, out double number)
        {
            return double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }

        private static bool MatchesConditions(Document doc, Element element, List<FilterCondition> conditions)
        {
            if (conditions == null || conditions.Count == 0)
                return true;
            foreach (var condition in conditions)
            {
                var match = FindParameter(doc, element, condition.Parameter);
                var op = NormalizeOp(condition.Op);
                var text = match.Parameter != null ? (ParameterText(match.Parameter) ?? "") : "";
                if (op == "no_value")
                {
                    if (match.Parameter != null && text.Trim().Length > 0)
                        return false;
                    continue;
                }
                if (op == "has_value")
                {
                    if (match.Parameter == null || text.Trim().Length == 0)
                        return false;
                    continue;
                }
                if (match.Parameter == null)
                    return false;
                var expected = condition.Value ?? "";
                var a = text.Trim();
                var b = expected.Trim();
                switch (op)
                {
                    case "equals":
                        double na, nb;
                        if (TryNumber(a, out na) && TryNumber(b, out nb))
                        {
                            if (Math.Abs(na - nb) > Math.Max(1e-9, Math.Abs(na) * 1e-9))
                                return false;
                        }
                        else if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                            return false;
                        break;
                    case "not_equals":
                        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                            return false;
                        break;
                    case "contains":
                        if (a.IndexOf(b, StringComparison.OrdinalIgnoreCase) < 0)
                            return false;
                        break;
                    case "not_contains":
                        if (a.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0)
                            return false;
                        break;
                    case "starts_with":
                        if (!a.StartsWith(b, StringComparison.OrdinalIgnoreCase))
                            return false;
                        break;
                    case "ends_with":
                        if (!a.EndsWith(b, StringComparison.OrdinalIgnoreCase))
                            return false;
                        break;
                    case "gt":
                    case "gte":
                    case "lt":
                    case "lte":
                        if (TryNumber(a, out na) && TryNumber(b, out nb))
                        {
                            if (op == "gt" && !(na > nb)) return false;
                            if (op == "gte" && !(na >= nb)) return false;
                            if (op == "lt" && !(na < nb)) return false;
                            if (op == "lte" && !(na <= nb)) return false;
                        }
                        else
                        {
                            var cmp = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
                            if (op == "gt" && cmp <= 0) return false;
                            if (op == "gte" && cmp < 0) return false;
                            if (op == "lt" && cmp >= 0) return false;
                            if (op == "lte" && cmp > 0) return false;
                        }
                        break;
                }
            }
            return true;
        }

        private static View FindViewByText(Document doc, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var trimmed = text.Trim();
            long id;
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
            {
                var byId = doc.GetElement(MakeId(id)) as View;
                if (byId != null)
                    return byId;
            }
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().ToList();
            var exact = views.FirstOrDefault(v => string.Equals(v.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;
            var partial = views.Where(v => (v.Name ?? "").IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1)
                return partial[0];
            if (partial.Count == 0)
                throw new ToolFailure("View \"" + text + "\" not found. View list: list_views.");
            throw new ToolFailure("View \"" + text + "\" is ambiguous: " + string.Join(", ", partial.Take(10).Select(v => v.Name)) + ". Specify the view id.");
        }

        private static bool MatchesLevel(Document doc, Element element, string levelText)
        {
            if (string.IsNullOrWhiteSpace(levelText))
                return true;
            var levelName = LevelName(doc, element);
            if (levelName.IndexOf(levelText.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            long id;
            if (long.TryParse(levelText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
            {
                try
                {
                    return element.LevelId != null && IdValue(element.LevelId) == id;
                }
                catch (Exception)
                {
                }
            }
            return false;
        }

        private static string WorksetNameOf(Document doc, Element element)
        {
            try
            {
                if (!doc.IsWorkshared)
                    return "";
                var id = element.WorksetId;
                if (id == null)
                    return "";
                var workset = doc.GetWorksetTable().GetWorkset(id);
                return workset?.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>Selects elements based on query_elements / modify_parameters arguments.</summary>
        private static List<Element> CollectMatchingElements(Document doc, JObject args, int limit, out bool truncated)
        {
            truncated = false;
            var categories = ResolveCategories(doc, Strings(args, "categories"));
            var familyFilter = Str(args, "family");
            var typeFilter = Str(args, "type");
            var levelFilter = Str(args, "level");
            var worksetFilter = Str(args, "workset");
            var phaseFilter = Str(args, "phase");
            var viewText = Str(args, "view");
            var conditions = ParseFilterConditions(args["filters"]);
            var includeTypes = Bool(args, "includeTypes", false);
            var bboxMinToken = args["bboxMin"];
            var bboxMaxToken = args["bboxMax"];
            View view = null;
            if (!string.IsNullOrWhiteSpace(viewText))
                view = FindViewByText(doc, viewText);

            FilteredElementCollector collector = view != null ? new FilteredElementCollector(doc, view.Id) : new FilteredElementCollector(doc);
            if (categories.Count > 0)
            {
                var catIds = categories.Select(bic => CategoryId(doc, bic)).Where(id => id != ElementId.InvalidElementId).ToList();
                if (catIds.Count == 0)
                    return new List<Element>();
                collector.WherePasses(new ElementMulticategoryFilter(catIds));
            }
            if (bboxMinToken != null && bboxMaxToken != null && bboxMinToken.Type != JTokenType.Null && bboxMaxToken.Type != JTokenType.Null)
            {
                var min = ToXyz(bboxMinToken);
                var max = ToXyz(bboxMaxToken);
                var outline = new Outline(new XYZ(Math.Min(min.X, max.X), Math.Min(min.Y, max.Y), Math.Min(min.Z, max.Z)),
                                          new XYZ(Math.Max(min.X, max.X), Math.Max(min.Y, max.Y), Math.Max(min.Z, max.Z)));
                collector.WherePasses(new BoundingBoxIntersectsFilter(outline));
            }
            if (!includeTypes)
                collector.WhereElementIsNotElementType();

            Phase phase = null;
            if (!string.IsNullOrWhiteSpace(phaseFilter))
                phase = ResolvePhase(doc, phaseFilter, false);

            var result = new List<Element>();
            foreach (Element element in collector)
            {
                if (element == null)
                    continue;
                if (!includeTypes && element is ElementType)
                    continue;
                if (includeTypes && !(element is ElementType) && false)
                    continue;
                if (categories.Count > 0 && element.Category == null)
                    continue;
                if (!string.IsNullOrEmpty(familyFilter) && FamilyName(doc, element).IndexOf(familyFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (!string.IsNullOrEmpty(typeFilter) && TypeName(doc, element).IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (!string.IsNullOrEmpty(levelFilter) && !MatchesLevel(doc, element, levelFilter))
                    continue;
                if (!string.IsNullOrEmpty(worksetFilter) && WorksetNameOf(doc, element).IndexOf(worksetFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (phase != null)
                {
                    var created = "";
                    try
                    {
                        var p = element.get_Parameter(BuiltInParameter.PHASE_CREATED);
                        if (p != null)
                            created = ParameterText(p) ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    if (!string.Equals(created, phase.Name, StringComparison.OrdinalIgnoreCase)
                        && !(element is ElementType && string.IsNullOrEmpty(created)))
                        continue;
                }
                if (conditions.Count > 0 && !MatchesConditions(doc, element, conditions))
                    continue;
                if (result.Count >= limit)
                {
                    truncated = true;
                    break;
                }
                result.Add(element);
            }
            return result;
        }

        private static readonly string[] AllowedQueryFields = { "id", "uniqueId", "category", "builtInCategory", "family", "type", "typeId", "name", "mark", "level", "workset", "phase", "pinned" };

        private static object QueryFieldValue(Document doc, Element element, string field)
        {
            switch (field.ToLowerInvariant())
            {
                case "id": return IdValue(element.Id);
                case "uniqueid": return UniqueId(element);
                case "category": return CategoryName(element);
                case "builtincategory": return BuiltInCategoryName(element);
                case "family": return FamilyName(doc, element);
                case "type": return TypeName(doc, element);
                case "typeid":
                    if (element is ElementType)
                        return IdValue(element.Id);
                    var typeId = element.GetTypeId();
                    return typeId == null || typeId == ElementId.InvalidElementId ? (object)null : IdValue(typeId);
                case "name": return SafeElementName(element);
                case "mark": return Mark(element);
                case "level": return LevelName(doc, element);
                case "workset": return WorksetNameOf(doc, element);
                case "phase":
                    try
                    {
                        var p = element.get_Parameter(BuiltInParameter.PHASE_CREATED);
                        return p != null ? ParameterText(p) ?? "" : "";
                    }
                    catch (Exception)
                    {
                        return "";
                    }
                case "pinned":
                    try { return element.Pinned; } catch (Exception) { return false; }
                default: return "";
            }
        }

        private RevitReadResult QueryElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var limit = Math.Max(1, Math.Min(20000, Int(args, "limit", 5000)));
            bool truncated;
            var elements = CollectMatchingElements(doc, args, limit, out truncated);
            var fields = Strings(args, "fields");
            if (fields.Count == 0)
                fields = new List<string> { "id", "category", "family", "type", "name", "level" };
            foreach (var field in fields)
            {
                if (!AllowedQueryFields.Any(f => string.Equals(f, field, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolFailure("Unknown column \"" + field + "\". Available: " + string.Join(", ", AllowedQueryFields) + ".");
            }
            var rows = new List<object[]>();
            foreach (var element in elements)
            {
                var row = new object[fields.Count];
                for (var i = 0; i < fields.Count; i++)
                    row[i] = QueryFieldValue(doc, element, fields[i]);
                rows.Add(row);
            }
            var sort = Str(args, "sort");
            if (!string.IsNullOrWhiteSpace(sort))
            {
                var sortIndex = fields.FindIndex(f => string.Equals(f, sort, StringComparison.OrdinalIgnoreCase));
                if (sortIndex < 0)
                    throw new ToolFailure("Sort column \"" + sort + "\" is not in fields. Available: " + string.Join(", ", fields) + ".");
                var descending = Bool(args, "descending", false);
                rows.Sort((a, b) =>
                {
                    var cmp = Cells.Compare(a[sortIndex], b[sortIndex]);
                    return descending ? -cmp : cmp;
                });
            }
            var note = truncated ? "More elements were found than fit in the result set (limit=" + limit + "): narrow the search criteria or increase limit." : null;
            return RevitReadResult.FromTable(new RevitTable("Model elements", fields.ToArray(), rows, note));
        }

        // ---- get_element ----

        private RevitReadResult GetElementCard(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = Ids(args, "ids");
            var singleId = OptLong(args, "id");
            if (singleId.HasValue && !ids.Contains(singleId.Value))
                ids.Add(singleId.Value);
            var uniqueIds = Strings(args, "uniqueIds");
            var singleUnique = Str(args, "uniqueId");
            if (!string.IsNullOrWhiteSpace(singleUnique) && !uniqueIds.Contains(singleUnique))
                uniqueIds.Add(singleUnique);
            if (ids.Count == 0 && uniqueIds.Count == 0)
                throw new ToolFailure("Specify id, uniqueId, or a list of ids/uniqueIds.");
            if (ids.Count + uniqueIds.Count > 50)
                throw new ToolFailure("At most 50 elements can be read per call.");
            var include = Strings(args, "include");
            var hasInclude = include.Count > 0;
            Func<string, bool> includePart = part => !hasInclude || include.Any(i => string.Equals(i, part, StringComparison.OrdinalIgnoreCase));
            var elements = new List<Element>();
            foreach (var id in ids)
            {
                var element = GetElement(doc, id, false);
                if (element != null)
                    elements.Add(element);
            }
            foreach (var unique in uniqueIds)
            {
                var element = doc.GetElement(unique);
                if (element != null && elements.All(e => e.Id != element.Id))
                    elements.Add(element);
            }
            var list = new JArray();
            foreach (var element in elements)
            {
                var card = ElementBrief(doc, element);
                card["pinned"] = SafePinned(element);
                if (element is ElementType)
                    card["typeId"] = IdValue(element.Id);
                else
                {
                    var typeIdValue = element.GetTypeId();
                    if (typeIdValue != null && typeIdValue != ElementId.InvalidElementId)
                        card["typeId"] = IdValue(typeIdValue);
                }
                card["workset"] = WorksetNameOf(doc, element);
                try
                {
                    var phaseParam = element.get_Parameter(BuiltInParameter.PHASE_CREATED);
                    if (phaseParam != null)
                        card["phaseCreated"] = ParameterText(phaseParam) ?? "";
                }
                catch (Exception)
                {
                }
                if (includePart("parameters") || includePart("typeParameters"))
                {
                    var parameters = new JArray();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var isTypeElement = element is ElementType;
                    if (includePart("parameters") || isTypeElement)
                    {
                        foreach (Parameter p in element.Parameters)
                        {
                            if (p?.Definition == null)
                                continue;
                            var key = (isTypeElement ? "type:" : "instance:") + p.Definition.Name + ":" + p.Id;
                            if (!seen.Add(key))
                                continue;
                            parameters.Add(ParameterJson(p, isTypeElement, doc));
                        }
                    }
                    if (includePart("typeParameters"))
                    {
                        var type = TypeOf(doc, element);
                        if (type != null && type.Id != element.Id)
                        {
                            foreach (Parameter p in type.Parameters)
                            {
                                if (p?.Definition == null)
                                    continue;
                                var key = "type:" + p.Definition.Name + ":" + p.Id;
                                if (!seen.Add(key))
                                    continue;
                                parameters.Add(ParameterJson(p, true, doc));
                            }
                        }
                    }
                    card["parameters"] = parameters;
                }
                if (includePart("geometry"))
                {
                    card["bbox"] = BBoxJson(doc, element);
                    var location = element.Location;
                    if (location is LocationPoint lp)
                        card["location"] = new JObject { ["kind"] = "point", ["point"] = PointJson(lp.Point) };
                    else if (location is LocationCurve lc && lc.Curve != null)
                    {
                        var curve = lc.Curve;
                        card["location"] = new JObject
                        {
                            ["kind"] = "curve",
                            ["curveType"] = curve.GetType().Name,
                            ["start"] = PointJson(curve.GetEndPoint(0)),
                            ["end"] = PointJson(curve.GetEndPoint(1)),
                            ["length_mm"] = Round(ToMm(curve.Length)),
                        };
                    }
                }
                if (includePart("relations"))
                    card["relations"] = ElementRelations(doc, element);
                if (includePart("materials"))
                    card["materials"] = MaterialsJson(doc, element);
                list.Add(card);
            }
            var result = new JObject { ["count"] = elements.Count, ["elements"] = list };
            if (elements.Count == 0)
                result["message"] = "No elements found.";
            return RevitReadResult.FromJson(result);
        }

        private static bool SafePinned(Element element)
        {
            try
            {
                return element != null && element.Pinned;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static JArray MaterialsJson(Document doc, Element element)
        {
            var list = new JArray();
            try
            {
                foreach (var materialId in element.GetMaterialIds(false))
                {
                    var material = doc.GetElement(materialId) as Material;
                    if (material == null)
                        continue;
                    double volume = 0, area = 0;
                    try { volume = element.GetMaterialVolume(materialId); } catch (Exception) { }
                    try { area = element.GetMaterialArea(materialId, false); } catch (Exception) { }
                    list.Add(new JObject
                    {
                        ["id"] = IdValue(materialId),
                        ["name"] = material.Name ?? "",
                        ["volume_m3"] = Round(volume * 0.028316846592, 4),
                        ["area_m2"] = Round(area * 0.09290304, 4),
                    });
                }
            }
            catch (Exception)
            {
            }
            return list;
        }

        private static JObject ElementRelations(Document doc, Element element)
        {
            var result = new JObject();
            try
            {
                if (element is FamilyInstance fi && fi.Host != null)
                    result["host"] = ElementBrief(doc, fi.Host);
            }
            catch (Exception)
            {
            }
            try
            {
                var dependents = element.GetDependentElements(null)?.Where(id => id != null && id != element.Id).ToList();
                if (dependents != null)
                {
                    var items = new JArray();
                    foreach (var id in dependents.Take(100))
                    {
                        var dep = doc.GetElement(id);
                        if (dep != null)
                            items.Add(ElementBrief(doc, dep));
                    }
                    result["dependentsCount"] = dependents.Count;
                    result["dependents"] = items;
                    var hosted = new JArray();
                    foreach (var id in dependents)
                    {
                        var dep = doc.GetElement(id);
                        if (dep is FamilyInstance dfi && dfi.Host != null && dfi.Host.Id == element.Id)
                            hosted.Add(ElementBrief(doc, dep));
                    }
                    if (hosted.Count > 0)
                        result["hosted"] = hosted;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                var joined = JoinGeometryUtils.GetJoinedElements(doc, element);
                var items = new JArray();
                if (joined != null)
                {
                    foreach (var id in joined.Take(100))
                    {
                        var other = doc.GetElement(id);
                        if (other != null)
                            items.Add(ElementBrief(doc, other));
                    }
                }
                result["joined"] = items;
            }
            catch (Exception)
            {
            }
            try
            {
                var groupId = element.GroupId;
                if (groupId != null && groupId != ElementId.InvalidElementId)
                    result["group"] = ElementBrief(doc, doc.GetElement(groupId));
            }
            catch (Exception)
            {
            }
            try
            {
                var box = element.get_BoundingBox(null);
                if (box != null)
                {
                    var center = (box.Min + box.Max) / 2.0;
                    var room = doc.GetRoomAtPoint(center);
                    if (room != null)
                        result["room"] = new JObject
                        {
                            ["id"] = IdValue(room.Id),
                            ["number"] = room.Number ?? "",
                            ["name"] = room.Name ?? "",
                        };
                }
            }
            catch (Exception)
            {
            }
            return result;
        }

        // ---- get_parameters ----

        private RevitReadResult GetParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            Element target = null;
            var elementId = OptLong(args, "elementId");
            if (elementId.HasValue)
                target = GetElement(doc, elementId.Value);
            if (target == null)
            {
                var categoryText = Str(args, "category");
                if (!string.IsNullOrWhiteSpace(categoryText))
                {
                    var bic = ResolveCategory(doc, categoryText);
                    target = new FilteredElementCollector(doc).OfCategory(bic).WhereElementIsNotElementType().FirstElement();
                }
            }
            if (target == null)
                throw new ToolFailure("Specify elementId or category (the category must contain at least one element).");
            var list = new JArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var isTypeElement = target is ElementType;
            foreach (Parameter p in target.Parameters)
            {
                if (p?.Definition == null)
                    continue;
                var key = "instance:" + p.Definition.Name + ":" + p.Id;
                if (!seen.Add(key))
                    continue;
                var item = ParameterJson(p, isTypeElement, doc);
                list.Add(item);
            }
            var type = TypeOf(doc, target);
            if (type != null && type.Id != target.Id)
            {
                foreach (Parameter p in type.Parameters)
                {
                    if (p?.Definition == null)
                        continue;
                    var key = "type:" + p.Definition.Name + ":" + p.Id;
                    if (!seen.Add(key))
                        continue;
                    list.Add(ParameterJson(p, true, doc));
                }
            }
            return RevitReadResult.FromJson(new JObject
            {
                ["elementId"] = IdValue(target.Id),
                ["category"] = CategoryName(target),
                ["family"] = FamilyName(doc, target),
                ["type"] = TypeName(doc, target),
                ["parameters"] = list,
            });
        }

        private RevitReadResult GetElementRelationsRead(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var id = OptLong(args, "elementId");
            if (!id.HasValue)
                throw new ToolFailure("elementId is not specified.");
            var element = GetElement(doc, id.Value);
            return RevitReadResult.FromJson(new JObject
            {
                ["elementId"] = IdValue(element.Id),
                ["category"] = CategoryName(element),
                ["name"] = SafeElementName(element),
                ["relations"] = ElementRelations(doc, element),
            });
        }

        // ---- get_geometry ----

        private static JObject GeometryOf(Document doc, Element element, bool includeSolids)
        {
            var card = new JObject
            {
                ["id"] = IdValue(element.Id),
                ["category"] = CategoryName(element),
                ["name"] = SafeElementName(element),
                ["bbox"] = BBoxJson(doc, element),
            };
            var location = element.Location;
            if (location is LocationPoint lp)
                card["location"] = new JObject { ["kind"] = "point", ["point"] = PointJson(lp.Point) };
            else if (location is LocationCurve lc && lc.Curve != null)
                card["location"] = new JObject
                {
                    ["kind"] = "curve",
                    ["curveType"] = lc.Curve.GetType().Name,
                    ["start"] = PointJson(lc.Curve.GetEndPoint(0)),
                    ["end"] = PointJson(lc.Curve.GetEndPoint(1)),
                    ["length_mm"] = Round(ToMm(lc.Curve.Length)),
                };
            double volume = 0, surfaceArea = 0, curveLength = 0;
            var solids = 0;
            var faces = 0;
            var meshes = 0;
            var curves = 0;
            XYZ centroid = null;
            double centroidWeight = 0;
            try
            {
                var options = new Options { ComputeReferences = false, IncludeNonVisibleObjects = false };
                var geometry = element.get_Geometry(options);
                if (geometry != null)
                {
                    foreach (var obj in geometry)
                    {
                        var solid = obj as Solid;
                        if (solid != null && solid.Volume > 0)
                        {
                            solids++;
                            volume += solid.Volume;
                            surfaceArea += solid.SurfaceArea;
                            faces += solid.Faces != null ? solid.Faces.Size : 0;
                            try
                            {
                                var c = solid.ComputeCentroid();
                                if (centroid == null)
                                    centroid = c * solid.Volume;
                                else
                                    centroid += c * solid.Volume;
                                centroidWeight += solid.Volume;
                            }
                            catch (Exception)
                            {
                            }
                        }
                        else if (obj is Mesh mesh)
                        {
                            meshes++;
                            faces += mesh.NumTriangles;
                        }
                        else if (obj is Curve curve)
                        {
                            curves++;
                            curveLength += curve.Length;
                        }
                        else if (obj is GeometryInstance instance)
                        {
                            var nested = instance.GetSymbolGeometry();
                            if (nested != null)
                            {
                                foreach (var sub in nested)
                                {
                                    var subSolid = sub as Solid;
                                    if (subSolid != null && subSolid.Volume > 0)
                                    {
                                        solids++;
                                        volume += subSolid.Volume;
                                        surfaceArea += subSolid.SurfaceArea;
                                        faces += subSolid.Faces != null ? subSolid.Faces.Size : 0;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            if (centroidWeight > 0 && centroid != null)
                card["centroid"] = PointJson(centroid / centroidWeight);
            card["solids"] = solids;
            card["faces"] = faces;
            card["meshes"] = meshes;
            card["curves"] = curves;
            card["volume_m3"] = Round(volume * 0.028316846592, 5);
            card["surfaceArea_m2"] = Round(surfaceArea * 0.09290304, 5);
            card["curveLength_mm"] = Round(ToMm(curveLength));
            if (includeSolids)
            {
                try
                {
                    var ids = element.GetMaterialIds(false);
                    card["materialIds"] = new JArray(ids.Select(IdValue));
                }
                catch (Exception)
                {
                }
            }
            card["materials"] = MaterialsJson(doc, element);
            return card;
        }

        private RevitReadResult GetGeometry(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = Ids(args, "elementIds");
            if (ids.Count == 0)
                throw new ToolFailure("elementIds is not specified.");
            if (ids.Count > 50)
                throw new ToolFailure("At most 50 elements can be measured per call.");
            var includeSolids = Bool(args, "includeSolids", false);
            var list = new JArray();
            foreach (var id in ids)
            {
                var element = doc.GetElement(MakeId(id));
                if (element == null)
                {
                    list.Add(new JObject { ["id"] = id, ["error"] = "element not found" });
                    continue;
                }
                list.Add(GeometryOf(doc, element, includeSolids));
            }
            return RevitReadResult.FromJson(new JObject { ["elements"] = list });
        }

        // ---- measure_distance ----

        private static void ClosestBoxPoints(BoundingBoxXYZ a, BoundingBoxXYZ b, out XYZ pa, out XYZ pb)
        {
            Func<double, double, double, double, double[]> axis = (amin, amax, bmin, bmax) =>
            {
                if (amax < bmin) return new[] { amax, bmin };
                if (bmax < amin) return new[] { amin, bmax };
                var mid = (Math.Max(amin, bmin) + Math.Min(amax, bmax)) / 2.0;
                return new[] { mid, mid };
            };
            var x = axis(a.Min.X, a.Max.X, b.Min.X, b.Max.X);
            var y = axis(a.Min.Y, a.Max.Y, b.Min.Y, b.Max.Y);
            var z = axis(a.Min.Z, a.Max.Z, b.Min.Z, b.Max.Z);
            pa = new XYZ(x[0], y[0], z[0]);
            pb = new XYZ(x[1], y[1], z[1]);
        }

        private RevitReadResult MeasureDistance(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            XYZ from, to;
            if (args["from"] != null && args["to"] != null && args["from"].Type != JTokenType.Null && args["to"].Type != JTokenType.Null)
            {
                from = ToXyz(args["from"]);
                to = ToXyz(args["to"]);
            }
            else
            {
                var fromId = OptLong(args, "fromElementId");
                var toId = OptLong(args, "toElementId");
                if (!fromId.HasValue || !toId.HasValue)
                    throw new ToolFailure("Specify fromElementId and toElementId, or from and to (points in mm).");
                var a = GetElement(doc, fromId.Value);
                var b = GetElement(doc, toId.Value);
                var ba = a.get_BoundingBox(null);
                var bb = b.get_BoundingBox(null);
                if (ba == null || bb == null)
                    throw new ToolFailure("One of the elements has no bounding box to measure.");
                ClosestBoxPoints(ba, bb, out from, out to);
            }
            var delta = to - from;
            return RevitReadResult.FromJson(new JObject
            {
                ["distance_mm"] = Round(ToMm(delta.GetLength())),
                ["dx_mm"] = Round(ToMm(delta.X)),
                ["dy_mm"] = Round(ToMm(delta.Y)),
                ["dz_mm"] = Round(ToMm(delta.Z)),
                ["from"] = PointJson(from),
                ["to"] = PointJson(to),
            });
        }

        // ---- clash_detection ----

        private static HashSet<long> CollectClashSet(Document doc, JObject args, string categoriesName, string idsName, bool required)
        {
            var ids = Ids(args, idsName);
            if (ids.Count > 0)
                return new HashSet<long>(ids);
            var categories = ResolveCategories(doc, Strings(args, categoriesName));
            if (categories.Count == 0)
            {
                if (required)
                    throw new ToolFailure("Specify categories (" + categoriesName + ") or a list of ids (" + idsName + ") for the clash set.");
                return null;
            }
            var catIds = categories.Select(bic => CategoryId(doc, bic)).Where(id => id != ElementId.InvalidElementId).ToList();
            var set = new HashSet<long>();
            if (catIds.Count == 0)
                return set;
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType().WherePasses(new ElementMulticategoryFilter(catIds)))
                set.Add(IdValue(e.Id));
            return set;
        }

        private RevitReadResult ClashDetection(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var maxResults = Math.Max(1, Math.Min(500, Int(args, "maxResults", 100)));
            var idsA = Ids(args, "elementIdsA");
            var idsB = Ids(args, "elementIdsB");
            var categoriesA = ResolveCategories(doc, Strings(args, "categoriesA"));
            var categoriesB = ResolveCategories(doc, Strings(args, "categoriesB"));
            if (idsA.Count == 0 && categoriesA.Count == 0)
                throw new ToolFailure("Specify categoriesA or elementIdsA.");
            if (idsB.Count == 0 && categoriesB.Count == 0)
                throw new ToolFailure("Specify categoriesB or elementIdsB.");
            HashSet<long> setA = idsA.Count > 0 ? new HashSet<long>(idsA) : null;
            HashSet<long> setB = idsB.Count > 0 ? new HashSet<long>(idsB) : null;
            List<Element> listA;
            if (setA != null)
                listA = setA.Select(id => doc.GetElement(MakeId(id))).Where(e => e != null).ToList();
            else
            {
                var catIdsA = categoriesA.Select(bic => CategoryId(doc, bic)).Where(id => id != ElementId.InvalidElementId).ToList();
                listA = catIdsA.Count == 0 ? new List<Element>() :
                    new FilteredElementCollector(doc).WhereElementIsNotElementType().WherePasses(new ElementMulticategoryFilter(catIdsA)).Take(3000).ToList();
            }
            var catIdsB = categoriesB.Select(bic => CategoryId(doc, bic)).Where(id => id != ElementId.InvalidElementId).ToList();
            var rows = new List<object[]>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in listA)
            {
                if (rows.Count >= maxResults)
                    break;
                try
                {
                    var collector = new FilteredElementCollector(doc).WhereElementIsNotElementType().WherePasses(new ElementIntersectsElementFilter(a));
                    if (catIdsB.Count > 0)
                        collector.WherePasses(new ElementMulticategoryFilter(catIdsB));
                    foreach (Element b in collector)
                    {
                        if (b == null || b.Id == a.Id)
                            continue;
                        var bid = IdValue(b.Id);
                        if (setB != null && !setB.Contains(bid))
                            continue;
                        if (setA != null && setA.Contains(bid))
                            continue;
                        var key = IdValue(a.Id) < bid ? IdValue(a.Id) + ":" + bid : bid + ":" + IdValue(a.Id);
                        if (!seen.Add(key))
                            continue;
                        rows.Add(new object[]
                        {
                            IdValue(a.Id), CategoryName(a), SafeElementName(a),
                            bid, CategoryName(b), SafeElementName(b),
                        });
                        if (rows.Count >= maxResults)
                            break;
                    }
                }
                catch (Exception)
                {
                    // an element without solid geometry does not participate in the intersection check
                }
            }
            return RevitReadResult.FromTable(new RevitTable("Element intersections", new[] { "elementIdA", "categoryA", "nameA", "elementIdB", "categoryB", "nameB" }, rows,
                rows.Count >= maxResults ? "Reached maxResults=" + maxResults + " limit: not all intersections are shown." : null));
        }

        // ---- capture_view ----

        private RevitReadResult CaptureView(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null)
                throw new ToolFailure("Could not resolve the view to capture.");
            var pixelSize = Math.Max(400, Math.Min(4000, Int(args, "pixelSize", 1600)));
            var format = (Str(args, "format", "png") ?? "png").ToLowerInvariant();
            var jpeg = format == "jpg" || format == "jpeg";
            var tempDir = Path.Combine(Path.GetTempPath(), "RevitIntelligentChat_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var options = new ImageExportOptions
                {
                    ExportRange = ExportRange.SetOfViews,
                    FilePath = Path.Combine(tempDir, "capture"),
                    HLRandWFViewsFileType = jpeg ? ImageFileType.JPEGMedium : ImageFileType.PNG,
                    ShadowViewsFileType = jpeg ? ImageFileType.JPEGMedium : ImageFileType.PNG,
                    ImageResolution = ImageResolution.DPI_72,
                    ZoomType = ZoomFitType.FitToPage,
                    PixelSize = pixelSize,
                };
                options.SetViewsAndSheets(new List<ElementId> { view.Id });
                RenewViewGraphics(doc, new[] { view.Id });
                doc.ExportImage(options);
                var files = Directory.GetFiles(tempDir).Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)).ToList();
                if (files.Count == 0)
                    throw new ToolFailure("Revit did not create an image file for view \"" + view.Name + "\". The view may not be exportable (blocked by a template or empty).");
                var bytes = File.ReadAllBytes(files[0]);
                var mime = jpeg ? "image/jpeg" : "image/png";
                var result = RevitReadResult.FromJson(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["viewName"] = view.Name ?? "",
                    ["width"] = pixelSize,
                    ["format"] = jpeg ? "jpg" : "png",
                    ["note"] = "The view image is attached to the response as an image; if the model does not support images, the text description of the view is in this JSON.",
                });
                result.Images = new List<RevitImage> { new RevitImage(mime, bytes, "View \"" + (view.Name ?? "") + "\"") };
                return result;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, true);
                }
                catch (Exception)
                {
                }
            }
        }
    }
}

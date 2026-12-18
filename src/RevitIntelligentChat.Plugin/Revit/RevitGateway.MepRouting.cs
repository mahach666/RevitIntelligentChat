using System;
using System.Collections.Generic;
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
        private static readonly RoutingPreferenceRuleGroupType[] RoutingGroupOrder =
        {
            RoutingPreferenceRuleGroupType.Segments,
            RoutingPreferenceRuleGroupType.Elbows,
            RoutingPreferenceRuleGroupType.Junctions,
            RoutingPreferenceRuleGroupType.Crosses,
            RoutingPreferenceRuleGroupType.Transitions,
            RoutingPreferenceRuleGroupType.Unions,
            RoutingPreferenceRuleGroupType.Caps,
            RoutingPreferenceRuleGroupType.MechanicalJoints,
            RoutingPreferenceRuleGroupType.TransitionsRectangularToRound,
            RoutingPreferenceRuleGroupType.TransitionsRectangularToOval,
            RoutingPreferenceRuleGroupType.TransitionsOvalToRound,
        };

        private static string RoutingGroupNamesText()
        {
            return string.Join(", ", RoutingGroupOrder.Select(g => g.ToString()));
        }

        private static bool TryParseRoutingGroup(string text, out RoutingPreferenceRuleGroupType group)
        {
            group = RoutingPreferenceRuleGroupType.Undefined;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            var norm = new string(text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            switch (norm)
            {
                case "elbow": case "elbows": case "bend": case "bends": group = RoutingPreferenceRuleGroupType.Elbows; return true;
                case "junction": case "junctions": case "tee": case "tees": case "wye": case "takeoff": case "takeoffs": group = RoutingPreferenceRuleGroupType.Junctions; return true;
                case "transition": case "transitions": group = RoutingPreferenceRuleGroupType.Transitions; return true;
                case "union": case "unions": group = RoutingPreferenceRuleGroupType.Unions; return true;
                case "cross": case "crosses": case "crossing": case "crossings": group = RoutingPreferenceRuleGroupType.Crosses; return true;
                case "cap": case "caps": group = RoutingPreferenceRuleGroupType.Caps; return true;
                case "segment": case "segments": group = RoutingPreferenceRuleGroupType.Segments; return true;
                case "mechanicaljoint": case "mechanicaljoints": case "joint": case "joints": group = RoutingPreferenceRuleGroupType.MechanicalJoints; return true;
                case "transitionsrectangulartoround": case "rectangulartoround": group = RoutingPreferenceRuleGroupType.TransitionsRectangularToRound; return true;
                case "transitionsrectangulartooval": case "rectangulartooval": group = RoutingPreferenceRuleGroupType.TransitionsRectangularToOval; return true;
                case "transitionsovaltoround": case "ovaltoround": group = RoutingPreferenceRuleGroupType.TransitionsOvalToRound; return true;
            }
            foreach (RoutingPreferenceRuleGroupType g in Enum.GetValues(typeof(RoutingPreferenceRuleGroupType)))
            {
                if (g == RoutingPreferenceRuleGroupType.Undefined)
                    continue;
                var key = new string(g.ToString().Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                if (key == norm)
                {
                    group = g;
                    return true;
                }
            }
            return false;
        }

        private static RoutingPreferenceRuleGroupType RequireRoutingGroup(string text)
        {
            RoutingPreferenceRuleGroupType group;
            if (!TryParseRoutingGroup(text, out group))
                throw new ToolFailure("Unknown routing preference group \"" + text + "\". Use one of: " + RoutingGroupNamesText() + ".");
            return group;
        }

        private static PreferredJunctionType RequirePreferredJunction(string text)
        {
            if (string.Equals(text, "Tee", StringComparison.OrdinalIgnoreCase))
                return PreferredJunctionType.Tee;
            if (string.Equals(text, "Tap", StringComparison.OrdinalIgnoreCase))
                return PreferredJunctionType.Tap;
            throw new ToolFailure("preferredJunctionType must be Tee or Tap.");
        }

        private static string RoutingPartKind(Element element)
        {
            try
            {
                if (element is FamilySymbol fs && fs.Category != null)
                {
                    var cat = IdValue(fs.Category.Id);
                    if (cat == (long)(int)BuiltInCategory.OST_PipeFitting)
                        return "pipe";
                    if (cat == (long)(int)BuiltInCategory.OST_DuctFitting)
                        return "duct";
                }
            }
            catch (Exception)
            {
            }
            if (element is PipeSegment)
                return "pipe";
            return "";
        }

        private static string RoutingPartDisplay(Element element)
        {
            if (element == null)
                return "";
            if (element is FamilySymbol fs)
            {
                var family = fs.Family != null ? fs.Family.Name : "";
                return string.IsNullOrEmpty(family) ? (fs.Name ?? "") : family + ": " + (fs.Name ?? "");
            }
            return SafeElementName(element);
        }

        private static string DescribeMepPart(Document doc, long partId)
        {
            var element = doc.GetElement(MakeId(partId));
            if (element == null)
                throw new ToolFailure("MEP part " + partId + " was not found in the document.");
            if (!(element is ElementType) && !(element is PipeSegment))
                throw new ToolFailure("MEP part " + partId + " (" + element.GetType().Name + ") is not a loaded family symbol, type or segment.");
            return RoutingPartDisplay(element);
        }

        private static JObject RoutingPartJson(Document doc, ElementId partId)
        {
            var obj = new JObject();
            if (partId == null || partId == ElementId.InvalidElementId)
            {
                obj["id"] = null;
                obj["exists"] = false;
                obj["note"] = "Rule has no MEP part (blocks sizes matching its criteria).";
                return obj;
            }
            obj["id"] = IdValue(partId);
            var element = doc.GetElement(partId);
            if (element == null)
            {
                obj["exists"] = false;
                return obj;
            }
            obj["exists"] = true;
            obj["class"] = element.GetType().Name;
            obj["category"] = CategoryName(element);
            if (element is FamilySymbol fs)
            {
                obj["familyName"] = fs.Family != null ? (fs.Family.Name ?? "") : "";
                if (fs.Family != null) obj["familyId"] = IdValue(fs.Family.Id); else obj["familyId"] = null;
                obj["typeName"] = fs.Name ?? "";
                obj["name"] = RoutingPartDisplay(element);
            }
            else
            {
                obj["name"] = SafeElementName(element);
                if (element is ElementType et)
                    obj["typeName"] = et.Name ?? "";
            }
            return obj;
        }

        private static JArray RoutingCriteriaJson(RoutingPreferenceRule rule, List<string> warnings)
        {
            var arr = new JArray();
            var count = 0;
            try { count = rule.NumberOfCriteria; }
            catch (Exception) { return arr; }
            for (var i = 0; i < count; i++)
            {
                RoutingCriterionBase criterion = null;
                try { criterion = rule.GetCriterion(i); }
                catch (Exception) { }
                if (criterion == null)
                    continue;
                var primary = criterion as PrimarySizeCriterion;
                if (primary != null)
                {
                    var minMm = ToMm(primary.MinimumSize);
                    var maxMm = ToMm(primary.MaximumSize);
                    var unboundedMin = double.IsNaN(minMm) || double.IsInfinity(minMm) || minMm < 0 || Math.Abs(minMm) > 1000000;
                    var unboundedMax = double.IsNaN(maxMm) || double.IsInfinity(maxMm) || maxMm < 0 || Math.Abs(maxMm) > 1000000;
                    var crit = new JObject { ["kind"] = "PrimarySize" };
                    if (unboundedMin && unboundedMax)
                        crit["allSizes"] = true;
                    else
                    {
                        if (!unboundedMin) crit["minSizeMm"] = Round(minMm, 3);
                        if (!unboundedMax) crit["maxSizeMm"] = Round(maxMm, 3);
                    }
                    arr.Add(crit);
                }
                else
                {
                    arr.Add(new JObject { ["kind"] = criterion.GetType().Name });
                    if (warnings != null)
                        warnings.Add("Routing criterion " + criterion.GetType().Name + " cannot be edited by these tools; only its kind is reported.");
                }
            }
            return arr;
        }

        private static JObject RoutingRuleJson(Document doc, RoutingPreferenceRule rule, int index, List<string> warnings)
        {
            var obj = new JObject { ["index"] = index };
            try { obj["partId"] = IdValue(rule.MEPPartId); }
            catch (Exception) { obj["partId"] = null; }
            try { obj["description"] = rule.Description ?? ""; }
            catch (Exception) { obj["description"] = ""; }
            try
            {
                var partId = rule.MEPPartId;
                obj["partId"] = IdValue(partId);
                obj["part"] = RoutingPartJson(doc, partId);
            }
            catch (Exception ex)
            {
                obj["partError"] = ex.Message;
            }
            obj["criteria"] = RoutingCriteriaJson(rule, warnings);
            return obj;
        }

        private static void ClearRoutingGroup(RoutingPreferenceManager rpm, RoutingPreferenceRuleGroupType group)
        {
            for (var i = rpm.GetNumberOfRules(group) - 1; i >= 0; i--)
                rpm.RemoveRule(group, i);
        }

        private static RoutingPreferenceRule CloneRoutingRule(RoutingPreferenceRule source)
        {
            var clone = new RoutingPreferenceRule(source.MEPPartId, source.Description ?? "");
            var count = source.NumberOfCriteria;
            for (var i = 0; i < count; i++)
            {
                var criterion = source.GetCriterion(i);
                var primary = criterion as PrimarySizeCriterion;
                if (primary == null)
                    throw new ToolFailure("Cannot copy a routing rule with criterion type " + (criterion != null ? criterion.GetType().Name : "null") + ".");
                clone.AddCriterion(new PrimarySizeCriterion(primary.MinimumSize, primary.MaximumSize));
            }
            return clone;
        }

        private static RoutingPreferenceRule BuildRoutingRule(JToken entry, string defaultDescription)
        {
            var partId = MakeId((long)entry["partId"]);
            var description = (string)entry["description"];
            if (string.IsNullOrWhiteSpace(description))
                description = defaultDescription ?? "Routing rule";
            var rule = new RoutingPreferenceRule(partId, description);
            if (entry["minSizeMm"] != null && entry["maxSizeMm"] != null)
            {
                var min = (double)entry["minSizeMm"];
                var max = (double)entry["maxSizeMm"];
                rule.AddCriterion(new PrimarySizeCriterion(FromMm(min), FromMm(max)));
            }
            return rule;
        }

        private static List<T> ResolveMepTypesForPrepare<T>(Document doc, JObject args, string idField, string nameField, string kindLabel) where T : ElementType
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().ToList();
            var typeId = OptLong(args, idField);
            if (typeId.HasValue)
            {
                var byId = doc.GetElement(MakeId(typeId.Value)) as T;
                if (byId == null)
                    throw new ToolFailure(kindLabel + " type " + typeId.Value + " was not found.");
                return new List<T> { byId };
            }
            var typeName = Str(args, nameField);
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                var trimmed = typeName.Trim();
                var exact = all.Where(t => string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count > 0)
                    return exact;
                var partial = all.Where(t => (t.Name ?? "").IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (partial.Count == 1)
                    return partial;
                if (partial.Count > 1)
                    throw new ToolFailure(kindLabel + " type name \"" + trimmed + "\" is ambiguous: " + string.Join(", ", partial.Take(8).Select(t => (t.Name ?? "") + "#" + IdValue(t.Id))));
                throw new ToolFailure(kindLabel + " type \"" + trimmed + "\" was not found. Available: " + string.Join(", ", all.Take(12).Select(t => (t.Name ?? "") + "#" + IdValue(t.Id))));
            }
            return all;
        }

        private static List<long> ResolveManageTargetIds(Document doc, string kind, JObject args)
        {
            var ids = new List<long>();
            if (kind == "pipe")
                ids.AddRange(ResolveMepTypesForPrepare<PipeType>(doc, args, "typeId", "typeName", "Pipe").Select(t => IdValue(t.Id)));
            else
                ids.AddRange(ResolveMepTypesForPrepare<DuctType>(doc, args, "typeId", "typeName", "Duct").Select(t => IdValue(t.Id)));
            if (ids.Count == 0)
                throw new ToolFailure("No " + kind + " types were found in the document.");
            return ids;
        }

        // ---- get_mep_routing ----

        private RevitReadResult GetMepRouting(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var kindFilter = (Str(args, "kind") ?? "all").Trim().ToLowerInvariant();
            if (kindFilter != "all" && kindFilter != "pipe" && kindFilter != "duct")
                throw new ToolFailure("kind must be all, pipe, or duct.");
            var typeId = OptLong(args, "typeId");
            var typeName = Str(args, "typeName");
            RoutingPreferenceRuleGroupType? groupFilter = null;
            var groupText = Str(args, "group");
            if (!string.IsNullOrWhiteSpace(groupText))
            {
                if (!string.Equals(groupText.Trim(), "all", StringComparison.OrdinalIgnoreCase))
                    groupFilter = RequireRoutingGroup(groupText.Trim());
            }
            var includeEmpty = Bool(args, "includeEmptyGroups", false);
            var includeAvailable = Bool(args, "includeAvailableParts", false);
            var warnings = new List<string>();
            var types = new JArray();
            var matchedTypeId = false;

            void AddType(ElementType type, string kind)
            {
                if (typeId.HasValue && IdValue(type.Id) != typeId.Value)
                    return;
                if (!string.IsNullOrWhiteSpace(typeName) && (type.Name ?? "").IndexOf(typeName.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                    return;
                matchedTypeId |= typeId.HasValue;
                RoutingPreferenceManager rpm;
                if (kind == "pipe")
                {
                    var pt = type as PipeType;
                    rpm = pt != null ? pt.RoutingPreferenceManager : null;
                }
                else
                {
                    var dt = type as DuctType;
                    rpm = dt != null ? dt.RoutingPreferenceManager : null;
                }
                var entry = new JObject
                {
                    ["id"] = IdValue(type.Id),
                    ["kind"] = kind,
                    ["name"] = type.Name ?? "",
                    ["class"] = type.GetType().Name,
                };
                if (rpm == null)
                {
                    entry["preferredJunctionType"] = null;
                    entry["groups"] = new JArray();
                    types.Add(entry);
                    return;
                }
                try { entry["preferredJunctionType"] = rpm.PreferredJunctionType.ToString(); }
                catch (Exception) { entry["preferredJunctionType"] = null; }
                var groups = new JArray();
                foreach (var group in RoutingGroupOrder)
                {
                    if (groupFilter.HasValue && group != groupFilter.Value)
                        continue;
                    var count = 0;
                    try { count = rpm.GetNumberOfRules(group); }
                    catch (Exception) { }
                    if (count == 0 && !includeEmpty)
                        continue;
                    var groupObj = new JObject { ["group"] = group.ToString(), ["count"] = count, ["rules"] = new JArray() };
                    var rules = (JArray)groupObj["rules"];
                    for (var i = 0; i < count; i++)
                    {
                        try
                        {
                            var rule = rpm.GetRule(group, i);
                            if (rule != null)
                                rules.Add(RoutingRuleJson(doc, rule, i, warnings));
                        }
                        catch (Exception ex)
                        {
                            warnings.Add("Could not read " + kind + " type \"" + type.Name + "\" rule " + group + "[" + i + "]: " + ex.Message);
                        }
                    }
                    groups.Add(groupObj);
                }
                entry["groups"] = groups;
                types.Add(entry);
            }

            if (kindFilter == "all" || kindFilter == "pipe")
            {
                foreach (var pt in new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>().OrderBy(t => t.Name ?? ""))
                    AddType(pt, "pipe");
            }
            if (kindFilter == "all" || kindFilter == "duct")
            {
                foreach (var dt in new FilteredElementCollector(doc).OfClass(typeof(DuctType)).Cast<DuctType>().OrderBy(t => t.Name ?? ""))
                    AddType(dt, "duct");
            }
            if (typeId.HasValue && !matchedTypeId)
                throw new ToolFailure("Element " + typeId.Value + " is not a pipe or duct type.");
            var result = new JObject { ["types"] = types };
            if (includeAvailable)
            {
                var available = new JObject();
                var pipeArr = new JArray();
                var ductArr = new JArray();
                available["pipe"] = pipeArr;
                available["duct"] = ductArr;
                foreach (FamilySymbol fs in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_PipeFitting).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().OrderBy(s => s.Family != null ? s.Family.Name : "").ThenBy(s => s.Name ?? ""))
                    pipeArr.Add(RoutingPartJson(doc, fs.Id));
                foreach (var segment in new FilteredElementCollector(doc).OfClass(typeof(PipeSegment)).Cast<PipeSegment>().OrderBy(s => SafeElementName(s)))
                    pipeArr.Add(RoutingPartJson(doc, segment.Id));
                foreach (FamilySymbol fs in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_DuctFitting).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().OrderBy(s => s.Family != null ? s.Family.Name : "").ThenBy(s => s.Name ?? ""))
                    ductArr.Add(RoutingPartJson(doc, fs.Id));
                result["availableParts"] = available;
            }
            if (warnings.Count > 0)
                result["warnings"] = new JArray(warnings.Distinct().Take(30).ToArray());
            return RevitReadResult.FromJson(result);
        }

        // ---- set_mep_routing ----

        private RevitWritePlan PrepareSetMepRouting(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var payload = new JObject();
            var lines = new List<string>();
            var pipeTypes = new List<PipeType>();
            var ductTypes = new List<DuctType>();
            var pipeSelector = OptLong(args, "pipeTypeId").HasValue || !string.IsNullOrWhiteSpace(Str(args, "pipeTypeName"));
            var ductSelector = OptLong(args, "ductTypeId").HasValue || !string.IsNullOrWhiteSpace(Str(args, "ductTypeName"));
            if (pipeSelector)
            {
                pipeTypes = ResolveMepTypesForPrepare<PipeType>(doc, args, "pipeTypeId", "pipeTypeName", "Pipe");
                payload["pipeTargetIds"] = ToJArray(pipeTypes.Select(t => IdValue(t.Id)));
                lines.Add("Pipe types: " + string.Join(", ", pipeTypes.Take(6).Select(t => "\"" + (t.Name ?? "") + "\"#" + IdValue(t.Id))) + (pipeTypes.Count > 6 ? " …" : ""));
            }
            if (ductSelector)
            {
                ductTypes = ResolveMepTypesForPrepare<DuctType>(doc, args, "ductTypeId", "ductTypeName", "Duct");
                payload["ductTargetIds"] = ToJArray(ductTypes.Select(t => IdValue(t.Id)));
                lines.Add("Duct types: " + string.Join(", ", ductTypes.Take(6).Select(t => "\"" + (t.Name ?? "") + "\"#" + IdValue(t.Id))) + (ductTypes.Count > 6 ? " …" : ""));
            }
            payload["pipeHasSelector"] = pipeSelector;
            payload["ductHasSelector"] = ductSelector;

            var operations = new JArray();
            var shortcutGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var shortcutFields = new[]
            {
                Tuple.Create("pipe", RoutingPreferenceRuleGroupType.Elbows, "pipeElbowTypeId"),
                Tuple.Create("pipe", RoutingPreferenceRuleGroupType.Junctions, "pipeTeeTypeId"),
                Tuple.Create("pipe", RoutingPreferenceRuleGroupType.Transitions, "pipeTransitionTypeId"),
                Tuple.Create("pipe", RoutingPreferenceRuleGroupType.Unions, "pipeUnionTypeId"),
                Tuple.Create("pipe", RoutingPreferenceRuleGroupType.Crosses, "pipeCrossTypeId"),
                Tuple.Create("duct", RoutingPreferenceRuleGroupType.Elbows, "ductElbowTypeId"),
                Tuple.Create("duct", RoutingPreferenceRuleGroupType.Junctions, "ductTeeTypeId"),
                Tuple.Create("duct", RoutingPreferenceRuleGroupType.Transitions, "ductTransitionTypeId"),
                Tuple.Create("duct", RoutingPreferenceRuleGroupType.Unions, "ductUnionTypeId"),
                Tuple.Create("duct", RoutingPreferenceRuleGroupType.Crosses, "ductCrossTypeId"),
            };
            foreach (var item in shortcutFields)
            {
                var idValue = OptLong(args, item.Item3);
                if (!idValue.HasValue)
                    continue;
                var symbol = doc.GetElement(MakeId(idValue.Value)) as FamilySymbol;
                if (symbol == null)
                    throw new ToolFailure("Fitting type " + idValue.Value + " (" + item.Item3 + ") is not a loaded family symbol. Load the fitting family with load_family first.");
                var partKind = RoutingPartKind(symbol);
                if (!string.IsNullOrEmpty(partKind) && partKind != item.Item1)
                    throw new ToolFailure(item.Item3 + " references a " + partKind + " fitting (" + RoutingPartDisplay(symbol) + "), expected a " + item.Item1 + " fitting.");
                operations.Add(new JObject
                {
                    ["shortcut"] = true,
                    ["kind"] = item.Item1,
                    ["group"] = item.Item2.ToString(),
                    ["partId"] = IdValue(symbol.Id),
                    ["description"] = "ADSK fitting",
                });
                shortcutGroups.Add(item.Item1 + "|" + item.Item2);
                lines.Add(("Rule: " + item.Item1 + " " + item.Item2 + " = " + RoutingPartDisplay(symbol) + "#" + IdValue(symbol.Id)));
            }

            var mode = (Str(args, "mode") ?? "replace").Trim().ToLowerInvariant();
            if (mode != "replace" && mode != "append")
                throw new ToolFailure("mode must be replace or append.");
            payload["mode"] = mode;

            var ruleItems = Objects(args, "rules").ToList();
            foreach (var item in ruleItems)
            {
                var kind = RequiredStr(item, "kind").Trim().ToLowerInvariant();
                if (kind != "pipe" && kind != "duct")
                    throw new ToolFailure("rules[].kind must be pipe or duct.");
                var group = RequireRoutingGroup(RequiredStr(item, "group"));
                if (shortcutGroups.Contains(kind + "|" + group))
                    throw new ToolFailure("Routing group " + group + " for " + kind + " is specified both by a shortcut field and in rules; use only one.");
                var partId = OptLong(item, "partId");
                if (!partId.HasValue)
                    throw new ToolFailure("Each rules item requires partId (ElementId of a loaded family symbol or segment type).");
                var part = doc.GetElement(MakeId(partId.Value));
                var partDisplay = DescribeMepPart(doc, partId.Value);
                var partKind = RoutingPartKind(part);
                if (!string.IsNullOrEmpty(partKind) && partKind != kind)
                    throw new ToolFailure("Rule part " + partId.Value + " (" + partDisplay + ") is a " + partKind + " part, but the rule kind is " + kind + ".");
                var min = OptNum(item, "minSizeMm");
                var max = OptNum(item, "maxSizeMm");
                if (min.HasValue != max.HasValue)
                    throw new ToolFailure("Specify both minSizeMm and maxSizeMm for a PrimarySize criterion, or omit both.");
                if (min.HasValue && (min.Value < 0 || max.Value < 0 || min.Value > max.Value))
                    throw new ToolFailure("Invalid size criterion: minSizeMm must be >= 0 and <= maxSizeMm.");
                var entry = new JObject
                {
                    ["shortcut"] = false,
                    ["kind"] = kind,
                    ["group"] = group.ToString(),
                    ["partId"] = partId.Value,
                    ["description"] = string.IsNullOrWhiteSpace(Str(item, "description")) ? partDisplay : Str(item, "description").Trim(),
                };
                if (min.HasValue)
                {
                    entry["minSizeMm"] = min.Value;
                    entry["maxSizeMm"] = max.Value;
                }
                operations.Add(entry);
                lines.Add("Rule: " + kind + " " + group + " += " + partDisplay + "#" + partId.Value + (min.HasValue ? " [" + Round(min.Value, 2) + "–" + Round(max.Value, 2) + " mm]" : ""));
            }

            if (args["preferredJunctionType"] != null && !string.IsNullOrWhiteSpace(Str(args, "preferredJunctionType")))
            {
                var preferred = RequirePreferredJunction(Str(args, "preferredJunctionType").Trim());
                payload["preferredJunctionType"] = preferred.ToString();
                lines.Add("Preferred junction type: " + preferred);
            }
            if (operations.Count == 0 && payload["preferredJunctionType"] == null)
                throw new ToolFailure("No routing changes specified: provide fitting type ids, rules, or preferredJunctionType.");
            payload["operations"] = operations;
            if (lines.Count > 0)
                lines.Insert(0, "Mode: " + mode);
            return Plan("Configure MEP routing preferences", lines, payload);
        }

        private JObject ApplySetMepRouting(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            List<string> warnings;
            var details = new JArray();
            InTransaction(doc, "RevitIntelligentChat: set MEP routing", () =>
            {
                var pipeTypes = new List<PipeType>();
                var pipeTargetIds = Ids(payload, "pipeTargetIds");
                if (pipeTargetIds.Count > 0)
                {
                    foreach (var id in pipeTargetIds)
                    {
                        var pt = doc.GetElement(MakeId(id)) as PipeType;
                        if (pt != null) pipeTypes.Add(pt);
                    }
                }
                else
                {
                    pipeTypes = new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>().ToList();
                }
                var ductTypes = new List<DuctType>();
                var ductTargetIds = Ids(payload, "ductTargetIds");
                if (ductTargetIds.Count > 0)
                {
                    foreach (var id in ductTargetIds)
                    {
                        var dt = doc.GetElement(MakeId(id)) as DuctType;
                        if (dt != null) ductTypes.Add(dt);
                    }
                }
                else
                {
                    ductTypes = new FilteredElementCollector(doc).OfClass(typeof(DuctType)).Cast<DuctType>().ToList();
                }
                var operations = (payload["operations"] as JArray) ?? new JArray();
                var mode = (string)payload["mode"] ?? "replace";
                var preferredText = (string)payload["preferredJunctionType"];
                var hasPipeOps = operations.Any(o => string.Equals((string)o["kind"], "pipe", StringComparison.OrdinalIgnoreCase));
                var hasDuctOps = operations.Any(o => string.Equals((string)o["kind"], "duct", StringComparison.OrdinalIgnoreCase));
                var prefOnly = preferredText != null && !hasPipeOps && !hasDuctOps;
                var pipeHasSelector = payload["pipeHasSelector"] != null && (bool)payload["pipeHasSelector"];
                var ductHasSelector = payload["ductHasSelector"] != null && (bool)payload["ductHasSelector"];
                var prefForPipe = preferredText != null && (hasPipeOps || (prefOnly && (!ductHasSelector || pipeHasSelector)));
                var prefForDuct = preferredText != null && (hasDuctOps || (prefOnly && (!pipeHasSelector || ductHasSelector)));

                void ApplyToType(ElementType type, RoutingPreferenceManager rpm, string kind)
                {
                    var kindOps = operations.Where(o => string.Equals((string)o["kind"], kind, StringComparison.OrdinalIgnoreCase)).ToList();
                    var changed = new List<string>();
                    foreach (var op in kindOps)
                    {
                        var group = RequireRoutingGroup((string)op["group"]);
                        var isShortcut = op["shortcut"] != null && (bool)op["shortcut"];
                        if (!isShortcut)
                            continue;
                        try
                        {
                            ClearRoutingGroup(rpm, group);
                            rpm.AddRule(group, BuildRoutingRule(op, (string)op["description"]));
                        }
                        catch (Exception ex)
                        {
                            throw new ToolFailure("Revit rejected routing rule for " + kind + " type \"" + type.Name + "\" in group " + group + ": " + ex.Message);
                        }
                        changed.Add(group + "=" + (long)op["partId"]);
                    }
                    var regular = kindOps.Where(o => o["shortcut"] == null || !(bool)o["shortcut"]).ToList();
                    if (mode == "replace")
                    {
                        foreach (var groupName in regular.Select(o => (string)o["group"]).Distinct())
                        {
                            var group = RequireRoutingGroup(groupName);
                            try { ClearRoutingGroup(rpm, group); }
                            catch (Exception ex) { throw new ToolFailure("Revit could not clear routing group " + group + " for " + kind + " type \"" + type.Name + "\": " + ex.Message); }
                        }
                    }
                    foreach (var op in regular)
                    {
                        var group = RequireRoutingGroup((string)op["group"]);
                        try { rpm.AddRule(group, BuildRoutingRule(op, (string)op["description"])); }
                        catch (Exception ex)
                        {
                            throw new ToolFailure("Revit rejected routing rule for " + kind + " type \"" + type.Name + "\" in group " + group + ": " + ex.Message);
                        }
                        changed.Add(group + "=" + (long)op["partId"]);
                    }
                    var applyPref = (kind == "pipe" && prefForPipe) || (kind == "duct" && prefForDuct);
                    if (applyPref)
                    {
                        var preferred = RequirePreferredJunction(preferredText);
                        try { rpm.PreferredJunctionType = preferred; }
                        catch (Exception ex)
                        {
                            throw new ToolFailure("Revit could not set preferred junction type for " + kind + " type \"" + type.Name + "\": " + ex.Message);
                        }
                        changed.Add("PreferredJunctionType=" + preferred);
                    }
                    if (changed.Count > 0)
                    {
                        details.Add(new JObject
                        {
                            ["type"] = type.Name ?? "",
                            ["typeId"] = IdValue(type.Id),
                            ["kind"] = kind,
                            ["rules"] = string.Join(", ", changed),
                        });
                    }
                }

                foreach (var pt in pipeTypes)
                    ApplyToType(pt, pt.RoutingPreferenceManager, "pipe");
                foreach (var dt in ductTypes)
                    ApplyToType(dt, dt.RoutingPreferenceManager, "duct");
                if (details.Count == 0)
                    throw new ToolFailure("No pipe or duct types matched the request.");
                return 0;
            }, out warnings, deleteAllWarnings: true);
            var result = new JObject { ["applied"] = true, ["configured"] = details };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_mep_routing ----

        private RevitWritePlan PrepareManageMepRouting(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            var kind = RequiredStr(args, "kind").Trim().ToLowerInvariant();
            if (kind != "pipe" && kind != "duct")
                throw new ToolFailure("kind must be pipe or duct.");
            var payload = new JObject { ["action"] = action, ["kind"] = kind };
            var lines = new List<string>();
            switch (action)
            {
                case "duplicateType":
                {
                    var sourceId = OptLong(args, "typeId");
                    var sourceName = Str(args, "typeName");
                    if (!sourceId.HasValue && string.IsNullOrWhiteSpace(sourceName))
                        throw new ToolFailure("duplicateType requires typeId or typeName of the source type.");
                    var sources = kind == "pipe"
                        ? ResolveMepTypesForPrepare<PipeType>(doc, args, "typeId", "typeName", "Pipe").Cast<ElementType>().ToList()
                        : ResolveMepTypesForPrepare<DuctType>(doc, args, "typeId", "typeName", "Duct").Cast<ElementType>().ToList();
                    if (sources.Count != 1)
                        throw new ToolFailure("duplicateType requires exactly one source " + kind + " type; specify typeId.");
                    var newName = RequiredStr(args, "newName").Trim();
                    payload["sourceTypeId"] = IdValue(sources[0].Id);
                    payload["newName"] = newName;
                    lines.Add("Duplicate " + kind + " type \"" + (sources[0].Name ?? "") + "\"#" + IdValue(sources[0].Id) + " as \"" + newName + "\"");
                    lines.Add("The routing preferences of the source type are copied to the new type.");
                    return Plan("Duplicate MEP type", lines, payload);
                }
                case "addRule":
                {
                    var group = RequireRoutingGroup(RequiredStr(args, "group"));
                    var partId = OptLong(args, "partId");
                    if (!partId.HasValue)
                        throw new ToolFailure("addRule requires partId (ElementId of a loaded family symbol or segment type).");
                    var part = doc.GetElement(MakeId(partId.Value));
                    var partDisplay = DescribeMepPart(doc, partId.Value);
                    var partKind = RoutingPartKind(part);
                    if (!string.IsNullOrEmpty(partKind) && partKind != kind)
                        throw new ToolFailure("Part " + partId.Value + " (" + partDisplay + ") is a " + partKind + " part, but kind is " + kind + ".");
                    var min = OptNum(args, "minSizeMm");
                    var max = OptNum(args, "maxSizeMm");
                    if (min.HasValue != max.HasValue)
                        throw new ToolFailure("Specify both minSizeMm and maxSizeMm for a PrimarySize criterion, or omit both.");
                    if (min.HasValue && (min.Value < 0 || max.Value < 0 || min.Value > max.Value))
                        throw new ToolFailure("Invalid size criterion: minSizeMm must be >= 0 and <= maxSizeMm.");
                    var index = OptLong(args, "index");
                    if (index.HasValue && index.Value < 0)
                        throw new ToolFailure("index must be >= 0.");
                    payload["group"] = group.ToString();
                    payload["partId"] = partId.Value;
                    payload["description"] = string.IsNullOrWhiteSpace(Str(args, "description")) ? partDisplay : Str(args, "description").Trim();
                    if (min.HasValue) { payload["minSizeMm"] = min.Value; payload["maxSizeMm"] = max.Value; }
                    if (index.HasValue) payload["index"] = index.Value;
                    var targetIds = ResolveManageTargetIds(doc, kind, args);
                    payload["targetTypeIds"] = ToJArray(targetIds);
                    lines.Add("Target " + kind + " types: " + string.Join(", ", targetIds.Take(6).Select(id => "#" + id)) + (targetIds.Count > 6 ? " …" : ""));
                    lines.Add("Add rule to " + group + ": " + partDisplay + "#" + partId.Value + (min.HasValue ? " [" + Round(min.Value, 2) + "–" + Round(max.Value, 2) + " mm]" : "") + (index.HasValue ? " at index " + index.Value : " at end"));
                    return Plan("Add MEP routing rule", lines, payload);
                }
                case "removeRule":
                {
                    var group = RequireRoutingGroup(RequiredStr(args, "group"));
                    var index = OptLong(args, "index");
                    if (!index.HasValue || index.Value < 0)
                        throw new ToolFailure("removeRule requires index >= 0.");
                    payload["group"] = group.ToString();
                    payload["index"] = index.Value;
                    var targetIds = ResolveManageTargetIds(doc, kind, args);
                    payload["targetTypeIds"] = ToJArray(targetIds);
                    lines.Add("Target " + kind + " types: " + string.Join(", ", targetIds.Take(6).Select(id => "#" + id)) + (targetIds.Count > 6 ? " …" : ""));
                    lines.Add("Remove rule " + group + "[" + index.Value + "]");
                    return Plan("Remove MEP routing rule", lines, payload);
                }
                case "moveRule":
                {
                    var group = RequireRoutingGroup(RequiredStr(args, "group"));
                    var index = OptLong(args, "index");
                    var toIndex = OptLong(args, "toIndex");
                    if (!index.HasValue || index.Value < 0 || !toIndex.HasValue || toIndex.Value < 0)
                        throw new ToolFailure("moveRule requires index >= 0 and toIndex >= 0.");
                    payload["group"] = group.ToString();
                    payload["index"] = index.Value;
                    payload["toIndex"] = toIndex.Value;
                    var targetIds = ResolveManageTargetIds(doc, kind, args);
                    payload["targetTypeIds"] = ToJArray(targetIds);
                    lines.Add("Target " + kind + " types: " + string.Join(", ", targetIds.Take(6).Select(id => "#" + id)) + (targetIds.Count > 6 ? " …" : ""));
                    lines.Add("Move rule " + group + "[" + index.Value + "] -> [" + toIndex.Value + "]");
                    return Plan("Move MEP routing rule", lines, payload);
                }
                case "clearGroup":
                {
                    var group = RequireRoutingGroup(RequiredStr(args, "group"));
                    payload["group"] = group.ToString();
                    var targetIds = ResolveManageTargetIds(doc, kind, args);
                    payload["targetTypeIds"] = ToJArray(targetIds);
                    lines.Add("Target " + kind + " types: " + string.Join(", ", targetIds.Take(6).Select(id => "#" + id)) + (targetIds.Count > 6 ? " …" : ""));
                    lines.Add("Clear routing group " + group);
                    return Plan("Clear MEP routing group", lines, payload);
                }
                case "clearAllGroups":
                {
                    var targetIds = ResolveManageTargetIds(doc, kind, args);
                    payload["targetTypeIds"] = ToJArray(targetIds);
                    lines.Add("Target " + kind + " types: " + string.Join(", ", targetIds.Take(6).Select(id => "#" + id)) + (targetIds.Count > 6 ? " …" : ""));
                    lines.Add("Clear all routing groups of the selected types");
                    return Plan("Clear all MEP routing groups", lines, payload);
                }
                case "setPreferredJunction":
                {
                    var preferred = RequirePreferredJunction(RequiredStr(args, "preferredJunctionType").Trim());
                    payload["preferredJunctionType"] = preferred.ToString();
                    var targetIds = ResolveManageTargetIds(doc, kind, args);
                    payload["targetTypeIds"] = ToJArray(targetIds);
                    lines.Add("Target " + kind + " types: " + string.Join(", ", targetIds.Take(6).Select(id => "#" + id)) + (targetIds.Count > 6 ? " …" : ""));
                    lines.Add("Set preferred junction type: " + preferred);
                    return Plan("Set preferred junction type", lines, payload);
                }
                default:
                    throw new ToolFailure("action must be duplicateType, addRule, removeRule, moveRule, clearGroup, clearAllGroups, or setPreferredJunction.");
            }
        }

        private JObject ApplyManageMepRouting(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var kind = (string)payload["kind"];
            var result = new JObject { ["applied"] = true, ["action"] = action, ["kind"] = kind };
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: manage MEP routing", () =>
            {
                if (action == "duplicateType")
                {
                    var sourceElement = doc.GetElement(MakeId((long)payload["sourceTypeId"]));
                    ElementType source = kind == "pipe" ? sourceElement as PipeType : sourceElement as DuctType;
                    if (source == null)
                        throw new ToolFailure("Source " + kind + " type was not found.");
                    var newName = (string)payload["newName"];
                    ElementType duplicate;
                    try { duplicate = source.Duplicate(newName); }
                    catch (Exception ex) { throw new ToolFailure("Revit could not duplicate " + kind + " type \"" + (source.Name ?? "") + "\" as \"" + newName + "\": " + ex.Message); }
                    if (duplicate == null)
                        throw new ToolFailure("Revit did not duplicate " + kind + " type \"" + (source.Name ?? "") + "\".");
                    var isPipe = duplicate is PipeType && source is PipeType;
                    var isDuct = duplicate is DuctType && source is DuctType;
                    if (!isPipe && !isDuct)
                        throw new ToolFailure("Revit duplicated the element, but the result is not a " + kind + " type (" + duplicate.GetType().Name + ").");
                    var sourceRpm = isPipe ? ((PipeType)source).RoutingPreferenceManager : ((DuctType)source).RoutingPreferenceManager;
                    var targetRpm = isPipe ? ((PipeType)duplicate).RoutingPreferenceManager : ((DuctType)duplicate).RoutingPreferenceManager;
                    var copied = 0;
                    foreach (var group in RoutingGroupOrder)
                    {
                        var sourceRules = new List<RoutingPreferenceRule>();
                        var count = sourceRpm.GetNumberOfRules(group);
                        for (var i = 0; i < count; i++)
                            sourceRules.Add(sourceRpm.GetRule(group, i));
                        try
                        {
                            ClearRoutingGroup(targetRpm, group);
                            foreach (var sourceRule in sourceRules)
                            {
                                targetRpm.AddRule(group, CloneRoutingRule(sourceRule));
                                copied++;
                            }
                        }
                        catch (Exception ex)
                        {
                            throw new ToolFailure("Could not copy routing group " + group + " to the duplicated " + kind + " type: " + ex.Message);
                        }
                    }
                    try { targetRpm.PreferredJunctionType = sourceRpm.PreferredJunctionType; }
                    catch (Exception) { }
                    result["typeId"] = IdValue(duplicate.Id);
                    result["name"] = duplicate.Name ?? "";
                    result["sourceTypeId"] = IdValue(source.Id);
                    result["copiedRules"] = copied;
                    return 0;
                }

                var targetIds = Ids(payload, "targetTypeIds");
                var updated = new JArray();
                foreach (var id in targetIds)
                {
                    var type = doc.GetElement(MakeId(id)) as ElementType;
                    if (type == null)
                        continue;
                    RoutingPreferenceManager rpm;
                    if (kind == "pipe")
                    {
                        var pt = type as PipeType;
                        if (pt == null) throw new ToolFailure("Type " + id + " is not a pipe type.");
                        rpm = pt.RoutingPreferenceManager;
                    }
                    else
                    {
                        var dt = type as DuctType;
                        if (dt == null) throw new ToolFailure("Type " + id + " is not a duct type.");
                        rpm = dt.RoutingPreferenceManager;
                    }
                    var group = payload["group"] != null ? RequireRoutingGroup((string)payload["group"]) : RoutingPreferenceRuleGroupType.Undefined;
                    if (action == "clearAllGroups")
                    {
                        foreach (var routingGroup in RoutingGroupOrder)
                        {
                            try { ClearRoutingGroup(rpm, routingGroup); }
                            catch (Exception) { }
                        }
                    }
                    else if (action == "addRule")
                    {
                        var rule = BuildRoutingRule(payload, (string)payload["description"]);
                        var index = OptLong(payload, "index");
                        try
                        {
                            if (index.HasValue)
                                rpm.AddRule(group, rule, (int)index.Value);
                            else
                                rpm.AddRule(group, rule);
                        }
                        catch (Exception ex)
                        {
                            throw new ToolFailure("Revit rejected the rule for " + kind + " type \"" + (type.Name ?? "") + "\" in group " + group + ": " + ex.Message);
                        }
                    }
                    else if (action == "removeRule")
                    {
                        var index = (int)(long)payload["index"];
                        var count = rpm.GetNumberOfRules(group);
                        if (index < 0 || index >= count)
                            throw new ToolFailure("Rule index " + index + " is out of range for " + kind + " type \"" + (type.Name ?? "") + "\" group " + group + " (rules: " + count + ").");
                        rpm.RemoveRule(group, index);
                    }
                    else if (action == "moveRule")
                    {
                        var from = (int)(long)payload["index"];
                        var to = (int)(long)payload["toIndex"];
                        var count = rpm.GetNumberOfRules(group);
                        if (from < 0 || from >= count || to < 0 || to >= count)
                            throw new ToolFailure("moveRule indices are out of range for " + kind + " type \"" + (type.Name ?? "") + "\" group " + group + " (rules: " + count + ").");
                        if (from != to)
                        {
                            var rules = new List<RoutingPreferenceRule>();
                            for (var i = 0; i < count; i++)
                                rules.Add(CloneRoutingRule(rpm.GetRule(group, i)));
                            var moved = rules[from];
                            rules.RemoveAt(from);
                            rules.Insert(to, moved);
                            ClearRoutingGroup(rpm, group);
                            foreach (var rule in rules)
                                rpm.AddRule(group, rule);
                        }
                    }
                    else if (action == "clearGroup")
                    {
                        ClearRoutingGroup(rpm, group);
                    }
                    else if (action == "setPreferredJunction")
                    {
                        var preferred = RequirePreferredJunction((string)payload["preferredJunctionType"]);
                        try { rpm.PreferredJunctionType = preferred; }
                        catch (Exception ex)
                        {
                            throw new ToolFailure("Revit could not set preferred junction type for " + kind + " type \"" + (type.Name ?? "") + "\": " + ex.Message);
                        }
                    }
                    updated.Add(new JObject { ["typeId"] = IdValue(type.Id), ["name"] = type.Name ?? "" });
                }
                if (updated.Count == 0)
                    throw new ToolFailure("No target types were updated.");
                result["updated"] = updated;
                if (payload["group"] != null) result["group"] = (string)payload["group"];
                if (payload["index"] != null) result["index"] = (long)payload["index"];
                if (payload["toIndex"] != null) result["toIndex"] = (long)payload["toIndex"];
                if (payload["preferredJunctionType"] != null) result["preferredJunctionType"] = (string)payload["preferredJunctionType"];
                return 0;
            }, out warnings, deleteAllWarnings: true);
            AddWarnings(result, warnings);
            return result;
        }
    }
}

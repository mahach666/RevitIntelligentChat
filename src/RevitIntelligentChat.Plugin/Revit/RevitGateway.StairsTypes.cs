using System;
using System.Collections.Generic;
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
        // ---- stairs types ----

        private static StairsType ResolveStairsType(Document doc, JObject args, bool allowDefault)
        {
            var id = OptLong(args, "typeId");
            if (id.HasValue)
            {
                var byId = doc.GetElement(MakeId(id.Value)) as StairsType;
                if (byId == null) throw new ToolFailure("Element " + id.Value + " is not a StairsType.");
                return byId;
            }
            var all = new FilteredElementCollector(doc).OfClass(typeof(StairsType)).Cast<StairsType>().ToList();
            if (all.Count == 0)
                all = new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>().OfType<StairsType>().ToList();
            var name = Str(args, "typeName");
            if (!string.IsNullOrWhiteSpace(name))
            {
                var exact = all.FirstOrDefault(t => string.Equals(t.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
                var partial = all.Where(t => (t.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (partial.Count == 1) return partial[0];
                if (partial.Count > 1)
                    throw new ToolFailure("Stairs type \"" + name + "\" is ambiguous: " + string.Join(", ", all.Select(t => (t.Name ?? "") + " (#" + IdValue(t.Id) + ")")));
                throw new ToolFailure("Stairs type \"" + name + "\" not found. Available stairs types: " + string.Join(", ", all.Select(t => (t.Name ?? "") + " (#" + IdValue(t.Id) + ")")));
            }
            if (allowDefault && all.Count > 0)
                return all.OrderBy(t => t.Name ?? "").ThenBy(t => IdValue(t.Id)).First();
            throw new ToolFailure("Stairs type is not specified (typeName or typeId).");
        }

        private static ElementType ResolveAnyElementType(Document doc, JObject item, string idField, string nameField, string what)
        {
            var id = OptLong(item, idField);
            if (id.HasValue)
            {
                if (id.Value <= 0) return null;
                var byId = doc.GetElement(MakeId(id.Value)) as ElementType;
                if (byId == null) throw new ToolFailure(what + " type with id " + id.Value + " not found.");
                return byId;
            }
            var name = Str(item, nameField);
            if (string.IsNullOrWhiteSpace(name)) return null;
            var exact = new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>()
                .FirstOrDefault(t => string.Equals(t.Name ?? "", name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(FamilyName(doc, t) + ": " + (t.Name ?? ""), name, StringComparison.OrdinalIgnoreCase));
            if (exact == null) throw new ToolFailure(what + " type \"" + name + "\" not found.");
            return exact;
        }

        private static bool TryEnumValue<T>(string text, out T value) where T : struct
        {
            value = default(T);
            if (string.IsNullOrWhiteSpace(text)) return false;
            try { return Enum.TryParse<T>(text.Trim(), true, out value); }
            catch (Exception) { return false; }
        }

        private static void CollectStairsTypeSpec(Document doc, JObject item, JObject spec, string prefix, string field, string unit, double minValue, string error)
        {
            var token = item[field];
            if (token == null || token.Type == JTokenType.Null) return;
            var value = token.Value<double>();
            if (double.IsNaN(value) || value < minValue || value > 30000.0)
                throw new ToolFailure(prefix + field + " must be between " + minValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " and 30000 mm.");
            spec[field] = value;
        }

        private static JObject NormalizeStairsTypeSpec(Document doc, JObject item, bool requireSomething)
        {
            var spec = new JObject();
            CollectStairsTypeSpec(doc, item, spec, "", "maxRiserHeightMm", "mm", 1.0, "Max riser height");
            CollectStairsTypeSpec(doc, item, spec, "", "minTreadDepthMm", "mm", 1.0, "Min tread depth");
            CollectStairsTypeSpec(doc, item, spec, "", "minRunWidthMm", "mm", 1.0, "Min run width");
            CollectStairsTypeSpec(doc, item, spec, "", "notchExtensionMm", "mm", 0.0, "Notch extension");
            CollectStairsTypeSpec(doc, item, spec, "", "notchHorizontalGapMm", "mm", 0.0, "Notch horizontal gap");
            CollectStairsTypeSpec(doc, item, spec, "", "notchThicknessMm", "mm", 0.0, "Notch thickness");
            CollectStairsTypeSpec(doc, item, spec, "", "notchVerticalGapMm", "mm", 0.0, "Notch vertical gap");
            var runType = ResolveAnyElementType(doc, item, "runTypeId", "runTypeName", "StairsRunType");
            if (runType != null) spec["runTypeId"] = IdValue(runType.Id);
            var landingType = ResolveAnyElementType(doc, item, "landingTypeId", "landingTypeName", "StairsLandingType");
            if (landingType != null) spec["landingTypeId"] = IdValue(landingType.Id);
            var middleType = ResolveAnyElementType(doc, item, "middleSupportTypeId", "middleSupportTypeName", "Middle support");
            if (middleType != null) spec["middleSupportTypeId"] = IdValue(middleType.Id);
            var leftType = ResolveAnyElementType(doc, item, "leftSideSupportTypeId", "leftSideSupportTypeName", "Left side support");
            if (leftType != null) spec["leftSideSupportTypeId"] = IdValue(leftType.Id);
            var rightType = ResolveAnyElementType(doc, item, "rightSideSupportTypeId", "rightSideSupportTypeName", "Right side support");
            if (rightType != null) spec["rightSideSupportTypeId"] = IdValue(rightType.Id);
            if (item["endConnectionType"] != null && item["endConnectionType"].Type != JTokenType.Null)
            {
                StairsEndConnectionType value;
                if (!TryEnumValue((string)item["endConnectionType"], out value))
                    throw new ToolFailure("endConnectionType must be StraightCut or Notch.");
                spec["endConnectionType"] = value.ToString();
            }
            if (item["hasMiddleSupports"] != null && item["hasMiddleSupports"].Type != JTokenType.Null)
                spec["hasMiddleSupports"] = (bool)item["hasMiddleSupports"];
            if (item["middleSupportsNumber"] != null && item["middleSupportsNumber"].Type != JTokenType.Null)
            {
                var n = item["middleSupportsNumber"].Value<int>();
                if (n < 0) throw new ToolFailure("middleSupportsNumber must not be negative.");
                spec["middleSupportsNumber"] = n;
            }
            if (item["leftLateralOffsetMm"] != null && item["leftLateralOffsetMm"].Type != JTokenType.Null)
                spec["leftLateralOffsetMm"] = item["leftLateralOffsetMm"].Value<double>();
            if (item["rightLateralOffsetMm"] != null && item["rightLateralOffsetMm"].Type != JTokenType.Null)
                spec["rightLateralOffsetMm"] = item["rightLateralOffsetMm"].Value<double>();
            if (requireSomething && !spec.Properties().Any())
                throw new ToolFailure("No stairs type properties specified (maxRiserHeightMm, minTreadDepthMm, minRunWidthMm, ...).");
            return spec;
        }

        private static JObject StairsTypeValues(StairsType type)
        {
            if (type == null) return new JObject();
            return new JObject
            {
                ["typeId"] = IdValue(type.Id),
                ["name"] = type.Name ?? "",
                ["maxRiserHeightMm"] = Round(ToMm(type.MaxRiserHeight), 3),
                ["minTreadDepthMm"] = Round(ToMm(type.MinTreadDepth), 3),
                ["minRunWidthMm"] = Round(ToMm(type.MinRunWidth), 3),
                ["runTypeId"] = IdValue(type.RunType),
                ["landingTypeId"] = IdValue(type.LandingType),
                ["endConnectionType"] = type.EndConnectionType.ToString(),
            };
        }

        private RevitWritePlan PrepareManageStairsTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
            {
                var baseType = ResolveStairsType(doc, args, false);
                var newName = RequiredStr(args, "newName");
                if (new FilteredElementCollector(doc).OfClass(typeof(StairsType)).Cast<StairsType>().Any(t => string.Equals(t.Name ?? "", newName, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolFailure("A stairs type named \"" + newName + "\" already exists.");
                var spec = NormalizeStairsTypeSpec(doc, args, false);
                payload["typeId"] = IdValue(baseType.Id);
                payload["newName"] = newName;
                payload["spec"] = spec;
                lines.Add("Duplicate stairs type «" + (baseType.Name ?? "") + "» (#" + IdValue(baseType.Id) + ") → «" + newName + "»" + (spec.Properties().Any() ? ", " + spec.Properties().Count() + " property override(s)" : ""));
            }
            else if (string.Equals(action, "update", StringComparison.OrdinalIgnoreCase))
            {
                var type = ResolveStairsType(doc, args, false);
                var spec = NormalizeStairsTypeSpec(doc, args, true);
                payload["typeId"] = IdValue(type.Id);
                payload["spec"] = spec;
                lines.Add("Update stairs type «" + (type.Name ?? "") + "» (#" + IdValue(type.Id) + "): " + string.Join(", ", spec.Properties().Select(p => p.Name)));
            }
            else if (string.Equals(action, "rename", StringComparison.OrdinalIgnoreCase))
            {
                var type = ResolveStairsType(doc, args, false);
                var newName = RequiredStr(args, "newName");
                payload["typeId"] = IdValue(type.Id);
                payload["newName"] = newName;
                lines.Add("Rename stairs type «" + (type.Name ?? "") + "» → «" + newName + "»");
            }
            else if (string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase))
            {
                var type = ResolveStairsType(doc, args, false);
                var count = 0;
                try { count = new FilteredElementCollector(doc).OfClass(typeof(Stairs)).Cast<Stairs>().Count(s => s.GetTypeId() == type.Id); } catch (Exception) { }
                if (count > 0) throw new ToolFailure("Cannot delete stairs type «" + (type.Name ?? "") + "»: the model contains " + count + " stairs instance(s) of it.");
                payload["typeId"] = IdValue(type.Id);
                lines.Add("Delete stairs type «" + (type.Name ?? "") + "» (#" + IdValue(type.Id) + ")");
            }
            else throw new ToolFailure("action must be duplicate, update, rename, or delete.");
            return Plan("Stairs types: " + action, lines, payload);
        }

        private static void ApplyStairsTypeSpec(Document doc, StairsType type, JObject spec, List<JObject> problems)
        {
            if (spec == null || type == null) return;
            foreach (var prop in spec.Properties())
            {
                try
                {
                    switch (prop.Name)
                    {
                        case "maxRiserHeightMm": type.MaxRiserHeight = FromMm(prop.Value.Value<double>()); break;
                        case "minTreadDepthMm": type.MinTreadDepth = FromMm(prop.Value.Value<double>()); break;
                        case "minRunWidthMm": type.MinRunWidth = FromMm(prop.Value.Value<double>()); break;
                        case "runTypeId": type.RunType = MakeId(prop.Value.Value<long>()); break;
                        case "landingTypeId": type.LandingType = MakeId(prop.Value.Value<long>()); break;
                        case "middleSupportTypeId": type.MiddleSupportType = MakeId(prop.Value.Value<long>()); break;
                        case "leftSideSupportTypeId": type.LeftSideSupportType = MakeId(prop.Value.Value<long>()); break;
                        case "rightSideSupportTypeId": type.RightSideSupportType = MakeId(prop.Value.Value<long>()); break;
                        case "endConnectionType":
                            StairsEndConnectionType ec;
                            if (TryEnumValue(prop.Value.ToString(), out ec)) type.EndConnectionType = ec;
                            break;
                        case "hasMiddleSupports": type.HasMiddleSupports = prop.Value.Value<bool>(); break;
                        case "middleSupportsNumber": type.MiddleSupportsNumber = prop.Value.Value<int>(); break;
                        case "leftLateralOffsetMm": type.LeftLateralOffset = FromMm(prop.Value.Value<double>()); break;
                        case "rightLateralOffsetMm": type.RightLateralOffset = FromMm(prop.Value.Value<double>()); break;
                        case "notchExtensionMm": type.NotchExtension = FromMm(prop.Value.Value<double>()); break;
                        case "notchHorizontalGapMm": type.NotchHorizontalGap = FromMm(prop.Value.Value<double>()); break;
                        case "notchThicknessMm": type.NotchThickness = FromMm(prop.Value.Value<double>()); break;
                        case "notchVerticalGapMm": type.NotchVerticalGap = FromMm(prop.Value.Value<double>()); break;
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(new JObject { ["typeId"] = IdValue(type.Id), ["property"] = prop.Name, ["reason"] = ex.Message });
                }
            }
        }

        private JObject ApplyManageStairsTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "";
            var result = new JObject { ["applied"] = true, ["action"] = action };
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: stairs types", () =>
            {
                if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
                {
                    var baseType = doc.GetElement(MakeId((long)payload["typeId"])) as StairsType;
                    if (baseType == null) throw new ToolFailure("Base StairsType not found.");
                    var newType = baseType.Duplicate((string)payload["newName"]) as StairsType;
                    if (newType == null) throw new ToolFailure("Revit could not duplicate the stairs type.");
                    var list = new List<JObject>();
                    ApplyStairsTypeSpec(doc, newType, payload["spec"] as JObject, list);
                    if (list.Count > 0) problems = new JArray(list.Take(50));
                    result = StairsTypeValues(newType);
                    result["applied"] = true;
                    result["action"] = action;
                }
                else if (string.Equals(action, "update", StringComparison.OrdinalIgnoreCase))
                {
                    var type = doc.GetElement(MakeId((long)payload["typeId"])) as StairsType;
                    if (type == null) throw new ToolFailure("StairsType not found.");
                    var list = new List<JObject>();
                    ApplyStairsTypeSpec(doc, type, payload["spec"] as JObject, list);
                    if (list.Count > 0) problems = new JArray(list.Take(50));
                    result = StairsTypeValues(type);
                    result["applied"] = true;
                    result["action"] = action;
                }
                else if (string.Equals(action, "rename", StringComparison.OrdinalIgnoreCase))
                {
                    var type = doc.GetElement(MakeId((long)payload["typeId"])) as StairsType;
                    if (type == null) throw new ToolFailure("StairsType not found.");
                    type.Name = (string)payload["newName"];
                    result = StairsTypeValues(type);
                    result["applied"] = true;
                    result["action"] = action;
                }
                else if (string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase))
                {
                    var typeId = MakeId((long)payload["typeId"]);
                    var type = doc.GetElement(typeId) as StairsType;
                    if (type == null) throw new ToolFailure("StairsType not found.");
                    var name = type.Name ?? "";
                    doc.Delete(typeId);
                    result["applied"] = true;
                    result["action"] = action;
                    result["deleted"] = true;
                    result["typeId"] = IdValue(typeId);
                    result["name"] = name;
                }
                return 0;
            }, out warnings);
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, warnings);
            return result;
        }
    }
}

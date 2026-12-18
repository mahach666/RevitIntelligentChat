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
        // ---- manage_host_types ----

        private static string NormalizeHostClass(string value)
        {
            var c = (value ?? "").Trim().ToLowerInvariant();
            if (c == "wall" || c == "walls") return "wall";
            if (c == "floor" || c == "floors") return "floor";
            if (c == "ceiling" || c == "ceilings") return "ceiling";
            if (c == "roof" || c == "roofs") return "roof";
            return null;
        }

        private static ElementType FindHostType(Document doc, string hostClass, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            switch (hostClass)
            {
                case "wall": return new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
                case "floor": return new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
                case "ceiling": return new FilteredElementCollector(doc).OfClass(typeof(CeilingType)).Cast<CeilingType>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
                case "roof": return new FilteredElementCollector(doc).OfClass(typeof(RoofType)).Cast<RoofType>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
            }
            return null;
        }

        private static ElementType DefaultHostType(Document doc, string hostClass)
        {
            switch (hostClass)
            {
                case "wall":
                    var wt = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().ToList();
                    return wt.FirstOrDefault(t => { try { return t.Kind == WallKind.Basic; } catch (Exception) { return false; } }) ?? wt.FirstOrDefault();
                case "floor": return new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().FirstOrDefault();
                case "ceiling": return new FilteredElementCollector(doc).OfClass(typeof(CeilingType)).Cast<CeilingType>().FirstOrDefault();
                case "roof": return new FilteredElementCollector(doc).OfClass(typeof(RoofType)).Cast<RoofType>().FirstOrDefault();
            }
            return null;
        }

        private static Material ResolveMaterialByNameOrId(Document doc, JObject layer)
        {
            var materialId = OptLong(layer, "materialId");
            if (materialId.HasValue)
            {
                var byId = doc.GetElement(MakeId(materialId.Value)) as Material;
                if (byId == null) throw new ToolFailure("Layer material with id " + materialId.Value + " not found.");
                return byId;
            }
            var name = Str(layer, "material");
            if (string.IsNullOrWhiteSpace(name)) return null;
            var material = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal))
                ?? new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                    .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (material == null) throw new ToolFailure("Layer material \"" + name + "\" not found.");
            return material;
        }

        private RevitWritePlan PrepareManageHostTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "types").ToList();
            if (items.Count == 0) throw new ToolFailure("No host types specified (types).");
            var lines = new List<string>();
            var payloadItems = new JArray();
            foreach (var item in items)
            {
                var hostClass = NormalizeHostClass(Str(item, "class"));
                if (hostClass == null) throw new ToolFailure("Type class must be Wall, Floor, Ceiling or Roof.");
                var name = RequiredStr(item, "name");
                var existing = FindHostType(doc, hostClass, name);
                var layers = item["layers"] as JArray;
                if (layers != null && layers.Count > 0)
                {
                    foreach (JObject layer in layers)
                    {
                        var fn = Str(layer, "function");
                        MaterialFunctionAssignment parsed;
                        if (string.IsNullOrWhiteSpace(fn) || !Enum.TryParse(fn.Trim(), true, out parsed))
                            throw new ToolFailure("Unknown layer function \"" + fn + "\" for type \"" + name + "\".");
                        if (layer["thickness"] == null) throw new ToolFailure("Layer thickness is required for type \"" + name + "\".");
                        ResolveMaterialByNameOrId(doc, layer);
                    }
                }
                var baseItem = new JObject
                {
                    ["class"] = hostClass,
                    ["name"] = name,
                };
                if (item["baseTypeId"] != null) baseItem["baseTypeId"] = item["baseTypeId"];
                if (item["baseTypeName"] != null) baseItem["baseTypeName"] = item["baseTypeName"];
                if (layers != null) baseItem["layers"] = layers.DeepClone();
                payloadItems.Add(baseItem);
                if (existing != null)
                    lines.Add("Update " + hostClass + " type \"" + name + "\" (id " + IdValue(existing.Id) + ")" + (layers != null && layers.Count > 0 ? " with " + layers.Count + " compound layers" : ""));
                else
                    lines.Add("Create " + hostClass + " type \"" + name + "\"" + (layers != null && layers.Count > 0 ? " with " + layers.Count + " compound layers" : ""));
            }
            return Plan("Manage host types: " + payloadItems.Count, lines.Take(30), new JObject { ["types"] = payloadItems });
        }

        private static bool TrySetCompoundStructure(ElementType type, IList<CompoundStructureLayer> layers, out string error)
        {
            error = null;
            var host = type as HostObjAttributes;
            if (host == null) { error = "not a host object type"; return false; }
            var cs = CompoundStructure.CreateSimpleCompoundStructure(layers);
            if (cs == null) { error = "Revit did not build a compound structure"; return false; }
            if (!(type is WallType))
            {
                try { cs.EndCap = EndCapCondition.NoEndCap; } catch (Exception) { }
            }
            // Set structural material index to the last structural layer if possible.
            try
            {
                for (int i = layers.Count - 1; i >= 0; i--)
                {
                    if (layers[i].Function == MaterialFunctionAssignment.Structure)
                    {
                        cs.StructuralMaterialIndex = i;
                        break;
                    }
                }
            }
            catch (Exception) { }
            host.SetCompoundStructure(cs);
            var check = host.GetCompoundStructure();
            if (check == null) { error = "compound structure was not assigned"; return false; }
            if (check.LayerCount != layers.Count)
            {
                error = "layer count after assignment is " + check.LayerCount + " instead of " + layers.Count;
                return false;
            }
            return true;
        }

        private ElementType ResolveHostBaseType(Document doc, string hostClass, JObject item)
        {
            ElementType baseType = null;
            var baseId = OptLong(item, "baseTypeId");
            if (baseId.HasValue) baseType = doc.GetElement(MakeId(baseId.Value)) as ElementType;
            if (baseType == null && !string.IsNullOrWhiteSpace(Str(item, "baseTypeName")))
                baseType = FindHostType(doc, hostClass, Str(item, "baseTypeName"));
            if (baseType == null) baseType = DefaultHostType(doc, hostClass);
            return baseType;
        }

        private JObject ApplyManageHostTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["types"] as JArray) ?? new JArray();
            var created = new JArray();
            var updated = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: manage host types", () =>
            {
                foreach (JObject item in items)
                {
                    var hostClass = (string)item["class"];
                    var name = (string)item["name"];
                    try
                    {
                        var existing = FindHostType(doc, hostClass, name);
                        ElementType baseType = ResolveHostBaseType(doc, hostClass, item);
                        if (hostClass == "wall" && existing is WallType && baseType is WallType)
                        {
                            var existingKind = ((WallType)existing).Kind;
                            var baseKind = ((WallType)baseType).Kind;
                            if (existingKind != baseKind)
                            {
                                // A wall type kind is read-only in Revit: rename the old type, create a new one of the requested kind,
                                // and return the old id so the caller can reassign instances and delete the unused old type.
                                var oldId = existing.Id;
                                var oldName = name + " (old " + IdValue(oldId) + ")";
                                try { existing.Name = oldName; }
                                catch (Exception) { throw new ToolFailure("Could not rename old wall type \"" + name + "\" to free the name for a " + baseKind + " type: " + oldName); }
                                var replacement = baseType.Duplicate(name) as ElementType;
                                if (replacement == null) throw new ToolFailure("Revit did not duplicate the base wall type.");
                                var createdResult = new JObject
                                {
                                    ["class"] = hostClass,
                                    ["name"] = name,
                                    ["typeId"] = IdValue(replacement.Id),
                                    ["created"] = true,
                                    ["kind"] = SafeKind(replacement),
                                    ["widthMm"] = SafeWidthMm(replacement),
                                    ["replacedOldTypeId"] = IdValue(oldId),
                                    ["replacedOldTypeName"] = oldName,
                                };
                                ApplyHostTypeLayers(doc, replacement, item, createdResult);
                                created.Add(createdResult);
                                continue;
                            }
                        }
                        ElementType target = existing;
                        var isNew = false;
                        if (target == null)
                        {
                            if (baseType == null) throw new ToolFailure("No base " + hostClass + " type is available to duplicate.");
                            var dup = baseType.Duplicate(name);
                            target = dup as ElementType;
                            if (target == null) throw new ToolFailure("Revit did not duplicate the base " + hostClass + " type.");
                            if (!string.Equals(target.Name, name, StringComparison.Ordinal))
                            {
                                try { target.Name = name; } catch (Exception) { }
                            }
                            isNew = true;
                        }
                        var result = new JObject
                        {
                            ["class"] = hostClass,
                            ["name"] = name,
                            ["typeId"] = IdValue(target.Id),
                            ["created"] = isNew,
                        };
                        ApplyHostTypeLayers(doc, target, item, result);
                        if (isNew) created.Add(result); else updated.Add(result);
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["class"] = hostClass, ["name"] = name, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var output = new JObject
            {
                ["applied"] = created.Count > 0 || updated.Count > 0,
                ["created"] = created,
                ["updated"] = updated,
            };
            if (problems.Count > 0) output["problems"] = new JArray(problems.Take(50));
            AddWarnings(output, warnings);
            return output;
        }

        private static string SafeKind(ElementType target)
        {
            try { return target is WallType ? ((WallType)target).Kind.ToString() : ""; } catch (Exception) { return ""; }
        }

        private static double? SafeWidthMm(ElementType target)
        {
            try { return Round(ToMm(((HostObjAttributes)target).GetCompoundStructure() != null ? ((HostObjAttributes)target).GetCompoundStructure().GetWidth() : 0), 3); }
            catch (Exception) { return null; }
        }

        private static void ApplyHostTypeLayers(Document doc, ElementType target, JObject item, JObject result)
        {
            var layersJson = item["layers"] as JArray;
            if (layersJson != null && layersJson.Count > 0)
            {
                var layers = new List<CompoundStructureLayer>();
                foreach (JObject layer in layersJson)
                {
                    MaterialFunctionAssignment fn;
                    Enum.TryParse((string)layer["function"], true, out fn);
                    var width = FromMm((double)layer["thickness"]);
                    var mat = ResolveMaterialByNameOrId(doc, layer);
                    var matId = mat != null ? mat.Id : ElementId.InvalidElementId;
                    layers.Add(new CompoundStructureLayer(width, fn, matId));
                }
                string error;
                if (!TrySetCompoundStructure(target, layers, out error))
                    throw new ToolFailure("Could not set compound structure: " + error);
                var cs = ((HostObjAttributes)target).GetCompoundStructure();
                result["layerCount"] = cs.LayerCount;
                result["widthMm"] = Round(ToMm(cs.GetWidth()), 3);
                var layerRows = new JArray();
                foreach (var layer in cs.GetLayers())
                {
                    var mat = layer.MaterialId != null && layer.MaterialId != ElementId.InvalidElementId ? doc.GetElement(layer.MaterialId) as Material : null;
                    layerRows.Add(new JObject
                    {
                        ["function"] = layer.Function.ToString(),
                        ["thicknessMm"] = Round(ToMm(layer.Width), 3),
                        ["material"] = mat != null ? mat.Name ?? "" : "",
                    });
                }
                result["layers"] = layerRows;
            }
            else if (target is WallType)
            {
                result["kind"] = SafeKind(target);
                try { result["widthMm"] = Round(ToMm(((WallType)target).Width), 3); } catch (Exception) { }
            }
        }
    }
}

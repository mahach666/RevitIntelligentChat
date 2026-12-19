using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private static AppearanceAssetElement ResolveAppearanceAsset(Document doc, JObject args, string idField = "assetId", string nameField = "assetName")
        {
            var id = OptLong(args, idField);
            var all = new FilteredElementCollector(doc).OfClass(typeof(AppearanceAssetElement)).Cast<AppearanceAssetElement>().ToList();
            if (id.HasValue)
            {
                var byId = all.FirstOrDefault(a => IdValue(a.Id) == id.Value);
                if (byId == null) throw new ToolFailure("AppearanceAssetElement with id " + id.Value + " not found.");
                return byId;
            }
            var name = Str(args, nameField);
            if (string.IsNullOrWhiteSpace(name)) throw new ToolFailure("Specify " + idField + " or " + nameField + ".");
            var exact = all.FirstOrDefault(a => string.Equals(a.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = all.Where(a => (a.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("AppearanceAssetElement \"" + name + "\" " + (partial.Count == 0 ? "not found." : "is ambiguous: " + string.Join(", ", partial.Take(8).Select(a => a.Name))));
        }

        private static Material ResolveMaterialForAsset(Document doc, JObject args, bool required)
        {
            var id = OptLong(args, "materialId");
            if (!id.HasValue) id = OptLong(args, "assignMaterialId");
            if (id.HasValue)
            {
                var byId = doc.GetElement(MakeId(id.Value)) as Material;
                if (byId == null) throw new ToolFailure("Material with id " + id.Value + " not found.");
                return byId;
            }
            var name = Str(args, "materialName") ?? Str(args, "assignMaterialName");
            if (string.IsNullOrWhiteSpace(name))
            {
                if (required) throw new ToolFailure("Specify materialName/materialId.");
                return null;
            }
            var match = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().FirstOrDefault(m => string.Equals(m.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
            if (match == null) throw new ToolFailure("Material \"" + name + "\" not found.");
            return match;
        }

        private static AssetProperty FindAssetProperty(Asset asset, string name, int depth = 0)
        {
            if (asset == null || depth > 8 || string.IsNullOrWhiteSpace(name)) return null;
            AssetProperty direct = null;
            try { direct = asset.FindByName(name); } catch (Exception) { }
            if (direct != null) return direct;
            // enumerate the asset property tree directly (connected assets can be nested)
            var props = new List<AssetProperty>();
            try
            {
                for (var i = 0; i < asset.Size; i++)
                {
                    var p = asset.Get(i);
                    if (p != null) props.Add(p);
                }
            }
            catch (Exception) { }
            foreach (var prop in props)
            {
                Asset sub = null;
                try { sub = prop.GetSingleConnectedAsset(); } catch (Exception) { }
                if (sub != null)
                {
                    var found = FindAssetProperty(sub, name, depth + 1);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static void CollectAssetPropertyNames(Asset asset, string prefix, List<string> names, int depth = 0)
        {
            if (asset == null || depth > 8) return;
            try
            {
                for (var i = 0; i < asset.Size; i++)
                {
                    var p = asset.Get(i);
                    if (p == null) continue;
                    var full = string.IsNullOrEmpty(prefix) ? (p.Name ?? "") : prefix + "." + (p.Name ?? "");
                    names.Add(full);
                    Asset sub = null;
                    try { sub = p.GetSingleConnectedAsset(); } catch (Exception) { }
                    if (sub != null) CollectAssetPropertyNames(sub, full, names, depth + 1);
                }
            }
            catch (Exception) { }
        }

        private static JToken AssetPropertyValue(AssetProperty prop)
        {
            if (prop == null) return null;
            try
            {
                if (prop is AssetPropertyBoolean b) return b.Value;
                if (prop is AssetPropertyInteger i) return i.Value;
                if (prop is AssetPropertyFloat f) return f.Value;
                if (prop is AssetPropertyDouble d) return d.Value;
                if (prop is AssetPropertyDistance dist) return dist.Value;
                if (prop is AssetPropertyString s) return s.Value ?? "";
                if (prop is AssetPropertyDoubleArray4d c) return c.GetValueAsColor() != null ? HexColor(c.GetValueAsColor().Red, c.GetValueAsColor().Green, c.GetValueAsColor().Blue) : "";
                if (prop is AssetPropertyDoubleArray3d x) { var v = x.GetValueAsXYZ(); return v != null ? PointJson(v) : null; }
            }
            catch (Exception) { }
            return null;
        }

        private static void SetAssetPropertyValue(AssetProperty prop, JToken value)
        {
            if (prop == null) throw new ToolFailure("Asset property not found.");
            if (value == null || value.Type == JTokenType.Null) throw new ToolFailure("Property \"" + prop.Name + "\" value is null.");
            if (prop is AssetPropertyBoolean b)
            {
                if (value.Type != JTokenType.Boolean) throw new ToolFailure("Property \"" + prop.Name + "\" requires a boolean value.");
                b.Value = value.Value<bool>();
            }
            else if (prop is AssetPropertyInteger i)
            {
                i.Value = value.Value<int>();
            }
            else if (prop is AssetPropertyFloat f)
            {
                f.Value = value.Value<float>();
            }
            else if (prop is AssetPropertyDouble d)
            {
                d.Value = value.Value<double>();
            }
            else if (prop is AssetPropertyDistance dist)
            {
                dist.Value = value.Value<double>();
            }
            else if (prop is AssetPropertyString s)
            {
                s.Value = value.Type == JTokenType.String ? (string)value : value.ToString(Newtonsoft.Json.Formatting.None);
            }
            else if (prop is AssetPropertyDoubleArray4d c)
            {
                var color = ParseColorToken(value, "property " + prop.Name);
                if (color == null) throw new ToolFailure("Property \"" + prop.Name + "\" requires a color (#RRGGBB or [r,g,b]).");
                c.SetValueAsColor(color);
            }
            else if (prop is AssetPropertyDoubleArray3d x)
            {
                x.SetValueAsXYZ(ToVector(value));
            }
            else
                throw new ToolFailure("Asset property \"" + prop.Name + "\" has unsupported type " + prop.GetType().Name + ".");
        }

        private RevitReadResult ListAppearanceAssets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var filter = Str(args, "filter");
            var rows = new List<object[]>();
            foreach (AppearanceAssetElement assetElem in new FilteredElementCollector(doc).OfClass(typeof(AppearanceAssetElement)).Cast<AppearanceAssetElement>().OrderBy(a => a.Name))
            {
                if (!string.IsNullOrEmpty(filter) && (assetElem.Name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var assetType = "";
                var title = "";
                var library = "";
                try { var asset = assetElem.GetRenderingAsset(); if (asset != null) { assetType = asset.AssetType.ToString(); title = asset.Title ?? ""; library = asset.LibraryName ?? ""; } } catch (Exception) { }
                rows.Add(new object[] { IdValue(assetElem.Id), assetElem.Name ?? "", assetType, title, library });
            }
            return RevitReadResult.FromTable(new RevitTable("Appearance assets", new[] { "id", "name", "assetType", "title", "library" }, rows));
        }

        private RevitWritePlan PrepareManageAppearanceAssets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
            {
                AppearanceAssetElement source = null;
                var sourceId = OptLong(args, "sourceAssetId");
                var sourceName = Str(args, "sourceAssetName");
                if (sourceId.HasValue || !string.IsNullOrWhiteSpace(sourceName))
                    source = ResolveAppearanceAsset(doc, args, "sourceAssetId", "sourceAssetName");
                else
                {
                    var sourceMat = ResolveMaterialForAsset(doc, new JObject { ["sourceMaterialId"] = args["sourceMaterialId"], ["assignMaterialId"] = args["sourceMaterialId"] }, false);
                    if (sourceMat == null)
                    {
                        var matName = Str(args, "sourceMaterialName");
                        if (string.IsNullOrWhiteSpace(matName)) throw new ToolFailure("Specify sourceAssetId/sourceAssetName or sourceMaterialName/sourceMaterialId for duplicate.");
                        sourceMat = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().FirstOrDefault(m => string.Equals(m.Name ?? "", matName, StringComparison.OrdinalIgnoreCase));
                        if (sourceMat == null) throw new ToolFailure("Source material \"" + matName + "\" not found.");
                    }
                    if (sourceMat.AppearanceAssetId == null || sourceMat.AppearanceAssetId == ElementId.InvalidElementId)
                        throw new ToolFailure("Source material \"" + (sourceMat.Name ?? "") + "\" has no appearance asset.");
                    source = doc.GetElement(sourceMat.AppearanceAssetId) as AppearanceAssetElement;
                    if (source == null) throw new ToolFailure("Source material appearance asset not found.");
                }
                var newName = RequiredStr(args, "newName");
                if (AppearanceAssetElement.GetAppearanceAssetElementByName(doc, newName) != null)
                    throw new ToolFailure("An appearance asset named \"" + newName + "\" already exists.");
                payload["sourceAssetId"] = IdValue(source.Id);
                payload["newName"] = newName;
                var assignMat = ResolveMaterialForAsset(doc, args, false);
                if (assignMat != null)
                {
                    payload["assignMaterialId"] = IdValue(assignMat.Id);
                    lines.Add("Duplicate appearance asset «" + (source.Name ?? "") + "» → «" + newName + "» and assign to material «" + (assignMat.Name ?? "") + "»");
                }
                else
                    lines.Add("Duplicate appearance asset «" + (source.Name ?? "") + "» (#" + IdValue(source.Id) + ") → «" + newName + "»");
            }
            else if (string.Equals(action, "assign", StringComparison.OrdinalIgnoreCase))
            {
                var mat = ResolveMaterialForAsset(doc, args, true);
                var asset = ResolveAppearanceAsset(doc, args, "assetId", "assetName");
                payload["materialId"] = IdValue(mat.Id);
                payload["assetId"] = IdValue(asset.Id);
                lines.Add("Assign appearance asset «" + (asset.Name ?? "") + "» (#" + IdValue(asset.Id) + ") to material «" + (mat.Name ?? "") + "» (#" + IdValue(mat.Id) + ")");
            }
            else if (string.Equals(action, "update", StringComparison.OrdinalIgnoreCase))
            {
                var asset = ResolveAppearanceAsset(doc, args, "assetId", "assetName");
                var props = args["properties"] as JObject;
                if (props == null || !props.Properties().Any()) throw new ToolFailure("Specify properties {propertyName: value} for update.");
                payload["assetId"] = IdValue(asset.Id);
                payload["properties"] = props.DeepClone();
                lines.Add("Update appearance asset «" + (asset.Name ?? "") + "» (#" + IdValue(asset.Id) + "): " + string.Join(", ", props.Properties().Select(p => p.Name)));
            }
            else throw new ToolFailure("action must be duplicate, assign, or update.");
            return Plan("Appearance assets: " + action, lines, payload);
        }

        private JObject ApplyManageAppearanceAssets(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "";
            var result = new JObject { ["applied"] = true, ["action"] = action };
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: appearance assets", () =>
            {
                if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
                {
                    var source = doc.GetElement(MakeId((long)payload["sourceAssetId"])) as AppearanceAssetElement;
                    if (source == null) throw new ToolFailure("Source appearance asset not found.");
                    var copy = source.Duplicate((string)payload["newName"]);
                    if (copy == null) throw new ToolFailure("Revit did not duplicate the appearance asset.");
                    result["assetId"] = IdValue(copy.Id);
                    result["name"] = copy.Name ?? "";
                    if (payload["assignMaterialId"] != null)
                    {
                        var mat = doc.GetElement(MakeId((long)payload["assignMaterialId"])) as Material;
                        if (mat == null) throw new ToolFailure("Target material not found.");
                        mat.AppearanceAssetId = copy.Id;
                        result["materialId"] = IdValue(mat.Id);
                        result["materialName"] = mat.Name ?? "";
                    }
                }
                else if (string.Equals(action, "assign", StringComparison.OrdinalIgnoreCase))
                {
                    var mat = doc.GetElement(MakeId((long)payload["materialId"])) as Material;
                    var asset = doc.GetElement(MakeId((long)payload["assetId"])) as AppearanceAssetElement;
                    if (mat == null || asset == null) throw new ToolFailure("Material or appearance asset not found.");
                    mat.AppearanceAssetId = asset.Id;
                    result["assetId"] = IdValue(asset.Id);
                    result["name"] = asset.Name ?? "";
                    result["materialId"] = IdValue(mat.Id);
                    result["materialName"] = mat.Name ?? "";
                }
                else if (string.Equals(action, "update", StringComparison.OrdinalIgnoreCase))
                {
                    var assetElem = doc.GetElement(MakeId((long)payload["assetId"])) as AppearanceAssetElement;
                    if (assetElem == null) throw new ToolFailure("Appearance asset not found.");
                    var updated = new JArray();
                    var availableNames = new List<string>();
                    var readAsset = assetElem.GetRenderingAsset();
                    if (readAsset == null) throw new ToolFailure("The appearance asset has no rendering asset data.");
                    CollectAssetPropertyNames(readAsset, "", availableNames);
                    if (availableNames.Count == 0)
                    {
                        try
                        {
                            for (var i = 0; i < readAsset.Size; i++)
                            {
                                var p0 = readAsset.Get(i);
                                if (p0 != null) availableNames.Add(p0.Name ?? "");
                            }
                        }
                        catch (Exception) { }
                    }
                    using (var editScope = new AppearanceAssetEditScope(doc))
                    {
                        var editableAsset = editScope.Start(assetElem.Id);
                        if (editableAsset == null) throw new ToolFailure("AppearanceAssetEditScope could not start editing the appearance asset.");
                        foreach (var prop in ((JObject)payload["properties"]).Properties())
                        {
                            var assetProp = FindAssetProperty(editableAsset, prop.Name) ?? FindAssetProperty(readAsset, prop.Name);
                            if (assetProp == null)
                            {
                                problems.Add(new JObject
                                {
                                    ["property"] = prop.Name,
                                    ["reason"] = "property not found in the asset (Revit asset property names are schema names such as generic_diffuse; names are case-sensitive)",
                                    ["available"] = new JArray(availableNames.Take(120)),
                                });
                                continue;
                            }
                            try
                            {
                                SetAssetPropertyValue(assetProp, prop.Value);
                                var readVal = AssetPropertyValue(assetProp);
                                updated.Add(new JObject { ["property"] = prop.Name, ["value"] = readVal != null ? readVal : prop.Value.DeepClone() });
                            }
                            catch (Exception ex)
                            {
                                problems.Add(new JObject { ["property"] = prop.Name, ["reason"] = ex.Message });
                            }
                        }
                        try { editScope.Commit(true); }
                        catch (Exception ex) { if (updated.Count > 0) throw new ToolFailure("Could not commit appearance asset changes: " + ex.Message); }
                    }
                    result["assetId"] = IdValue(assetElem.Id);
                    result["name"] = assetElem.Name ?? "";
                    result["updated"] = updated;
                }
                return 0;
            }, out warnings);
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}

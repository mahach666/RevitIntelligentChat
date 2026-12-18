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
        private sealed class LegacyTakeoffSpec
        {
            public string TypeName;
            public double LengthMm;
            public double ProjectionMm;
        }

        private RevitWritePlan PrepareFixLegacyTakeoffFittings(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("No takeoff fittings specified (items).");
            var sourceFamilyName = (Str(args, "sourceFamilyName", null) ?? "").Trim();
            if (sourceFamilyName.Length == 0)
                throw new ToolFailure("sourceFamilyName is required.");
            var familyFilePath = (Str(args, "familyFilePath", null) ?? "").Trim();
            if (familyFilePath.Length == 0)
                throw new ToolFailure("familyFilePath is required.");
            var overwrite = Bool(args, "overwrite", false);
            if (File.Exists(familyFilePath) && !overwrite)
                throw new ToolFailure("The file already exists: " + familyFilePath + ". Specify overwrite=true to replace it, or choose a different path.");
            var targetFamilyName = Path.GetFileNameWithoutExtension(familyFilePath).Trim();
            if (targetFamilyName.Length == 0)
                throw new ToolFailure("familyFilePath must contain a file name.");
            if (!familyFilePath.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("familyFilePath must have the .rfa extension.");
            var payloadItems = new JArray();
            var specs = new Dictionary<string, LegacyTakeoffSpec>(StringComparer.Ordinal);
            var lines = new List<string>();
            foreach (var item in items)
            {
                var id = OptLong(item, "elementId");
                if (!id.HasValue) throw new ToolFailure("Each item requires elementId.");
                var element = doc.GetElement(MakeId(id.Value));
                if (element == null || !(element is FamilyInstance))
                    throw new ToolFailure("Element " + id.Value + " is not a family instance.");
                var length = OptNum(item, "takeoffLengthMm");
                var projection = OptNum(item, "projectionLengthMm");
                if (!length.HasValue || !projection.HasValue || length.Value <= 0 || projection.Value <= 0)
                    throw new ToolFailure("Each item requires positive takeoffLengthMm and projectionLengthMm.");
                var typeName = (Str(item, "typeName", null) ?? "").Trim();
                if (typeName.Length == 0)
                    typeName = "LegacyTakeoff_" + length.Value.ToString("F5", CultureInfo.InvariantCulture) + "_" + projection.Value.ToString("F5", CultureInfo.InvariantCulture);
                LegacyTakeoffSpec existing;
                if (specs.TryGetValue(typeName, out existing))
                {
                    if (Math.Abs(existing.LengthMm - length.Value) > 1e-6 || Math.Abs(existing.ProjectionMm - projection.Value) > 1e-6)
                        throw new ToolFailure("Type name \"" + typeName + "\" is assigned different takeoff dimensions.");
                }
                else
                {
                    specs[typeName] = new LegacyTakeoffSpec { TypeName = typeName, LengthMm = length.Value, ProjectionMm = projection.Value };
                }
                payloadItems.Add(new JObject
                {
                    ["elementId"] = id.Value,
                    ["takeoffLengthMm"] = length.Value,
                    ["projectionLengthMm"] = projection.Value,
                    ["typeName"] = typeName,
                });
                if (lines.Count < 15)
                    lines.Add("#" + id.Value + " -> " + typeName + " (" + length.Value.ToString("F4", CultureInfo.InvariantCulture) + " mm / " + projection.Value.ToString("F4", CultureInfo.InvariantCulture) + " mm)");
            }
            if (items.Count > 15) lines.Add("... and " + (items.Count - 15) + " more fittings");
            lines.Insert(0, "Create/use family \"" + targetFamilyName + "\" at " + familyFilePath + " with " + specs.Count + " fixed takeoff type(s)");
            lines.Insert(1, "Switch " + items.Count + " existing takeoff fitting(s) by ChangeTypeId, preserving trunk tap and branch connections");
            if (File.Exists(familyFilePath))
                lines.Add("WARNING: existing file will be overwritten when the fixed family is saved: " + familyFilePath);
            return Plan("Fix legacy takeoff fittings: " + items.Count, lines, new JObject
            {
                ["sourceFamilyName"] = sourceFamilyName,
                ["familyFilePath"] = familyFilePath,
                ["familyName"] = targetFamilyName,
                ["overwrite"] = overwrite,
                ["overwriteParameterValues"] = Bool(args, "overwriteParameterValues", false),
                ["items"] = payloadItems,
            });
        }

        private JObject ApplyFixLegacyTakeoffFittings(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var sourceFamilyName = (string)payload["sourceFamilyName"] ?? "";
            var familyFilePath = (string)payload["familyFilePath"];
            var targetFamilyName = (string)payload["familyName"] ?? Path.GetFileNameWithoutExtension(familyFilePath);
            var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
            var overwriteParameterValues = payload["overwriteParameterValues"] != null && (bool)payload["overwriteParameterValues"];
            var items = ((payload["items"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var specs = new Dictionary<string, LegacyTakeoffSpec>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                var name = (string)item["typeName"];
                LegacyTakeoffSpec existing;
                if (!specs.TryGetValue(name, out existing))
                {
                    specs[name] = new LegacyTakeoffSpec
                    {
                        TypeName = name,
                        LengthMm = (double)item["takeoffLengthMm"],
                        ProjectionMm = (double)item["projectionLengthMm"],
                    };
                }
            }
            var problems = new JArray();
            var warnings = new List<string>();
            var createdFile = false;
            var existingFamily = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                .FirstOrDefault(f => string.Equals(f.Name, targetFamilyName, StringComparison.OrdinalIgnoreCase));
            var haveAllTypes = false;
            if (existingFamily != null)
            {
                var existingNames = new HashSet<string>(existingFamily.GetFamilySymbolIds().Select(id => doc.GetElement(id)?.Name ?? ""), StringComparer.Ordinal);
                haveAllTypes = specs.Keys.All(existingNames.Contains);
            }
            if (existingFamily == null || !haveAllTypes)
            {
                if (existingFamily != null)
                    throw new ToolFailure("Family \"" + targetFamilyName + "\" already exists without all requested types.");
                var sourceFamily = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                    .FirstOrDefault(f => string.Equals(f.Name, sourceFamilyName, StringComparison.OrdinalIgnoreCase));
                if (sourceFamily == null)
                    throw new ToolFailure("Source family \"" + sourceFamilyName + "\" was not found.");
                var directory = Path.GetDirectoryName(familyFilePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                var fdoc = doc.EditFamily(sourceFamily);
                if (fdoc == null) throw new ToolFailure("Revit could not open family \"" + sourceFamilyName + "\" for editing.");
                try
                {
                    var fwarnings = new List<string>();
                    InTransaction(fdoc, "RevitIntelligentChat: build fixed takeoff family", () =>
                    {
                        var fm = fdoc.FamilyManager;
                        FamilyParameter fpLen = null, fpProj = null;
                        foreach (FamilyParameter fp in fm.Parameters)
                        {
                            var nm = fp.Definition != null ? fp.Definition.Name : "";
                            if (nm == "Takeoff Length") fpLen = fp;
                            else if (nm == "Takeoff Length Projection") fpProj = fp;
                        }
                        if (fpLen == null || fpProj == null)
                            throw new ToolFailure("Source family does not expose Takeoff Length / Takeoff Length Projection family parameters.");
                        if (!fpLen.CanAssignFormula || !fpProj.CanAssignFormula)
                            throw new ToolFailure("Takeoff Length parameters cannot be driven by formulas.");
                        FamilyParameter drvLen = null, drvProj = null;
                        foreach (FamilyParameter fp in fm.Parameters)
                        {
                            var nm = fp.Definition != null ? fp.Definition.Name : "";
                            if (nm == "RIC_LegacyLength") drvLen = fp;
                            else if (nm == "RIC_LegacyProjection") drvProj = fp;
                        }
#if REVIT2022_OR_LATER
                        if (drvLen == null) drvLen = fm.AddParameter("RIC_LegacyLength", GroupTypeId.Data, FamilySpecTypeId("Length"), false);
                        if (drvProj == null) drvProj = fm.AddParameter("RIC_LegacyProjection", GroupTypeId.Data, FamilySpecTypeId("Length"), false);
#else
                        if (drvLen == null) drvLen = fm.AddParameter("RIC_LegacyLength", BuiltInParameterGroup.PG_DATA, FamilyParameterType("Length"), false);
                        if (drvProj == null) drvProj = fm.AddParameter("RIC_LegacyProjection", BuiltInParameterGroup.PG_DATA, FamilyParameterType("Length"), false);
#endif
                        if (drvLen == null || drvProj == null)
                            throw new ToolFailure("Revit did not create the RIC_LegacyLength / RIC_LegacyProjection family parameters.");
                        if (!string.Equals((fpLen.Formula ?? "").Trim(), "RIC_LegacyLength", StringComparison.Ordinal))
                            fm.SetFormula(fpLen, "RIC_LegacyLength");
                        if (!string.Equals((fpProj.Formula ?? "").Trim(), "RIC_LegacyProjection", StringComparison.Ordinal))
                            fm.SetFormula(fpProj, "RIC_LegacyProjection");
                        foreach (var spec in specs.Values)
                        {
                            var nt = fm.NewType(spec.TypeName);
                            fm.CurrentType = nt;
                            fm.Set(drvLen, spec.LengthMm / 304.8);
                            fm.Set(drvProj, spec.ProjectionMm / 304.8);
                        }
                        fdoc.Regenerate();
                        return 0;
                    }, out fwarnings);
                    foreach (var w in fwarnings.Take(20)) if (warnings.Count < 50 && !warnings.Contains(w)) warnings.Add(w);
                    fdoc.SaveAs(familyFilePath, new SaveAsOptions { OverwriteExistingFile = overwrite });
                    createdFile = true;
                    fdoc.Close(false);
                }
                finally
                {
                    try { if (fdoc != null && fdoc.IsValidObject) fdoc.Close(false); } catch (Exception) { }
                }
                var lwarnings = new List<string>();
                Family loaded = null;
                InTransaction(doc, "RevitIntelligentChat: load fixed takeoff family", () =>
                {
                    doc.LoadFamily(familyFilePath, new PermissiveFamilyLoadOptions(overwriteParameterValues), out loaded);
                    return 0;
                }, out lwarnings);
                foreach (var w in lwarnings.Take(20)) if (warnings.Count < 50 && !warnings.Contains(w)) warnings.Add(w);
                existingFamily = loaded ?? new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                    .FirstOrDefault(f => string.Equals(f.Name, targetFamilyName, StringComparison.OrdinalIgnoreCase));
                if (existingFamily == null)
                    throw new ToolFailure("Revit did not load family \"" + targetFamilyName + "\" from " + familyFilePath + ".");
            }

            var symbolByName = new Dictionary<string, FamilySymbol>(StringComparer.Ordinal);
            foreach (var sid in existingFamily.GetFamilySymbolIds())
            {
                var sym = doc.GetElement(sid) as FamilySymbol;
                if (sym != null) symbolByName[sym.Name ?? ""] = sym;
            }
            foreach (var name in specs.Keys)
                if (!symbolByName.ContainsKey(name))
                    throw new ToolFailure("Loaded family \"" + targetFamilyName + "\" has no type \"" + name + "\".");

            var changed = new JArray();
            var cwarnings = new List<string>();
            var changedEnts = new List<Tuple<long, long, LegacyTakeoffSpec, FamilySymbol>>();
            InTransaction(doc, "RevitIntelligentChat: switch legacy takeoff fittings", () =>
            {
                foreach (var item in items)
                {
                    var id = (long)item["elementId"];
                    var fi = doc.GetElement(MakeId(id)) as FamilyInstance;
                    if (fi == null)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = "family instance not found" });
                        continue;
                    }
                    var spec = specs[(string)item["typeName"]];
                    var sym = symbolByName[spec.TypeName];
                    var oldTypeId = IdValue(fi.GetTypeId());
                    if (oldTypeId != IdValue(sym.Id))
                        fi.ChangeTypeId(sym.Id);
                    changedEnts.Add(Tuple.Create(id, oldTypeId, spec, sym));
                }
                doc.Regenerate();
                foreach (var entry in changedEnts)
                {
                    var id = entry.Item1;
                    var spec = entry.Item3;
                    var sym = entry.Item4;
                    var fi = doc.GetElement(MakeId(id)) as FamilyInstance;
                    var len = fi != null ? fi.get_Parameter(BuiltInParameter.RBS_FAMILY_CONTENT_TAKEOFF_LENGTH) : null;
                    var proj = fi != null ? fi.get_Parameter(BuiltInParameter.RBS_FAMILY_CONTENT_TAKEOFF_PROJLENGTH) : null;
                    changed.Add(new JObject
                    {
                        ["elementId"] = id,
                        ["oldTypeId"] = entry.Item2,
                        ["typeId"] = IdValue(sym.Id),
                        ["typeName"] = spec.TypeName,
                        ["takeoffLength"] = len != null ? len.AsDouble() : 0,
                        ["projectionLength"] = proj != null ? proj.AsDouble() : 0,
                        ["expectedLength"] = spec.LengthMm / 304.8,
                        ["expectedProjection"] = spec.ProjectionMm / 304.8,
                    });
                }
                return 0;
            }, out cwarnings);
            foreach (var w in cwarnings.Take(20)) if (warnings.Count < 50 && !warnings.Contains(w)) warnings.Add(w);
            var result = new JObject
            {
                ["applied"] = changed.Count > 0,
                ["familyName"] = existingFamily.Name,
                ["familyId"] = IdValue(existingFamily.Id),
                ["familyFilePath"] = familyFilePath,
                ["createdFamilyFile"] = createdFile,
                ["typeNames"] = new JArray(specs.Keys),
                ["changed"] = changed,
            };
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, warnings);
            return result;
        }
    }
}

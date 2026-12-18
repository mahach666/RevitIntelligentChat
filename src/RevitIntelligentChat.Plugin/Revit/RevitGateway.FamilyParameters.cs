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
        private static bool IsConnectorProxyParameter(Parameter parameter, out bool isLength)
        {
            isLength = true;
            if (parameter == null) return false;
            var definition = parameter.Definition as InternalDefinition;
            if (definition != null)
            {
                switch (definition.BuiltInParameter)
                {
                    case BuiltInParameter.CONNECTOR_RADIUS:
                    case BuiltInParameter.CONNECTOR_WIDTH:
                    case BuiltInParameter.CONNECTOR_HEIGHT:
                    case BuiltInParameter.CONNECTOR_DIAMETER:
                        isLength = true;
                        return true;
                    case BuiltInParameter.CONNECTOR_ANGLE:
                        isLength = false;
                        return true;
                }
            }
            var name = parameter.Definition != null ? parameter.Definition.Name ?? "" : "";
            if (string.Equals(name, "Radius", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Width", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Height", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Diameter", StringComparison.OrdinalIgnoreCase))
            {
                isLength = true;
                return true;
            }
            if (string.Equals(name, "Angle", StringComparison.OrdinalIgnoreCase))
            {
                isLength = false;
                return true;
            }
            return false;
        }

        private RevitWritePlan PrepareExposeFamilyParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var names = Strings(args, "familyNames").Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).ToList();
            var parameterNames = Strings(args, "parameterNames").Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).ToList();
            var prefix = Str(args, "proxyPrefix", "RIC_") ?? "RIC_";
            if (prefix.Length == 0)
                throw new ToolFailure("proxyPrefix must not be empty.");
            var families = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                .Where(f => f.IsEditable && !f.IsInPlace)
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (names.Count > 0)
            {
                var map = new Dictionary<string, Family>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in families)
                {
                    if (!string.IsNullOrEmpty(f.Name) && !map.ContainsKey(f.Name)) map[f.Name] = f;
                }
                var selected = new List<Family>();
                var missing = new List<string>();
                foreach (var name in names)
                {
                    Family f;
                    if (map.TryGetValue(name, out f)) selected.Add(f);
                    else missing.Add(name);
                }
                if (missing.Count > 0)
                    throw new ToolFailure("Families not found or not editable: " + string.Join(", ", missing.Take(10)));
                families = selected;
            }
            if (families.Count == 0)
                throw new ToolFailure("No editable loaded families to process.");
            var lines = new List<string>
            {
                "For connector elements (Radius/Width/Height/Diameter/Angle), add editable instance proxy parameter " + prefix + "<name>, copy per-type defaults and bind the original parameter with a formula.",
                "Reload modified families into the project so the proxies can be written with set_parameters; reloading overwrites existing project type parameter values from the edited family (overwriteParameterValues=true).",
            };
            foreach (var f in families.Take(20))
                lines.Add(f.Name + (parameterNames.Count > 0 ? " (" + string.Join(", ", parameterNames.Take(6)) + ")" : ""));
            if (families.Count > 20) lines.Add("... and " + (families.Count - 20) + " more families");
            return Plan("Expose read-only connector parameters: " + families.Count + " family(ies)", lines, new JObject
            {
                ["familyNames"] = new JArray(families.Select(f => (object)f.Name).ToArray()),
                ["parameterNames"] = new JArray(parameterNames.Cast<object>().ToArray()),
                ["proxyPrefix"] = prefix,
            });
        }

        private JObject ApplyExposeFamilyParameters(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var familyNames = ((JArray)payload["familyNames"]).Select(t => (string)t).ToList();
            var parameterFilter = new HashSet<string>(((JArray)payload["parameterNames"]).Select(t => (string)t), StringComparer.OrdinalIgnoreCase);
            var prefix = (string)payload["proxyPrefix"] ?? "RIC_";
            var mapping = new JObject();
            var problems = new JArray();
            var warnings = new List<string>();
            int patchedFamilies = 0, existingFamilies = 0, patchedParameters = 0, existingParameters = 0;
            foreach (var familyName in familyNames)
            {
                Document fdoc = null;
                try
                {
                    var family = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                        .FirstOrDefault(f => string.Equals(f.Name, familyName, StringComparison.OrdinalIgnoreCase));
                    if (family == null)
                    {
                        problems.Add(new JObject { ["family"] = familyName, ["reason"] = "family is no longer loaded" });
                        continue;
                    }
                    fdoc = doc.EditFamily(family);
                    if (fdoc == null)
                    {
                        problems.Add(new JObject { ["family"] = familyName, ["reason"] = "Revit could not open the family for editing" });
                        continue;
                    }
                    var fm = fdoc.FamilyManager;
                    var connectors = new FilteredElementCollector(fdoc).OfClass(typeof(ConnectorElement)).Cast<ConnectorElement>().ToList();
                    if (connectors.Count == 0)
                    {
                        SolveAdd(problems, familyName, "family has no connector elements");
                        fdoc.Close(false); fdoc = null;
                        continue;
                    }
                    var identified = new List<Tuple<FamilyParameter, string, bool>>();
                    var seen = new HashSet<long>();
                    foreach (var connector in connectors)
                    {
                        foreach (Parameter p in connector.Parameters)
                        {
                            bool isLength;
                            if (!IsConnectorProxyParameter(p, out isLength)) continue;
                            FamilyParameter fp = null;
                            try { fp = fm.GetAssociatedFamilyParameter(p); } catch (Exception) { }
                            if (fp == null) continue;
                            if (!seen.Add(IdValue(fp.Id))) continue;
                            var name = fp.Definition != null ? fp.Definition.Name ?? "" : "";
                            if (name.Length == 0 || name.Length > 90) continue;
                            if (parameterFilter.Count > 0 && !parameterFilter.Contains(name)) continue;
                            if (!fp.IsInstance || fp.StorageType != StorageType.Double || !fp.CanAssignFormula) continue;
                            identified.Add(Tuple.Create(fp, name, isLength));
                        }
                    }
                    if (identified.Count == 0)
                    {
                        problems.Add(new JObject { ["family"] = familyName, ["reason"] = "no eligible connector-driven family parameters found" });
                        fdoc.Close(false); fdoc = null;
                        continue;
                    }
                    var famMap = new JObject();
                    var patchErrors = new List<string>();
                    var changed = false;
                    int localPatched = 0, localExisting = 0;
                    InTransaction(fdoc, "RevitIntelligentChat: expose family parameters", () =>
                    {
                        var previousType = fm.CurrentType;
                        try
                        {
                        var existingByName = new Dictionary<string, FamilyParameter>(StringComparer.OrdinalIgnoreCase);
                        foreach (FamilyParameter fp in fm.Parameters)
                        {
                            var n = fp.Definition != null ? fp.Definition.Name ?? "" : "";
                            if (n.Length > 0 && !existingByName.ContainsKey(n)) existingByName[n] = fp;
                        }
                        foreach (var entry in identified)
                        {
                            var fp = entry.Item1;
                            var name = entry.Item2;
                            var proxyName = prefix + name;
                            FamilyParameter proxy;
                            existingByName.TryGetValue(proxyName, out proxy);
                            var currentFormula = fp.Formula ?? "";
                            if (!string.IsNullOrEmpty(currentFormula))
                            {
                                if (string.Equals(currentFormula.Trim(), proxyName, StringComparison.Ordinal) && proxy != null && proxy.IsInstance && proxy.StorageType == StorageType.Double)
                                {
                                    famMap[name] = proxyName;
                                    localExisting++;
                                    continue;
                                }
                                patchErrors.Add(name + ": parameter is already driven by formula \"" + currentFormula + "\"");
                                continue;
                            }
                            if (!fp.IsInstance || fp.StorageType != StorageType.Double || !fp.CanAssignFormula)
                            {
                                patchErrors.Add(name + ": parameter is not a formula-assignable instance number");
                                continue;
                            }
                            if (proxy == null)
                            {
#if REVIT2022_OR_LATER
                                proxy = fm.AddParameter(proxyName, GroupTypeId.Data, FamilySpecTypeId(entry.Item3 ? "Length" : "Angle"), true);
#else
                                proxy = fm.AddParameter(proxyName, BuiltInParameterGroup.PG_DATA, FamilyParameterType(entry.Item3 ? "Length" : "Angle"), true);
#endif
                                if (proxy == null)
                                {
                                    patchErrors.Add(name + ": Revit did not create " + proxyName);
                                    continue;
                                }
                                existingByName[proxyName] = proxy;
                            }
                            if (!proxy.IsInstance || proxy.StorageType != StorageType.Double)
                            {
                                patchErrors.Add(name + ": existing parameter " + proxyName + " is not an instance number");
                                continue;
                            }
                            // Copy the current default value for every family type before converting the original parameter to a formula.
                            foreach (FamilyType ft in fm.Types)
                            {
                                try
                                {
                                    fm.CurrentType = ft;
                                    var value = ft.AsDouble(fp);
                                    if (value.HasValue) fm.Set(proxy, value.Value);
                                }
                                catch (Exception ex)
                                {
                                    patchErrors.Add(name + ": default copy failed for type " + (ft.Name ?? "") + ": " + ex.Message);
                                }
                            }
                            fm.SetFormula(fp, proxyName);
                            if (!string.Equals(fp.Formula ?? "", proxyName, StringComparison.Ordinal))
                            {
                                patchErrors.Add(name + ": formula was not applied (got \"" + (fp.Formula ?? "") + "\")");
                                continue;
                            }
                            famMap[name] = proxyName;
                            localPatched++;
                            changed = true;
                        }
                        fdoc.Regenerate();
                        if (patchErrors.Count > 0)
                            throw new ToolFailure(string.Join("; ", patchErrors.Take(5)));
                        return 0;
                        }
                        finally
                        {
                            if (previousType != null)
                            {
                                try { fm.CurrentType = previousType; } catch (Exception) { }
                            }
                        }
                    }, out var patchWarnings);
                    foreach (var w in patchWarnings) if (warnings.Count < 20 && !warnings.Contains(w)) warnings.Add(w);
                    if (changed)
                    {
                        // FamilyDocument.LoadFamily loads into the project document; the destination document must not have an open transaction.
                        var loaded = fdoc.LoadFamily(doc, new PermissiveFamilyLoadOptions(true));
                        if (loaded == null)
                        {
                            var existing = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                                .FirstOrDefault(f => string.Equals(f.Name, familyName, StringComparison.OrdinalIgnoreCase));
                            if (existing == null) throw new ToolFailure("Revit did not reload family \"" + familyName + "\".");
                        }
                        patchedParameters += localPatched;
                        patchedFamilies++;
                    }
                    else
                    {
                        existingParameters += localExisting;
                        existingFamilies++;
                    }
                    try
                    {
                        fdoc.Close(false);
                        fdoc = null;
                    }
                    catch (Exception ex)
                    {
                        if (warnings.Count < 20) warnings.Add("Could not close family \"" + familyName + "\": " + ex.Message);
                    }
                    if (famMap.Count > 0)
                        mapping[familyName] = famMap;
                }
                catch (Exception ex)
                {
                    problems.Add(new JObject { ["family"] = familyName, ["reason"] = ex.Message });
                }
                finally
                {
                    try { if (fdoc != null) fdoc.Close(false); } catch (Exception) { }
                }
            }
            var result = new JObject
            {
                ["applied"] = patchedFamilies > 0,
                ["patchedFamilies"] = patchedFamilies,
                ["existingFamilies"] = existingFamilies,
                ["patchedParameters"] = patchedParameters,
                ["existingParameters"] = existingParameters,
                ["proxyPrefix"] = prefix,
                ["mapping"] = mapping,
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
            AddWarnings(result, warnings);
            return result;
        }

        private static void SolveAdd(JArray problems, string familyName, string reason)
        {
            problems.Add(new JObject { ["family"] = familyName, ["reason"] = reason });
        }
    }
}

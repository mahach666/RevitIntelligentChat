using System;
using System.Collections.Generic;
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
        // ---- create_title_block ----

        private static readonly Dictionary<string, string> TitleBlockTemplates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "A0", @"Titleblocks\A0 metric.rft" },
            { "A1", @"Titleblocks\A1 metric.rft" },
            { "A2", @"Titleblocks\A2 metric.rft" },
            { "A3", @"Titleblocks\A3 metric.rft" },
            { "A4", @"Titleblocks\A4 metric.rft" },
            { "NewSize", @"Titleblocks\New Size metric.rft" },
        };

        private RevitWritePlan PrepareCreateTitleBlock(UIApplication app, JObject args)
        {
            RequireDoc(app);
            var name = RequiredStr(args, "name");
            var path = Path.GetFullPath(RequiredStr(args, "path"));
            if (!path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("The title block family path must end with .rfa.");
            var overwrite = Bool(args, "overwrite", false);
            if (File.Exists(path) && !overwrite)
                throw new ToolFailure("The file already exists: " + path + ". Specify overwrite=true to replace it, or choose a different path.");
            var sizeText = Str(args, "size", "A1") ?? "A1";
            var canonicalSize = TitleBlockTemplates.Keys.FirstOrDefault(k => string.Equals(k, sizeText.Trim(), StringComparison.OrdinalIgnoreCase));
            if (canonicalSize == null)
                throw new ToolFailure("size must be A0, A1, A2, A3, A4, or NewSize.");
            var explicitTemplate = Str(args, "template");
            string template;
            if (!string.IsNullOrWhiteSpace(explicitTemplate))
            {
                template = ResolveFamilyTemplatePath(app, explicitTemplate);
            }
            else
            {
                var relative = TitleBlockTemplates[canonicalSize];
                template = ResolveFamilyTemplateFromMap(app, relative)
                    ?? ResolveTemplateFile(FamilyTemplatesRoot(app), Path.GetFileName(relative), ".rft");
                if (template == null)
                    throw new ToolFailure("Title block template \"" + relative + "\" was not found in " + FamilyTemplatesRoot(app) + ".");
            }
            var typeName = Str(args, "typeName");
            if (string.IsNullOrWhiteSpace(typeName)) typeName = name;
            var load = Bool(args, "load", true);
            var lines = new List<string>
            {
                "Create title block family «" + name + "» from template: " + template,
                "Type name: " + typeName + " (size " + canonicalSize + ")",
                "Save to: " + path + (overwrite ? " (overwriting the existing file)" : ""),
                load ? "Load into the active project: yes" : "Load into the active project: no",
            };
            return Plan("Create title block family «" + name + "»", lines, new JObject
            {
                ["name"] = name,
                ["path"] = path,
                ["template"] = template,
                ["typeName"] = typeName,
                ["size"] = canonicalSize,
                ["overwrite"] = overwrite,
                ["load"] = load,
            });
        }

        private JObject ApplyCreateTitleBlock(UIApplication app, JObject payload)
        {
            var projectDoc = RequireDoc(app);
            var path = (string)payload["path"];
            var template = (string)payload["template"];
            var name = (string)payload["name"];
            var typeName = (string)payload["typeName"];
            var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
            var load = payload["load"] == null || (bool)payload["load"];
            Document familyDoc = null;
            List<string> warnings = new List<string>();
            try
            {
                familyDoc = app.Application.NewFamilyDocument(template);
                if (familyDoc == null) throw new ToolFailure("Revit could not create a family document from title block template " + template + ".");
                InTransaction(familyDoc, "RevitIntelligentChat: configure title block type", () =>
                {
                    var manager = familyDoc.FamilyManager;
                    if (manager.CurrentType == null)
                    {
                        if (!string.IsNullOrWhiteSpace(typeName)) manager.NewType(typeName);
                    }
                    else if (!string.IsNullOrWhiteSpace(typeName) && !string.Equals(manager.CurrentType.Name, typeName, StringComparison.Ordinal))
                    {
                        try { manager.RenameCurrentType(typeName); }
                        catch (Exception ex)
                        {
                            warnings.Add("Could not rename the title block type to \"" + typeName + "\": " + ex.Message);
                        }
                    }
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
                    ["template"] = template,
                    ["size"] = payload["size"],
                    ["loaded"] = false,
                };
                if (load)
                {
                    Family family = null;
                    var loadWarnings = new List<string>();
                    InTransaction(projectDoc, "RevitIntelligentChat: load title block family", () =>
                    {
                        projectDoc.LoadFamily(path, out family);
                        return 0;
                    }, out loadWarnings);
                    warnings.AddRange(loadWarnings);
                    if (family == null)
                    {
                        family = new FilteredElementCollector(projectDoc).OfClass(typeof(Family)).Cast<Family>()
                            .FirstOrDefault(f => string.Equals(f.Name ?? "", name, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(f.Name ?? "", Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase));
                    }
                    if (family == null) throw new ToolFailure("The title block family was saved to " + path + " but Revit did not load it into the active project.");
                    var types = new JArray();
                    long chosenTypeId = 0;
                    foreach (var id in family.GetFamilySymbolIds())
                    {
                        var symbol = projectDoc.GetElement(id) as FamilySymbol;
                        if (symbol == null) continue;
                        types.Add(new JObject { ["id"] = IdValue(symbol.Id), ["name"] = symbol.Name ?? "" });
                        if (chosenTypeId == 0 && string.Equals(symbol.Name ?? "", typeName, StringComparison.OrdinalIgnoreCase))
                            chosenTypeId = IdValue(symbol.Id);
                    }
                    if (chosenTypeId == 0 && types.Count > 0) chosenTypeId = (long)types[0]["id"];
                    result["loaded"] = true;
                    result["familyId"] = IdValue(family.Id);
                    result["familyName"] = family.Name ?? "";
                    result["types"] = types;
                    result["typeId"] = chosenTypeId;
                }
                if (warnings.Count > 50) result["warningsTruncated"] = warnings.Count - 50;
                AddWarnings(result, warnings.Take(50).ToList());
                return result;
            }
            catch (Exception ex)
            {
                if (familyDoc != null)
                {
                    try { familyDoc.Close(false); } catch (Exception) { }
                }
                if (ex is ToolFailure) throw;
                throw new ToolFailure("Revit could not create title block family " + name + ": " + ex.Message);
            }
        }
    }
}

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
        private static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "export";
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
            return cleaned.Length == 0 ? "export" : cleaned;
        }

        // ---- open / save / close / sync ----

        private RevitWritePlan PrepareOpenDocument(UIApplication app, JObject args)
        {
            var path = RequiredStr(args, "path");
            if (!File.Exists(path))
                throw new ToolFailure("File not found: " + path);
            var lines = new List<string>
            {
                "Open model: " + path,
                "If the file was saved in an older version of Revit, Revit may prompt to upgrade it — the upgrade is irreversible for the file once saved. Make sure this is intentional.",
            };
            return Plan("Open document \"" + Path.GetFileName(path) + "\"", lines, new JObject { ["path"] = path });
        }

        private JObject ApplyOpenDocument(UIApplication app, JObject payload)
        {
            var path = (string)payload["path"];
            Document doc;
            try
            {
                doc = app.Application.OpenDocumentFile(path);
            }
            catch (Exception ex)
            {
                throw new ToolFailure("Revit could not open " + path + ": " + ex.Message);
            }
            if (doc == null)
                throw new ToolFailure("Revit did not open document " + path + ".");
            return new JObject
            {
                ["opened"] = true,
                ["title"] = doc.Title ?? "",
                ["path"] = doc.PathName ?? path,
                ["isFamilyDocument"] = doc.IsFamilyDocument,
            };
        }

        private RevitWritePlan PrepareSaveDocument(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (string.IsNullOrWhiteSpace(doc.PathName))
                throw new ToolFailure("The document has not been saved to a file yet: use save_document_as with a path.");
            if (!doc.IsModified && File.Exists(doc.PathName))
                return Plan("Save document", new[] { "The document has no unsaved changes." }, new JObject(), "The model has no unsaved changes.");
            var lines = new List<string>
            {
                "Save document: " + doc.PathName,
                "Saving will write all model changes to the file. This action cannot be undone in Revit (Ctrl+Z will not restore the file).",
            };
            return Plan("Save document \"" + (doc.Title ?? "") + "\"", lines, new JObject { ["path"] = doc.PathName });
        }

        private JObject ApplySaveDocument(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            doc.Save(new SaveOptions());
            var path = doc.PathName ?? (string)payload["path"];
            var info = new FileInfo(path);
            return new JObject
            {
                ["saved"] = true,
                ["path"] = path,
                ["sizeBytes"] = info.Exists ? info.Length : 0,
                ["modifiedUtc"] = info.Exists ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture) : "",
            };
        }

        private RevitWritePlan PrepareSaveDocumentAs(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var path = RequiredStr(args, "path");
            var overwrite = Bool(args, "overwrite", false);
            if (File.Exists(path) && !overwrite)
                throw new ToolFailure("The file already exists: " + path + ". Specify overwrite=true to overwrite it, or choose a different path.");
            var lines = new List<string>
            {
                "Save document \"" + (doc.Title ?? "") + "\" as: " + path + (overwrite ? " (overwriting the existing file)" : ""),
                "After Save As, the document will be associated with the new file. This action cannot be undone.",
            };
            return Plan("Save as \"" + Path.GetFileName(path) + "\"", lines, new JObject { ["path"] = path, ["overwrite"] = overwrite });
        }

        private JObject ApplySaveDocumentAs(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var path = (string)payload["path"];
            var overwrite = payload["overwrite"] != null && (bool)payload["overwrite"];
            var options = new SaveAsOptions { OverwriteExistingFile = overwrite };
            doc.SaveAs(path, options);
            var info = new FileInfo(path);
            return new JObject
            {
                ["saved"] = true,
                ["path"] = path,
                ["sizeBytes"] = info.Exists ? info.Length : 0,
                ["modifiedUtc"] = info.Exists ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture) : "",
            };
        }

        private static Document FindDocument(UIApplication app, string text)
        {
            var active = app.ActiveUIDocument?.Document;
            if (string.IsNullOrWhiteSpace(text))
                return active;
            var matches = new List<Document>();
            foreach (Document d in app.Application.Documents)
            {
                var title = d.Title ?? "";
                var path = d.PathName ?? "";
                if (title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                    matches.Add(d);
            }
            if (matches.Count == 0)
                throw new ToolFailure("Document \"" + text + "\" was not found among the open documents. list_documents shows the open documents.");
            if (matches.Count > 1)
                throw new ToolFailure("Document \"" + text + "\" is ambiguous: " + string.Join(", ", matches.Take(5).Select(d => d.Title)));
            return matches[0];
        }

        private RevitWritePlan PrepareCloseDocument(UIApplication app, JObject args)
        {
            var doc = FindDocument(app, Str(args, "document"));
            if (doc == null) throw new ToolFailure("No document is open.");
            var saveChanges = Bool(args, "saveChanges", false);
            if (saveChanges && string.IsNullOrWhiteSpace(doc.PathName))
                throw new ToolFailure("The document has not been saved to a file: it cannot be closed with saving. Save it with save_document_as or close it without saving.");
            var lines = new List<string>
            {
                "Close document: \"" + (doc.Title ?? "") + "\"" + (string.IsNullOrEmpty(doc.PathName) ? "" : " (" + doc.PathName + ")"),
                saveChanges ? "Changes will be saved before closing." : (doc.IsModified ? "WARNING: unsaved changes will be lost." : "There are no unsaved changes; the document will be closed without saving."),
            };
            return Plan("Close document \"" + (doc.Title ?? "") + "\"", lines, new JObject { ["document"] = Str(args, "document") ?? "", ["saveChanges"] = saveChanges });
        }

        private JObject ApplyCloseDocument(UIApplication app, JObject payload)
        {
            var doc = FindDocument(app, (string)payload["document"]);
            if (doc == null) throw new ToolFailure("Document not found.");
            var title = doc.Title ?? "";
            var saveChanges = payload["saveChanges"] != null && (bool)payload["saveChanges"];
            if (saveChanges && doc.IsModified)
                doc.Save(new SaveOptions());
            doc.Close(false);
            return new JObject { ["closed"] = true, ["title"] = title };
        }

        private RevitWritePlan PrepareSyncWithCentral(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (!doc.IsWorkshared)
                throw new ToolFailure("The document is not a workshared model: synchronization with the central file is unavailable.");
            var lines = new List<string>
            {
                "Synchronize the workshared model \"" + (doc.Title ?? "") + "\" with the central file.",
                "Synchronization will send your changes to the central file and retrieve changes from other users; if there are conflicts, Revit may ask you to resolve them. This action cannot be undone.",
            };
            var comment = Str(args, "comment");
            if (!string.IsNullOrEmpty(comment)) lines.Add("Comment: " + comment);
            return Plan("Synchronize the model with the central file", lines, new JObject { ["comment"] = comment ?? "" });
        }

        private JObject ApplySyncWithCentral(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var options = new SynchronizeWithCentralOptions();
            var comment = (string)payload["comment"];
            if (!string.IsNullOrEmpty(comment))
                options.Comment = comment;
            doc.SynchronizeWithCentral(new TransactWithCentralOptions(), options);
            return new JObject { ["synchronized"] = true, ["title"] = doc.Title ?? "" };
        }

        private RevitReadResult ListExportSetups(UIApplication app)
        {
            var doc = RequireDoc(app);
            return RevitReadResult.FromJson(new JObject
            {
                ["dwg"] = new JArray(DWGExportOptions.GetPredefinedSetupNames(doc)),
                ["dxf"] = new JArray(DXFExportOptions.GetPredefinedSetupNames(doc)),
                ["dgn"] = new JArray(DGNExportOptions.GetPredefinedSetupNames(doc)),
            });
        }

        // ---- export_document ----

        private RevitWritePlan PrepareExportDocument(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var format = RequiredStr(args, "format").ToLowerInvariant();
            if (!new[] { "pdf", "dwg", "dxf", "dgn", "dwf", "dwfx", "sat", "fbx", "nwc", "stl", "obj", "step", "ifc", "gbxml", "image" }.Contains(format))
                throw new ToolFailure("Unsupported export format: " + format);
            var folder = RequiredStr(args, "folder");
            var fileName = SafeFileName(Str(args, "fileName") ?? Path.GetFileNameWithoutExtension(doc.PathName ?? "") ?? doc.Title ?? "export");
            var setup = Str(args, "exportSetup");
            if (!string.IsNullOrWhiteSpace(setup) && format != "dwg" && format != "dxf" && format != "dgn")
                throw new ToolFailure("exportSetup is supported for DWG, DXF and DGN only.");
            var targets = new List<long>();
            targets.AddRange(Ids(args, "viewIds"));
            targets.AddRange(Ids(args, "sheetIds"));
            var viewBased = new[] { "pdf", "dwg", "dxf", "dgn", "dwf", "dwfx", "sat", "fbx", "stl", "obj", "step", "image" }.Contains(format);
            if (viewBased && targets.Count == 0)
            {
                if (doc.ActiveView == null) throw new ToolFailure("There is no active view to export.");
                targets.Add(IdValue(doc.ActiveView.Id));
            }
            targets = targets.Distinct().ToList();
            if ((format == "ifc" || format == "gbxml") && targets.Count > 0)
                throw new ToolFailure("This format does not accept viewIds or sheetIds.");
            if ((format == "stl" || format == "obj" || format == "step") && targets.Count != 1)
                throw new ToolFailure(format.ToUpperInvariant() + " export requires exactly one 3D view.");
            if (format == "nwc" && targets.Count > 1)
                throw new ToolFailure("NWC accepts at most one 3D view.");
            if ((format == "sat" || format == "fbx" || format == "nwc" || format == "stl" || format == "obj" || format == "step") && targets.Any(id => !(doc.GetElement(MakeId(id)) is View3D)))
                throw new ToolFailure(format.ToUpperInvariant() + " requires 3D views.");
            if (format == "nwc" && !OptionalFunctionalityUtils.IsNavisworksExporterAvailable())
                throw new ToolFailure("The Navisworks exporter is not installed for this Revit version.");
            foreach (var id in targets)
            {
                if (!(doc.GetElement(MakeId(id)) is View))
                    throw new ToolFailure("Element " + id + " is not a view or sheet that can be exported.");
            }
            if (format == "image" && targets.Count != 1)
                throw new ToolFailure("To export an image, specify exactly one view or sheet (viewIds/sheetIds).");
#if !REVIT2021_OR_LATER
            if (format == "stl") throw new ToolFailure("STL export requires Revit 2021.1 or later.");
#endif
#if !REVIT2023_OR_LATER
            if (format == "obj") throw new ToolFailure("OBJ export requires Revit 2023 or later.");
#endif
#if !REVIT2025_OR_LATER
            if (format == "step") throw new ToolFailure("STEP export requires Revit 2025 or later.");
#endif
#if !REVIT2022_OR_LATER
            if (format == "pdf")
                throw new ToolFailure("PDF export via the Revit API is available starting with Revit 2022. In this version, use DWG/DXF export or printing.");
#endif
            var pixelSize = Math.Max(400, Math.Min(4000, Int(args, "pixelSize", 1600)));
            var lines = new List<string>
            {
                "Export " + format.ToUpperInvariant() + " to folder: " + folder,
                "Base file name: " + fileName,
            };
            if (!string.IsNullOrWhiteSpace(setup)) lines.Add("Export setup: " + setup);
            if (targets.Count > 0)
            {
                lines.Add("Views/sheets: " + targets.Count);
                lines.AddRange(targets.Take(5).Select(id => "  " + DescribeElement(doc, doc.GetElement(MakeId(id)))));
            }
            else
                lines.Add("The entire model will be exported.");
            return Plan("Export " + format.ToUpperInvariant() + ": " + fileName, lines, new JObject
            {
                ["format"] = format,
                ["folder"] = folder,
                ["fileName"] = fileName,
                ["targets"] = ToJArray(targets),
                ["pixelSize"] = pixelSize,
                ["exportSetup"] = setup,
            });
        }

        private static HashSet<string> SnapshotFolder(string folder)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!Directory.Exists(folder))
                    return set;
                foreach (var file in Directory.GetFiles(folder))
                    set.Add(file);
            }
            catch (Exception)
            {
            }
            return set;
        }

        private JObject ApplyExportDocument(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var format = (string)payload["format"];
            var folder = (string)payload["folder"];
            var fileName = (string)payload["fileName"];
            var targets = Ids(payload, "targets");
            Directory.CreateDirectory(folder);
            var before = SnapshotFolder(folder);
            var timestamps = before.ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f), StringComparer.OrdinalIgnoreCase);
            var succeeded = true;
            var targetIds = targets.Select(MakeId).ToList();
            var setup = (string)payload["exportSetup"];
            if (format == "pdf")
            {
#if REVIT2022_OR_LATER
                var options = new PDFExportOptions { FileName = fileName, Combine = true, StopOnError = false };
                succeeded = doc.Export(folder, targetIds, options);
#endif
            }
            else if (format == "dwg")
            {
                var options = string.IsNullOrWhiteSpace(setup) ? new DWGExportOptions() : DWGExportOptions.GetPredefinedOptions(doc, setup);
                if (targetIds.Count > 0)
                    succeeded = doc.Export(folder, fileName, targetIds, options);
            }
            else if (format == "dxf")
            {
                var options = string.IsNullOrWhiteSpace(setup) ? new DXFExportOptions() : DXFExportOptions.GetPredefinedOptions(doc, setup);
                if (targetIds.Count > 0)
                    succeeded = doc.Export(folder, fileName, targetIds, options);
            }
            else if (format == "dgn")
                succeeded = doc.Export(folder, fileName, targetIds, string.IsNullOrWhiteSpace(setup) ? new DGNExportOptions() : DGNExportOptions.GetPredefinedOptions(doc, setup));
            else if (format == "sat")
                succeeded = doc.Export(folder, fileName, targetIds, new SATExportOptions());
            else if (format == "dwf" || format == "dwfx" || format == "fbx")
            {
                var views = new ViewSet();
                foreach (var id in targetIds) views.Insert((View)doc.GetElement(id));
                if (format == "dwf" || format == "dwfx")
                {
                    List<string> warnings;
                    succeeded = InTransaction(doc, "RevitIntelligentChat: DWF export", () => format == "dwf"
                        ? doc.Export(folder, fileName, views, new DWFExportOptions())
                        : doc.Export(folder, fileName, views, new DWFXExportOptions()), out warnings);
                }
                else succeeded = doc.Export(folder, fileName, views, new FBXExportOptions());
            }
            else if (format == "nwc")
            {
                var options = new NavisworksExportOptions();
                if (targetIds.Count == 1) { options.ExportScope = NavisworksExportScope.View; options.ViewId = targetIds[0]; }
                doc.Export(folder, fileName, options);
            }
            else if (format == "stl")
            {
#if REVIT2021_OR_LATER
                succeeded = doc.Export(folder, fileName, new STLExportOptions { ViewId = targetIds[0] });
#else
                throw new ToolFailure("STL export requires Revit 2021.1 or later.");
#endif
            }
            else if (format == "obj")
            {
#if REVIT2023_OR_LATER
                succeeded = doc.Export(folder, fileName, new OBJExportOptions { ViewId = targetIds[0] });
#else
                throw new ToolFailure("OBJ export requires Revit 2023 or later.");
#endif
            }
            else if (format == "step")
            {
#if REVIT2025_OR_LATER
                succeeded = doc.Export(folder, fileName, new STEPExportOptions { ViewId = targetIds[0] });
#else
                throw new ToolFailure("STEP export requires Revit 2025 or later.");
#endif
            }
            else if (format == "ifc")
            {
                var options = new IFCExportOptions { ExportBaseQuantities = true };
                List<string> warnings;
                succeeded = InTransaction(doc, "RevitIntelligentChat: IFC export", () => doc.Export(folder, fileName, options), out warnings);
            }
            else if (format == "gbxml")
            {
                var options = new GBXMLExportOptions();
                succeeded = doc.Export(folder, fileName, options);
            }
            else if (format == "image")
            {
                var options = new ImageExportOptions
                {
                    ExportRange = ExportRange.SetOfViews,
                    FilePath = Path.Combine(folder, fileName),
                    HLRandWFViewsFileType = ImageFileType.PNG,
                    ShadowViewsFileType = ImageFileType.PNG,
                    ImageResolution = ImageResolution.DPI_72,
                    ZoomType = ZoomFitType.FitToPage,
                    PixelSize = (int)payload["pixelSize"],
                };
                options.SetViewsAndSheets(targetIds);
                doc.ExportImage(options);
            }
            if (!succeeded) throw new ToolFailure("Revit reported that the " + format.ToUpperInvariant() + " export failed. Some files may have been written." + (format == "dgn" ? " Specify a saved exportSetup with a valid DGN seed file." : ""));
            var files = Directory.GetFiles(folder).Where(f =>
                Path.GetFileName(f).StartsWith(fileName, StringComparison.OrdinalIgnoreCase) &&
                (!timestamps.ContainsKey(f) || File.GetLastWriteTimeUtc(f) != timestamps[f])).OrderBy(f => f).ToList();
            var extension = format == "image" ? ".png" : format == "gbxml" ? ".xml" : "." + format;
            if (!files.Any(f => string.Equals(Path.GetExtension(f), extension, StringComparison.OrdinalIgnoreCase) ||
                (format == "step" && string.Equals(Path.GetExtension(f), ".stp", StringComparison.OrdinalIgnoreCase))))
                throw new ToolFailure("Revit returned from export, but no new or changed " + extension + " file was detected in " + folder + ". Check exporter logs and settings; files may have been written.");
            return new JObject
            {
                ["exported"] = true,
                ["format"] = format,
                ["folder"] = folder,
                ["files"] = new JArray(files.Select(f => (object)f)),
            };
        }

        // ---- purge_unused ----

        private RevitWritePlan PreparePurgeUnused(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var counts = new Dictionary<long, int>();
            foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                try
                {
                    var typeId = fi.GetTypeId();
                    if (typeId == null || typeId == ElementId.InvalidElementId) continue;
                    var id = IdValue(typeId);
                    int n;
                    counts.TryGetValue(id, out n);
                    counts[id] = n + 1;
                }
                catch (Exception)
                {
                }
            }
            var unused = new List<FamilySymbol>();
            foreach (FamilySymbol symbol in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
            {
                int n;
                if (!counts.TryGetValue(IdValue(symbol.Id), out n) || n == 0)
                    unused.Add(symbol);
            }
            if (unused.Count == 0)
                return Plan("Purge unused", new[] { "No unused families or types found." }, new JObject(), "The model has no unused family types.");
            var lines = new List<string>
            {
                "Unused family types to be deleted: " + unused.Count,
            };
            lines.AddRange(unused.Take(10).Select(s => "  " + (FamilyName(doc, s) + ": " + (s.Name ?? "")).Trim(' ', ':')));
            if (unused.Count > 10) lines.Add("…and " + (unused.Count - 10) + " more");
            return Plan("Delete unused family types: " + unused.Count, lines, new JObject
            {
                ["typeIds"] = ToJArray(unused.Select(s => IdValue(s.Id))),
            });
        }

        private JObject ApplyPurgeUnused(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var ids = Ids(payload, "typeIds").Select(MakeId).ToList();
            var deleted = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: purge unused types", () =>
            {
                // Delete one by one: some "unused" types according to the type count may still be in use
                // (curtain wall profile types, system families, etc.) — skip them with a reason.
                foreach (var id in ids)
                {
                    try
                    {
                        var removed = doc.Delete(id);
                        if (removed != null && removed.Count > 0)
                            deleted.Add(IdValue(id));
                        else
                            problems.Add(new JObject { ["elementId"] = IdValue(id), ["reason"] = "Revit did not delete the type" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = IdValue(id), ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = deleted.Count > 0,
                ["deletedCount"] = deleted.Count,
                ["deletedIds"] = ToJArray(deleted),
            };
            if (problems.Count > 0)
                result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_worksets ----

        private static Workset FindWorkset(Document doc, JObject args, string nameField = "name", string idField = "worksetId")
        {
            var id = OptLong(args, idField);
            var name = Str(args, nameField);
            var worksets = new FilteredWorksetCollector(doc).WherePasses(new WorksetKindFilter(WorksetKind.UserWorkset)).ToWorksets().ToList();
            if (id.HasValue)
            {
                var byId = worksets.FirstOrDefault(w => w.Id.IntegerValue == id.Value);
                if (byId == null) throw new ToolFailure("Workset with id " + id.Value + " not found.");
                return byId;
            }
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Specify the workset name or id.");
            var exact = worksets.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = worksets.Where(w => (w.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("Workset \"" + name + "\" " + (partial.Count == 0 ? "not found." : "is ambiguous."));
        }

        private RevitWritePlan PrepareManageWorksets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (!doc.IsWorkshared)
                throw new ToolFailure("The model is not workshared: worksets are unavailable.");
            var action = RequiredStr(args, "action").ToLowerInvariant();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (action == "create")
            {
                var name = RequiredStr(args, "name");
                if (!WorksetTable.IsWorksetNameUnique(doc, name))
                    throw new ToolFailure("A workset named \"" + name + "\" already exists.");
                payload["name"] = name;
                lines.Add("Create workset \"" + name + "\"");
            }
            else if (action == "rename")
            {
                var workset = FindWorkset(doc, args);
                var newName = RequiredStr(args, "newName");
                payload["worksetId"] = workset.Id.IntegerValue;
                payload["newName"] = newName;
                lines.Add("Rename workset \"" + workset.Name + "\" → \"" + newName + "\"");
            }
            else if (action == "delete")
            {
                var workset = FindWorkset(doc, args);
                payload["worksetId"] = workset.Id.IntegerValue;
                var moveToText = Str(args, "moveTo");
                if (!string.IsNullOrWhiteSpace(moveToText))
                {
                    var target = FindWorkset(doc, args, "moveTo", "__none");
                    payload["moveToWorksetId"] = target.Id.IntegerValue;
                    lines.Add("Delete workset \"" + workset.Name + "\" and move its elements to \"" + target.Name + "\"");
                }
                else
                {
                    payload["moveToWorksetId"] = -1L;
                    lines.Add("Delete workset \"" + workset.Name + "\" (elements are not moved — Revit may refuse if the workset is not empty; specify moveTo)");
                }
#if !REVIT2025_OR_LATER
                throw new ToolFailure("Deleting worksets via the API is available starting with Revit 2025. In this version, rename the workset or move its elements manually.");
#endif
            }
            else if (action == "move_elements")
            {
                var workset = FindWorkset(doc, args);
                var ids = RequiredIds(args);
                var elements = ResolveElements(doc, ids, false);
                if (elements.Count == 0) throw new ToolFailure("No elements found to move.");
                payload["worksetId"] = workset.Id.IntegerValue;
                payload["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id)));
                lines.Add("Move elements: " + elements.Count + " to workset \"" + workset.Name + "\"");
                lines.AddRange(DescribeElements(doc, elements, 5));
            }
            else if (action == "set_active")
            {
                var workset = FindWorkset(doc, args);
                payload["worksetId"] = workset.Id.IntegerValue;
                lines.Add("Make workset \"" + workset.Name + "\" active");
            }
            else
                throw new ToolFailure("action must be create, rename, delete, move_elements, or set_active.");
            return Plan("Worksets: " + action, lines, payload);
        }

        private JObject ApplyManageWorksets(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: worksets", () =>
            {
                if (action == "create")
                {
                    var workset = Workset.Create(doc, (string)payload["name"]);
                    if (workset == null) throw new ToolFailure("Revit did not create the workset.");
                    result["worksetId"] = workset.Id.IntegerValue;
                    result["name"] = workset.Name ?? "";
                }
                else if (action == "rename")
                {
                    var worksetId = new WorksetId((int)payload["worksetId"]);
                    WorksetTable.RenameWorkset(doc, worksetId, (string)payload["newName"]);
                    result["worksetId"] = (int)payload["worksetId"];
                    result["name"] = (string)payload["newName"];
                }
                else if (action == "delete")
                {
#if REVIT2025_OR_LATER
                    var worksetId = new WorksetId((int)payload["worksetId"]);
                    var moveTo = (long)payload["moveToWorksetId"];
                    DeleteWorksetSettings settings;
                    if (moveTo > 0)
                        settings = new DeleteWorksetSettings(DeleteWorksetOption.MoveElementsToWorkset, new WorksetId((int)moveTo));
                    else
                        settings = new DeleteWorksetSettings(DeleteWorksetOption.DeleteAllElements, WorksetId.InvalidWorksetId);
                    WorksetTable.DeleteWorkset(doc, worksetId, settings);
                    result["deleted"] = true;
#else
                    throw new ToolFailure("Deleting worksets via the API is available starting with Revit 2025.");
#endif
                }
                else if (action == "move_elements")
                {
                    var worksetId = new WorksetId((int)payload["worksetId"]);
                    var moved = 0;
                    var failed = 0;
                    foreach (var id in Ids(payload, "elementIds"))
                    {
                        var element = doc.GetElement(MakeId(id));
                        if (element == null) { failed++; continue; }
                        try
                        {
                            var p = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                            if (p == null || p.IsReadOnly) { failed++; continue; }
                            p.Set(worksetId.IntegerValue);
                            moved++;
                        }
                        catch (Exception)
                        {
                            failed++;
                        }
                    }
                    result["moved"] = moved;
                    result["failed"] = failed;
                }
                else if (action == "set_active")
                {
                    doc.GetWorksetTable().SetActiveWorksetId(new WorksetId((int)payload["worksetId"]));
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }
    }
}

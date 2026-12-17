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
        private static ElementId ResolveTitleBlockType(Document doc, JObject args)
        {
            var typeId = OptLong(args, "titleBlockTypeId");
            if (typeId.HasValue)
            {
                var byId = doc.GetElement(MakeId(typeId.Value)) as FamilySymbol;
                if (byId == null || byId.Category == null || IdValue(byId.Category.Id) != (long)(int)BuiltInCategory.OST_TitleBlocks)
                    throw new ToolFailure("Element " + typeId.Value + " is not a title block type.");
                return byId.Id;
            }
            var name = Str(args, "titleBlockName");
            var all = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
            if (all.Count == 0)
                throw new ToolFailure("No title blocks are loaded in the project. Load a title block family via load_family.");
            if (string.IsNullOrWhiteSpace(name))
                return all[0].Id;
            var exact = all.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals((t.Family != null ? t.Family.Name : "") + ": " + t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact.Id;
            var partial = all.Where(t => (t.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1)
                return partial[0].Id;
            throw new ToolFailure("Title block type «" + name + "» " + (partial.Count == 0 ? "not found." : "is ambiguous: " + string.Join(", ", partial.Take(8).Select(t => t.Name))));
        }

        // ---- create_sheets ----

        private RevitWritePlan PrepareCreateSheets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "sheets").ToList();
            if (items.Count == 0) throw new ToolFailure("No sheets (sheets) specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            var existingNumbers = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(s => s.SheetNumber ?? ""), StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var number = RequiredStr(item, "number");
                var name = RequiredStr(item, "name");
                if (!existingNumbers.Add(number))
                    throw new ToolFailure("A sheet with number «" + number + "» already exists in the project or request.");
                var titleBlockId = ResolveTitleBlockType(doc, item);
                var titleBlock = doc.GetElement(titleBlockId) as FamilySymbol;
                payloadItems.Add(new JObject { ["number"] = number, ["name"] = name, ["titleBlockTypeId"] = IdValue(titleBlockId) });
                lines.Add("Sheet " + number + " «" + name + "», title block «" + (titleBlock?.Name ?? "") + "»");
            }
            return Plan("Create sheets: " + payloadItems.Count, lines, new JObject { ["sheets"] = payloadItems });
        }

        private JObject ApplyCreateSheets(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["sheets"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create sheets", () =>
            {
                foreach (JObject item in items)
                {
                    using (var sub = new SubTransaction(doc))
                    {
                    sub.Start();
                    try
                    {
                        var sheet = ViewSheet.Create(doc, MakeId((long)item["titleBlockTypeId"]));
                        if (sheet == null) throw new ToolFailure("Revit did not create the sheet.");
                        var number = (string)item["number"];
                        if (!string.Equals(sheet.SheetNumber ?? "", number, StringComparison.OrdinalIgnoreCase))
                            sheet.SheetNumber = number;
                        var name = (string)item["name"];
                        if (!string.Equals(sheet.Name ?? "", name, StringComparison.Ordinal))
                            sheet.Name = name;
                        var resultId = IdValue(sheet.Id);
                        var resultNumber = sheet.SheetNumber ?? "";
                        var resultName = sheet.Name ?? "";
                        if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Revit rolled back this sheet.");
                        created.Add(new JObject { ["id"] = resultId, ["number"] = resultNumber, ["name"] = resultName });
                    }
                    catch (Exception ex)
                    {
                        if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                        problems.Add(new JObject { ["number"] = (string)item["number"], ["reason"] = ex.Message });
                    }
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- update_sheets ----

        private RevitWritePlan PrepareUpdateSheets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "sheets").ToList();
            if (items.Count == 0) throw new ToolFailure("No sheets (sheets) specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var id = OptLong(item, "sheetId");
                if (!id.HasValue) throw new ToolFailure("Sheet is missing sheetId.");
                var sheet = doc.GetElement(MakeId(id.Value)) as ViewSheet;
                if (sheet == null) throw new ToolFailure("Sheet with id " + id.Value + " not found.");
                var number = Str(item, "number");
                var name = Str(item, "name");
                if (string.IsNullOrWhiteSpace(number) && string.IsNullOrWhiteSpace(name))
                    throw new ToolFailure("No new number or name specified for sheet " + id.Value + ".");
                var entry = new JObject { ["sheetId"] = id.Value };
                var changes = new List<string>();
                if (!string.IsNullOrWhiteSpace(number) && number != sheet.SheetNumber) { entry["number"] = number; changes.Add("number «" + sheet.SheetNumber + "» → «" + number + "»"); }
                if (!string.IsNullOrWhiteSpace(name) && name != sheet.Name) { entry["name"] = name; changes.Add("name «" + sheet.Name + "» → «" + name + "»"); }
                if (changes.Count > 0)
                {
                    payloadItems.Add(entry);
                    lines.Add("Sheet «" + sheet.SheetNumber + " " + sheet.Name + "»: " + string.Join(", ", changes));
                }
            }
            if (payloadItems.Count == 0)
                return Plan("Modify sheets", new[] { "No changes." }, new JObject(), "Sheet numbers and names already match the specified values.");
            return Plan("Modify sheets: " + payloadItems.Count, lines, new JObject { ["sheets"] = payloadItems });
        }

        private JObject ApplyUpdateSheets(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["sheets"] as JArray) ?? new JArray();
            var changed = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: update sheets", () =>
            {
                foreach (JObject item in items)
                {
                    var sheet = doc.GetElement(MakeId((long)item["sheetId"])) as ViewSheet;
                    if (sheet == null) { problems.Add(new JObject { ["sheetId"] = item["sheetId"], ["reason"] = "sheet not found" }); continue; }
                    try
                    {
                        if (item["number"] != null) sheet.SheetNumber = (string)item["number"];
                        if (item["name"] != null) sheet.Name = (string)item["name"];
                        changed.Add(new JObject { ["id"] = IdValue(sheet.Id), ["number"] = sheet.SheetNumber ?? "", ["name"] = sheet.Name ?? "" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["sheetId"] = item["sheetId"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = changed.Count > 0, ["changed"] = changed };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- duplicate_sheets ----

        private static BoundingBoxXYZ SheetViewportBounds(Document doc, ViewSheet sheet)
        {
            try
            {
                var titleBlock = new FilteredElementCollector(doc, sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstElement();
                var bb = titleBlock?.get_BoundingBox(sheet);
                if (bb != null && Math.Abs(bb.Max.X - bb.Min.X) > 1e-3 && Math.Abs(bb.Max.Y - bb.Min.Y) > 1e-3)
                    return bb;
            }
            catch (Exception)
            {
            }
            return new BoundingBoxXYZ { Min = new XYZ(0, 0, 0), Max = new XYZ(FromMm(420), FromMm(297), 0) };
        }

        private RevitWritePlan PrepareDuplicateSheets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args, "sheetIds");
            var sheets = new List<ViewSheet>();
            foreach (var id in ids)
            {
                var sheet = doc.GetElement(MakeId(id)) as ViewSheet;
                if (sheet == null) throw new ToolFailure("Sheet with id " + id + " not found.");
                sheets.Add(sheet);
            }
            var copies = Math.Max(1, Math.Min(50, Int(args, "copies", 1)));
            var lines = new List<string>
            {
                "Sheets: " + sheets.Count + ", copies per sheet: " + copies,
                "Views: " + (Bool(args, "duplicateViews", true) ? "duplicate with detailing" : "place the same views on new sheets"),
            };
            lines.AddRange(sheets.Take(5).Select(s => "Sheet «" + s.SheetNumber + " " + s.Name + "»"));
            return Plan("Duplicate sheets: " + (sheets.Count * copies), lines, new JObject
            {
                ["sheetIds"] = ToJArray(sheets.Select(s => IdValue(s.Id))),
                ["copies"] = copies,
                ["duplicateViews"] = Bool(args, "duplicateViews", true),
                ["numberPrefix"] = Str(args, "numberPrefix", "") ?? "",
                ["numberSuffix"] = Str(args, "numberSuffix", "") ?? "",
                ["viewNameSuffix"] = Str(args, "viewNameSuffix", "") ?? "",
            });
        }

        private static bool IsBuiltInParameter(Parameter parameter)
        {
            var definition = parameter?.Definition as InternalDefinition;
            return definition != null && definition.BuiltInParameter != BuiltInParameter.INVALID;
        }

        private static void CopyWritableParameters(Element source, Element target)
        {
            if (source == null || target == null) return;
            foreach (Parameter src in source.Parameters)
            {
                // Built-in sheet parameters (number, name, dates, signatures) belong to the sheet, not the title block:
                // copying them, for example, attempts to overwrite another sheet's Sheet Number and rolls back the transaction.
                // Copy only custom title block parameters.
                if (src?.Definition == null || src.IsReadOnly || IsBuiltInParameter(src)) continue;
                var tgt = target.LookupParameter(src.Definition.Name);
                if (tgt == null || tgt.IsReadOnly) continue;
                try
                {
                    switch (src.StorageType)
                    {
                        case StorageType.String:
                            var s = src.AsString();
                            if (s != null) tgt.Set(s);
                            break;
                        case StorageType.Integer:
                            tgt.Set(src.AsInteger());
                            break;
                        case StorageType.Double:
                            tgt.Set(src.AsDouble());
                            break;
                        case StorageType.ElementId:
                            tgt.Set(src.AsElementId());
                            break;
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        private JObject ApplyDuplicateSheets(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var copies = (int)payload["copies"];
            var duplicateViews = payload["duplicateViews"] == null || (bool)payload["duplicateViews"];
            var numberPrefix = (string)payload["numberPrefix"] ?? "";
            var numberSuffix = (string)payload["numberSuffix"] ?? "";
            var viewNameSuffix = (string)payload["viewNameSuffix"] ?? "";
            var created = new JArray();
            var problems = new JArray();
            var usedNumbers = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(s => s.SheetNumber ?? ""), StringComparer.OrdinalIgnoreCase);
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: duplicate sheets", () =>
            {
                foreach (var sheetId in Ids(payload, "sheetIds"))
                {
                    var source = doc.GetElement(MakeId(sheetId)) as ViewSheet;
                    if (source == null) { problems.Add(new JObject { ["sheetId"] = sheetId, ["reason"] = "sheet not found" }); continue; }
                    try
                    {
                        var titleBlockInstance = new FilteredElementCollector(doc, source.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstElement();
                        var titleBlockTypeId = titleBlockInstance != null ? titleBlockInstance.GetTypeId() :
                            (new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).OfClass(typeof(FamilySymbol)).FirstElement()?.Id ?? ElementId.InvalidElementId);
                        if (titleBlockTypeId == ElementId.InvalidElementId)
                        {
                            problems.Add(new JObject { ["sheetId"] = sheetId, ["reason"] = "no title block type" });
                            continue;
                        }
                        var viewports = new FilteredElementCollector(doc, source.Id).OfClass(typeof(Viewport)).Cast<Viewport>()
                            .Select(vp => new { ViewId = vp.ViewId, Center = vp.GetBoxCenter() }).ToList();
                        // Internal schedules (title block revisions, keynote schedules) are not copied manually:
                        // the new title block creates them itself, and Revit does not allow adding them to a sheet.
                        var schedules = new FilteredElementCollector(doc, source.Id).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>()
                            .Where(si => !si.IsTitleblockRevisionSchedule)
                            .Where(si =>
                            {
                                var s = doc.GetElement(si.ScheduleId) as ViewSchedule;
                                return s != null && !s.IsInternalKeynoteSchedule;
                            })
                            .Select(si => new { ScheduleId = si.ScheduleId, Point = si.Point }).ToList();
                        for (var i = 0; i < copies; i++)
                        {
                            var baseNumber = numberPrefix + (source.SheetNumber ?? "") + numberSuffix + (copies > 1 || string.IsNullOrEmpty(numberSuffix) ? "-" + (i + 1) : "");
                            var number = baseNumber;
                            var bump = 2;
                            while (usedNumbers.Contains(number))
                                number = baseNumber + "-" + (bump++);
                            usedNumbers.Add(number);
                            var newSheet = ViewSheet.Create(doc, titleBlockTypeId);
                            if (newSheet == null) { problems.Add(new JObject { ["sheetId"] = sheetId, ["reason"] = "Revit did not create the sheet" }); continue; }
                            // Revit may have assigned a number through auto-numbering: setting the same number again
                            // raises the error «Sheet Number is already in use». Assign only if the number differs.
                            if (!string.Equals(newSheet.SheetNumber ?? "", number, StringComparison.OrdinalIgnoreCase))
                            {
                                try { newSheet.SheetNumber = number; } catch (Exception) { }
                            }
                            try { newSheet.Name = source.Name; } catch (Exception) { }
                            if (titleBlockInstance != null)
                            {
                                var newTitleBlock = new FilteredElementCollector(doc, newSheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstElement();
                                CopyWritableParameters(titleBlockInstance, newTitleBlock);
                            }
                            var newViewIds = new JArray();
                            foreach (var vp in viewports)
                            {
                                var view = doc.GetElement(vp.ViewId) as View;
                                if (view == null) continue;
                                var targetViewId = vp.ViewId;
                                if (duplicateViews && view.ViewType != ViewType.Legend)
                                {
                                    try
                                    {
                                        var dupId = view.Duplicate(ViewDuplicateOption.WithDetailing);
                                        var dup = doc.GetElement(dupId) as View;
                                        if (dup != null)
                                        {
                                            if (!string.IsNullOrEmpty(viewNameSuffix))
                                            {
                                                try { dup.Name = view.Name + viewNameSuffix; } catch (Exception) { }
                                            }
                                            targetViewId = dupId;
                                            newViewIds.Add(IdValue(dupId));
                                        }
                                    }
                                    catch (Exception)
                                    {
                                        targetViewId = vp.ViewId;
                                    }
                                }
                                try
                                {
                                    if (Viewport.CanAddViewToSheet(doc, newSheet.Id, targetViewId))
                                    {
                                        var newVp = Viewport.Create(doc, newSheet.Id, targetViewId, vp.Center);
                                        if (newVp != null && targetViewId != vp.ViewId)
                                            newViewIds.Add(IdValue(newVp.Id));
                                    }
                                }
                                catch (Exception ex)
                                {
                                    problems.Add(new JObject { ["sheetId"] = sheetId, ["reason"] = "view not placed: " + ex.Message });
                                }
                            }
                            foreach (var si in schedules)
                            {
                                try { ScheduleSheetInstance.Create(doc, newSheet.Id, si.ScheduleId, si.Point); }
                                catch (Exception ex) { problems.Add(new JObject { ["sheetId"] = sheetId, ["reason"] = "schedule not placed: " + ex.Message }); }
                            }
                            created.Add(new JObject { ["sourceSheetId"] = sheetId, ["id"] = IdValue(newSheet.Id), ["number"] = newSheet.SheetNumber ?? "", ["name"] = newSheet.Name ?? "", ["newElements"] = newViewIds });
                        }
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["sheetId"] = sheetId, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- place_views_on_sheet / align_viewports ----

        private RevitWritePlan PreparePlaceViewsOnSheet(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var placements = Objects(args, "placements").ToList();
            if (placements.Count == 0) throw new ToolFailure("No placements (placements) specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in placements)
            {
                var sheetId = OptLong(item, "sheetId");
                var viewId = OptLong(item, "viewId");
                if (!sheetId.HasValue || !viewId.HasValue) throw new ToolFailure("Each placement must have sheetId and viewId.");
                var sheet = doc.GetElement(MakeId(sheetId.Value)) as ViewSheet;
                if (sheet == null) throw new ToolFailure("Sheet with id " + sheetId.Value + " not found.");
                var view = doc.GetElement(MakeId(viewId.Value)) as View;
                if (view == null) throw new ToolFailure("View with id " + viewId.Value + " not found.");
                if (!Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id))
                    throw new ToolFailure("View «" + view.Name + "» cannot be placed on sheet «" + sheet.SheetNumber + " " + sheet.Name + "» (already placed or incompatible view type).");
                var entry = new JObject { ["sheetId"] = sheetId.Value, ["viewId"] = viewId.Value };
                if (item["point"] != null && item["point"].Type != JTokenType.Null)
                {
                    ToXyz(item["point"]);
                    entry["point"] = item["point"].DeepClone();
                }
                payloadItems.Add(entry);
                lines.Add("View «" + view.Name + "» to sheet «" + sheet.SheetNumber + " " + sheet.Name + "»" + (entry["point"] != null ? " at point " + item["point"].ToString(Newtonsoft.Json.Formatting.None) : " (auto placement)"));
            }
            return Plan("Place views on sheets: " + payloadItems.Count, lines.Take(20), new JObject { ["placements"] = payloadItems });
        }

        private JObject ApplyPlaceViewsOnSheet(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["placements"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            var slotBySheet = new Dictionary<long, int>();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: place views on sheets", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var sheetId = (long)item["sheetId"];
                        var sheet = doc.GetElement(MakeId(sheetId)) as ViewSheet;
                        var viewId = MakeId((long)item["viewId"]);
                        if (sheet == null) { problems.Add(new JObject { ["reason"] = "sheet not found" }); continue; }
                        if (!Viewport.CanAddViewToSheet(doc, sheet.Id, viewId))
                        {
                            problems.Add(new JObject { ["sheetId"] = sheetId, ["viewId"] = item["viewId"], ["reason"] = "view cannot be placed on the sheet" });
                            continue;
                        }
                        XYZ point;
                        if (item["point"] != null)
                            point = ToXyz(item["point"]);
                        else
                        {
                            var bounds = SheetViewportBounds(doc, sheet);
                            var width = bounds.Max.X - bounds.Min.X;
                            var height = bounds.Max.Y - bounds.Min.Y;
                            var cellW = FromMm(110);
                            var cellH = FromMm(80);
                            var cols = Math.Max(1, (int)Math.Floor(width / cellW));
                            var rows = Math.Max(1, (int)Math.Floor(height / cellH));
                            int slot;
                            if (!slotBySheet.TryGetValue(sheetId, out slot))
                            {
                                // Account for views already placed on the sheet so placements from separate calls do not overlap.
                                slot = new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(Viewport)).GetElementCount();
                            }
                            const int marginSlots = 1;
                            var usableCols = Math.Max(1, cols);
                            var usableRows = Math.Max(1, rows - marginSlots);
                            var col = slot % usableCols;
                            var row = (slot / usableCols) % usableRows;
                            point = new XYZ(
                                bounds.Min.X + cellW * (col + 0.5),
                                bounds.Max.Y - cellH * (row + 0.5),
                                0);
                            slotBySheet[sheetId] = slot + 1;
                        }
                        var vp = Viewport.Create(doc, sheet.Id, viewId, point);
                        if (vp != null)
                            created.Add(new JObject { ["viewportId"] = IdValue(vp.Id), ["sheetId"] = sheetId, ["viewId"] = (long)item["viewId"], ["center"] = PointJson(vp.GetBoxCenter()) });
                        else
                            problems.Add(new JObject { ["sheetId"] = sheetId, ["viewId"] = item["viewId"], ["reason"] = "Revit did not create the viewport" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PreparePlaceSchedulesOnSheet(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var placements = Objects(args, "placements").ToList();
            if (placements.Count == 0 || placements.Count > 100) throw new ToolFailure("Specify between 1 and 100 schedule placements.");
            var payload = new JArray();
            var lines = new List<string>();
            foreach (var item in placements)
            {
                var sheetId = OptLong(item, "sheetId");
                var scheduleId = OptLong(item, "scheduleId");
                if (!sheetId.HasValue || !scheduleId.HasValue || item["point"] == null) throw new ToolFailure("Each placement requires sheetId, scheduleId and point.");
                var sheet = doc.GetElement(MakeId(sheetId.Value)) as ViewSheet;
                var schedule = doc.GetElement(MakeId(scheduleId.Value)) as ViewSchedule;
                if (sheet == null || schedule == null) throw new ToolFailure("Sheet or schedule not found.");
                var point = ToXyz(item["point"]);
                if (Math.Abs(point.Z) > 1e-9) throw new ToolFailure("A sheet point must have z=0.");
                payload.Add(new JObject { ["sheetId"] = sheetId.Value, ["scheduleId"] = scheduleId.Value, ["point"] = item["point"].DeepClone() });
                lines.Add("Schedule «" + schedule.Name + "» on sheet «" + sheet.SheetNumber + "» at " + item["point"].ToString(Newtonsoft.Json.Formatting.None) + " mm");
            }
            return Plan("Place schedules on sheets: " + payload.Count, lines.Take(20), new JObject { ["placements"] = payload });
        }

        private JObject ApplyPlaceSchedulesOnSheet(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: place schedules", () =>
            {
                var index = 0;
                foreach (JObject item in (JArray)payload["placements"])
                {
                    using (var sub = new SubTransaction(doc))
                    {
                        sub.Start();
                        try
                        {
                            var sheet = doc.GetElement(MakeId((long)item["sheetId"])) as ViewSheet;
                            var schedule = doc.GetElement(MakeId((long)item["scheduleId"])) as ViewSchedule;
                            if (sheet == null || schedule == null) throw new ToolFailure("Sheet or schedule no longer exists.");
                            var instance = ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, ToXyz(item["point"]));
                            if (instance == null) throw new ToolFailure("Revit did not create the schedule instance.");
                            var id = IdValue(instance.Id);
                            if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Revit rolled back this placement.");
                            created.Add(new JObject { ["index"] = index, ["instanceId"] = id, ["sheetId"] = IdValue(sheet.Id), ["scheduleId"] = IdValue(schedule.Id) });
                        }
                        catch (Exception ex)
                        {
                            if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                            problems.Add(new JObject { ["index"] = index, ["reason"] = ex.Message });
                        }
                    }
                    index++;
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created, ["problems"] = problems };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareMoveSheetItems(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0 || items.Count > 100) throw new ToolFailure("Specify between 1 and 100 sheet items.");
            var ids = new HashSet<long>();
            var payload = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var id = OptLong(item, "itemId");
                if (!id.HasValue || item["point"] == null) throw new ToolFailure("Each item requires itemId and point.");
                if (!ids.Add(id.Value)) throw new ToolFailure("Duplicate itemId: " + id.Value);
                var element = doc.GetElement(MakeId(id.Value));
                var viewport = element as Viewport;
                var schedule = element as ScheduleSheetInstance;
                if (viewport == null && schedule == null) throw new ToolFailure("Element " + id.Value + " is not a viewport or schedule instance.");
                if (schedule != null && schedule.IsTitleblockRevisionSchedule) throw new ToolFailure("Title block revision schedules cannot be moved with this tool.");
                var point = ToXyz(item["point"]);
                if (Math.Abs(point.Z) > 1e-9) throw new ToolFailure("A sheet point must have z=0.");
                var before = viewport != null ? viewport.GetBoxCenter() : schedule.Point;
                payload.Add(new JObject { ["itemId"] = id.Value, ["point"] = item["point"].DeepClone() });
                lines.Add((viewport != null ? "Viewport " : "Schedule ") + id.Value + ": " + PointJson(before).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(point).ToString(Newtonsoft.Json.Formatting.None) + " mm");
            }
            return Plan("Move sheet items: " + payload.Count, lines.Take(20), new JObject { ["items"] = payload });
        }

        private JObject ApplyMoveSheetItems(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var moved = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: move sheet items", () =>
            {
                foreach (JObject item in (JArray)payload["items"])
                {
                    var id = (long)item["itemId"];
                    using (var sub = new SubTransaction(doc))
                    {
                        sub.Start();
                        try
                        {
                            var element = doc.GetElement(MakeId(id));
                            var viewport = element as Viewport;
                            var schedule = element as ScheduleSheetInstance;
                            var point = ToXyz(item["point"]);
                            if (viewport != null) viewport.SetBoxCenter(point);
                            else if (schedule != null && !schedule.IsTitleblockRevisionSchedule) schedule.Point = point;
                            else throw new ToolFailure("Viewport or movable schedule instance not found.");
                            doc.Regenerate();
                            var actual = viewport != null ? viewport.GetBoxCenter() : schedule.Point;
                            if (actual.DistanceTo(point) > 1e-6) throw new ToolFailure("Revit did not place the item at the requested point.");
                            if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Revit rolled back this move.");
                            moved.Add(new JObject { ["itemId"] = id, ["point"] = PointJson(actual) });
                        }
                        catch (Exception ex)
                        {
                            if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                            problems.Add(new JObject { ["itemId"] = id, ["reason"] = ex.Message });
                        }
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = moved.Count > 0, ["moved"] = moved, ["problems"] = problems };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareAlignViewports(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var sheetId = OptLong(args, "sheetId");
            var sourceId = OptLong(args, "sourceViewportId");
            if (!sheetId.HasValue || !sourceId.HasValue) throw new ToolFailure("sheetId and sourceViewportId are required.");
            var sheet = doc.GetElement(MakeId(sheetId.Value)) as ViewSheet;
            if (sheet == null) throw new ToolFailure("Sheet with id " + sheetId.Value + " not found.");
            var source = doc.GetElement(MakeId(sourceId.Value)) as Viewport;
            if (source == null || source.SheetId != sheet.Id) throw new ToolFailure("Source viewport " + sourceId.Value + " not found on the sheet.");
            var targets = Ids(args, "targetViewportIds").Select(id => doc.GetElement(MakeId(id)) as Viewport).Where(v => v != null && v.SheetId == sheet.Id).ToList();
            if (targets.Count == 0) throw new ToolFailure("Target viewports (targetViewportIds) not found on the sheet.");
            var align = (RequiredStr(args, "align") ?? "").ToLowerInvariant();
            if (align != "left" && align != "right" && align != "top" && align != "bottom" && align != "centerhorizontal" && align != "centervertical" && align != "center")
                throw new ToolFailure("align must be left, right, top, bottom, centerHorizontal, centerVertical, or center.");
            return Plan("Align viewports: " + targets.Count, new[]
            {
                "Sheet «" + sheet.SheetNumber + " " + sheet.Name + "»",
                "Source viewport: #" + sourceId.Value + ", alignment: " + align,
                "Target viewports: " + string.Join(", ", targets.Select(t => "#" + IdValue(t.Id))),
            }, new JObject
            {
                ["sheetId"] = IdValue(sheet.Id),
                ["sourceViewportId"] = IdValue(source.Id),
                ["targetViewportIds"] = ToJArray(targets.Select(t => IdValue(t.Id))),
                ["align"] = align,
            });
        }

        private JObject ApplyAlignViewports(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var source = doc.GetElement(MakeId((long)payload["sourceViewportId"])) as Viewport;
            if (source == null) throw new ToolFailure("Source viewport not found.");
            var align = (string)payload["align"];
            var sourceCenter = source.GetBoxCenter();
            var moved = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: align viewports", () =>
            {
                foreach (var id in Ids(payload, "targetViewportIds"))
                {
                    var vp = doc.GetElement(MakeId(id)) as Viewport;
                    if (vp == null) continue;
                    var center = vp.GetBoxCenter();
                    var delta = XYZ.Zero;
                    if (align == "left") delta = new XYZ(sourceCenter.X - source.GetBoxOutline().MinimumPoint.X, 0, 0) - new XYZ(center.X - vp.GetBoxOutline().MinimumPoint.X, 0, 0);
                    else if (align == "right") delta = new XYZ(sourceCenter.X + source.GetBoxOutline().MaximumPoint.X - sourceCenter.X, 0, 0) - new XYZ(center.X + vp.GetBoxOutline().MaximumPoint.X - center.X, 0, 0);
                    else if (align == "top") delta = new XYZ(0, source.GetBoxOutline().MaximumPoint.Y - sourceCenter.Y - (vp.GetBoxOutline().MaximumPoint.Y - center.Y), 0);
                    else if (align == "bottom") delta = new XYZ(0, source.GetBoxOutline().MinimumPoint.Y - sourceCenter.Y - (vp.GetBoxOutline().MinimumPoint.Y - center.Y), 0);
                    else if (align == "centerhorizontal") delta = new XYZ(sourceCenter.X - center.X, 0, 0);
                    else if (align == "centervertical") delta = new XYZ(0, sourceCenter.Y - center.Y, 0);
                    else delta = sourceCenter - center;
                    if (delta.GetLength() > 1e-6)
                    {
                        ElementTransformUtils.MoveElement(doc, vp.Id, delta);
                        moved++;
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = moved > 0, ["moved"] = moved };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- schedules ----

        private static Autodesk.Revit.DB.ScheduleFilterType MapScheduleFilterType(string op)
        {
            switch (NormalizeOp(op))
            {
                case "equals": return Autodesk.Revit.DB.ScheduleFilterType.Equal;
                case "not_equals": return Autodesk.Revit.DB.ScheduleFilterType.NotEqual;
                case "contains": return Autodesk.Revit.DB.ScheduleFilterType.Contains;
                case "not_contains": return Autodesk.Revit.DB.ScheduleFilterType.NotContains;
                case "starts_with": return Autodesk.Revit.DB.ScheduleFilterType.BeginsWith;
                case "ends_with": return Autodesk.Revit.DB.ScheduleFilterType.EndsWith;
                case "gt": return Autodesk.Revit.DB.ScheduleFilterType.GreaterThan;
                case "gte": return Autodesk.Revit.DB.ScheduleFilterType.GreaterThanOrEqual;
                case "lt": return Autodesk.Revit.DB.ScheduleFilterType.LessThan;
                case "lte": return Autodesk.Revit.DB.ScheduleFilterType.LessThanOrEqual;
                case "has_value": return Autodesk.Revit.DB.ScheduleFilterType.HasValue;
                case "no_value": return Autodesk.Revit.DB.ScheduleFilterType.HasNoValue;
                default: throw new ToolFailure("Unknown schedule filter condition: " + op);
            }
        }

        private static ScheduleFilter BuildScheduleFilter(ScheduleFieldId fieldId, string op, string value)
        {
            var type = MapScheduleFilterType(op);
            if (type == Autodesk.Revit.DB.ScheduleFilterType.HasValue || type == Autodesk.Revit.DB.ScheduleFilterType.HasNoValue)
                return new ScheduleFilter(fieldId, type);
            return new ScheduleFilter(fieldId, type, value ?? "");
        }

        private static ScheduleSortGroupField BuildScheduleSort(ScheduleFieldId fieldId, JObject item)
        {
            var sort = new ScheduleSortGroupField(fieldId);
            sort.SortOrder = item["descending"] != null && (bool)item["descending"] ? ScheduleSortOrder.Descending : ScheduleSortOrder.Ascending;
            if (item["header"] != null) sort.ShowHeader = (bool)item["header"];
            if (item["footer"] != null) sort.ShowFooter = (bool)item["footer"];
            return sort;
        }

        private RevitWritePlan PrepareCreateSchedule(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var name = RequiredStr(args, "name");
            var bic = ResolveCategory(doc, RequiredStr(args, "category"));
            var type = (Str(args, "scheduleType", "regular") ?? "regular").ToLowerInvariant();
            if (type != "regular" && type != "materialtakeoff") throw new ToolFailure("scheduleType must be regular or materialTakeoff.");
            var fields = Strings(args, "fields");
            if (fields.Count == 0) throw new ToolFailure("Specify fields — field names from list_schedulable_fields.");
            var filters = Objects(args, "filters").ToList();
            var sorts = Objects(args, "sort").ToList();
            var lines = new List<string>
            {
                "Schedule «" + name + "» for category " + bic,
                "Fields: " + string.Join(", ", fields),
            };
            if (filters.Count > 0) lines.Add("Filters: " + filters.Count);
            if (sorts.Count > 0) lines.Add("Sorting/grouping: " + sorts.Count);
            return Plan("Create schedule «" + name + "»", lines, new JObject
            {
                ["name"] = name,
                ["category"] = bic.ToString(),
                ["scheduleType"] = type,
                ["fields"] = new JArray(fields),
                ["filters"] = new JArray(filters.Select(f => f.DeepClone())),
                ["sort"] = new JArray(sorts.Select(f => f.DeepClone())),
            });
        }

        private static ScheduleField FindScheduleField(ScheduleDefinition definition, Document doc, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            for (var i = 0; i < definition.GetFieldCount(); i++)
            {
                var field = definition.GetField(i);
                if (field == null) continue;
                if (string.Equals(field.GetName() ?? "", name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(field.ColumnHeading ?? "", name, StringComparison.OrdinalIgnoreCase))
                    return field;
            }
            return null;
        }

        private static SchedulableField FindSchedulableField(ScheduleDefinition definition, Document doc, string name)
        {
            foreach (var field in definition.GetSchedulableFields())
            {
                if (string.Equals(field.GetName(doc) ?? "", name, StringComparison.OrdinalIgnoreCase))
                    return field;
            }
            return null;
        }

        private JObject ApplyCreateSchedule(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            List<string> warnings;
            long scheduleId = -1;
            InTransaction(doc, "RevitIntelligentChat: create schedule", () =>
            {
                var bicText = (string)payload["category"];
                BuiltInCategory bic;
                if (!Enum.TryParse(bicText, true, out bic))
                    throw new ToolFailure("Category «" + bicText + "» not found.");
                var categoryId = CategoryId(doc, bic);
                if (categoryId == ElementId.InvalidElementId) throw new ToolFailure("Category «" + bicText + "» not found in the document.");
                var scheduleType = (string)payload["scheduleType"];
                var schedule = scheduleType == "materialtakeoff"
                    ? ViewSchedule.CreateMaterialTakeoff(doc, categoryId)
                    : ViewSchedule.CreateSchedule(doc, categoryId);
                if (schedule == null) throw new ToolFailure("Revit did not create the schedule (a schedule may not be available for this category).");
                schedule.Name = (string)payload["name"];
                var definition = schedule.Definition;
                foreach (var fieldName in Strings(payload, "fields"))
                {
                    var sf = FindSchedulableField(definition, doc, fieldName);
                    if (sf == null)
                        throw new ToolFailure("Field «" + fieldName + "» is not available for category " + bic + ". Use list_schedulable_fields to see available fields.");
                    if (FindScheduleField(definition, doc, fieldName) == null)
                        definition.AddField(sf);
                }
                foreach (JObject filterItem in (JArray)payload["filters"])
                {
                    var fieldName = RequiredStr(filterItem, "field");
                    var field = FindScheduleField(definition, doc, fieldName);
                    if (field == null) throw new ToolFailure("Filter field «" + fieldName + "» not found in the schedule. Add it to fields.");
                    definition.AddFilter(BuildScheduleFilter(field.FieldId, Str(filterItem, "op", "equals"), Str(filterItem, "value", "") ?? ""));
                }
                foreach (JObject sortItem in (JArray)payload["sort"])
                {
                    var fieldName = RequiredStr(sortItem, "field");
                    var field = FindScheduleField(definition, doc, fieldName);
                    if (field == null) throw new ToolFailure("Sort field «" + fieldName + "» not found in the schedule. Add it to fields.");
                    definition.AddSortGroupField(BuildScheduleSort(field.FieldId, sortItem));
                }
                scheduleId = IdValue(schedule.Id);
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["scheduleId"] = scheduleId };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareModifySchedule(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var schedule = ResolveSchedule(doc, args);
            var payload = new JObject { ["scheduleId"] = IdValue(schedule.Id) };
            var lines = new List<string> { "Schedule: «" + schedule.Name + "» (id " + IdValue(schedule.Id) + ")" };
            var addFields = Strings(args, "addFields");
            var addFilters = Objects(args, "addFilters").ToList();
            var addSort = Objects(args, "addSort").ToList();
            var clearFilters = Bool(args, "clearFilters", false);
            var clearSort = Bool(args, "clearSort", false);
            if (addFields.Count > 0) { payload["addFields"] = new JArray(addFields); lines.Add("Add fields: " + string.Join(", ", addFields)); }
            if (addFilters.Count > 0) { payload["addFilters"] = new JArray(addFilters.Select(f => f.DeepClone())); lines.Add("Add filters: " + addFilters.Count); }
            if (addSort.Count > 0) { payload["addSort"] = new JArray(addSort.Select(f => f.DeepClone())); lines.Add("Add sorting/grouping: " + addSort.Count); }
            if (clearFilters) { payload["clearFilters"] = true; lines.Add("Clear filters"); }
            if (clearSort) { payload["clearSort"] = true; lines.Add("Clear sorting and grouping"); }
            if (lines.Count == 1) throw new ToolFailure("No schedule changes specified.");
            return Plan("Modify schedule «" + schedule.Name + "»", lines, payload);
        }

        private JObject ApplyModifySchedule(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var schedule = doc.GetElement(MakeId((long)payload["scheduleId"])) as ViewSchedule;
            if (schedule == null) throw new ToolFailure("Schedule not found.");
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: modify schedule", () =>
            {
                var definition = schedule.Definition;
                if (payload["clearFilters"] != null && (bool)payload["clearFilters"])
                    definition.ClearFilters();
                if (payload["clearSort"] != null && (bool)payload["clearSort"])
                    definition.ClearSortGroupFields();
                if (payload["addFields"] is JArray addFields)
                {
                    foreach (var fieldName in addFields.Select(f => (string)f))
                    {
                        if (FindScheduleField(definition, doc, fieldName) != null) continue;
                        var sf = FindSchedulableField(definition, doc, fieldName);
                        if (sf == null) throw new ToolFailure("Field «" + fieldName + "» is not available for the schedule.");
                        definition.AddField(sf);
                    }
                }
                if (payload["addFilters"] is JArray addFilters)
                {
                    foreach (JObject filterItem in addFilters)
                    {
                        var field = FindScheduleField(definition, doc, RequiredStr(filterItem, "field"));
                        if (field == null) throw new ToolFailure("Filter field not found in the schedule: " + RequiredStr(filterItem, "field"));
                        definition.AddFilter(BuildScheduleFilter(field.FieldId, Str(filterItem, "op", "equals"), Str(filterItem, "value", "") ?? ""));
                    }
                }
                if (payload["addSort"] is JArray addSort)
                {
                    foreach (JObject sortItem in addSort)
                    {
                        var field = FindScheduleField(definition, doc, RequiredStr(sortItem, "field"));
                        if (field == null) throw new ToolFailure("Sort field not found in the schedule: " + RequiredStr(sortItem, "field"));
                        definition.AddSortGroupField(BuildScheduleSort(field.FieldId, sortItem));
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["scheduleId"] = IdValue(schedule.Id) };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareDuplicateSchedule(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var schedule = ResolveSchedule(doc, args);
            var newName = RequiredStr(args, "newName");
            return Plan("Duplicate schedule «" + schedule.Name + "»", new[] { "New name: «" + newName + "»" }, new JObject
            {
                ["scheduleId"] = IdValue(schedule.Id),
                ["newName"] = newName,
            });
        }

        private JObject ApplyDuplicateSchedule(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var schedule = doc.GetElement(MakeId((long)payload["scheduleId"])) as ViewSchedule;
            if (schedule == null) throw new ToolFailure("Schedule not found.");
            List<string> warnings;
            ViewSchedule duplicate = null;
            InTransaction(doc, "RevitIntelligentChat: duplicate schedule", () =>
            {
                var newId = schedule.Duplicate(ViewDuplicateOption.Duplicate);
                duplicate = newId != null && newId != ElementId.InvalidElementId ? doc.GetElement(newId) as ViewSchedule : null;
                if (duplicate == null) throw new ToolFailure("Revit could not duplicate the schedule.");
                duplicate.Name = (string)payload["newName"];
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["scheduleId"] = IdValue(duplicate.Id), ["name"] = duplicate.Name ?? "" };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareDeleteSchedule(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var schedule = ResolveSchedule(doc, args);
            return Plan("Delete schedule «" + schedule.Name + "»", new[] { "Schedule: «" + schedule.Name + "» (id " + IdValue(schedule.Id) + ")" }, new JObject
            {
                ["scheduleId"] = IdValue(schedule.Id),
            });
        }

        private JObject ApplyDeleteSchedule(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: delete schedule", () =>
            {
                doc.Delete(MakeId((long)payload["scheduleId"]));
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true };
            AddWarnings(result, warnings);
            return result;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        // ---- set_parameters / modify_parameters ----

        private RevitWritePlan PrepareSetParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("Не переданы изменения (items): укажи elementId, parameter и value/clear.");
            if (items.Count > 5000)
                throw new ToolFailure("За один вызов можно изменить не более 5000 параметров.");
            var payloadItems = new JArray();
            var problems = new JArray();
            var lines = new List<string>();
            var shown = 0;
            var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var id = OptLong(item, "elementId");
                var parameter = Str(item, "parameter");
                var clear = Bool(item, "clear", false);
                var valueToken = item["value"];
                if (!id.HasValue)
                {
                    problems.Add(new JObject { ["elementId"] = 0, ["parameter"] = parameter ?? "", ["reason"] = "не задан elementId" });
                    continue;
                }
                if (string.IsNullOrWhiteSpace(parameter))
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = "", ["reason"] = "не задан parameter" });
                    continue;
                }
                var element = doc.GetElement(MakeId(id.Value));
                if (element == null)
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = parameter, ["reason"] = "элемент не найден" });
                    continue;
                }
                var match = FindParameter(doc, element, parameter);
                if (match.Parameter == null)
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = parameter, ["reason"] = match.Error ?? "параметр не найден" });
                    continue;
                }
                if (match.Parameter.IsReadOnly)
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = parameter, ["reason"] = "параметр только для чтения" });
                    continue;
                }
                var before = ParameterText(match.Parameter) ?? "";
                var afterPreview = clear ? "(очистить)" : (valueToken == null || valueToken.Type == JTokenType.Null ? "\"\"" : (valueToken.Type == JTokenType.String ? "\"" + (string)valueToken + "\"" : valueToken.ToString(Newtonsoft.Json.Formatting.None)));
                var pname = match.Parameter.Definition?.Name ?? parameter;
                parameterNames.Add(pname);
                if (shown < 15)
                {
                    lines.Add(DescribeElement(doc, element) + (match.IsTypeParameter ? " [тип]" : "") + ": «" + pname + "» было «" + before + "» → " + afterPreview);
                    shown++;
                }
                var payloadItem = new JObject
                {
                    ["elementId"] = id.Value,
                    ["parameter"] = parameter,
                    ["clear"] = clear,
                };
                if (valueToken != null && valueToken.Type != JTokenType.Null)
                    payloadItem["value"] = valueToken.DeepClone();
                payloadItems.Add(payloadItem);
            }
            if (payloadItems.Count == 0)
            {
                var firstReason = problems.Count > 0 ? (string)problems[0]["reason"] : "нет допустимых изменений";
                throw new ToolFailure("Нечего изменять: " + firstReason + ".");
            }
            if (payloadItems.Count > shown)
                lines.Add("…и ещё " + (payloadItems.Count - shown) + " изменений");
            if (problems.Count > 0)
                lines.Add("Пропущено: " + problems.Count + " (причина: " + (string)problems[0]["reason"] + ")");
            var title = parameterNames.Count == 1
                ? "Изменить параметр «" + parameterNames.First() + "»: " + payloadItems.Count + " знач."
                : "Изменить параметры: " + payloadItems.Count + " знач.";
            var payload = new JObject();
            payload["items"] = payloadItems;
            if (problems.Count > 0)
                payload["skipped"] = problems;
            return Plan(title, lines, payload);
        }

        private RevitWritePlan PrepareModifyParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var parameter = RequiredStr(args, "parameter");
            var operation = (RequiredStr(args, "operation") ?? "").ToLowerInvariant();
            if (operation != "set" && operation != "prefix" && operation != "suffix" && operation != "find_replace" && operation != "clear")
                throw new ToolFailure("operation должен быть set, prefix, suffix, find_replace или clear.");
            var value = Str(args, "value", "");
            if (operation == "set" && args["value"] == null)
                throw new ToolFailure("Для operation=set нужен value.");
            var find = Str(args, "find", "");
            var replace = Str(args, "replace", "");
            if (operation == "find_replace" && find.Length == 0)
                throw new ToolFailure("Для operation=find_replace нужен непустой find.");

            var ids = Ids(args, "elementIds");
            List<Element> elements;
            bool truncated = false;
            if (ids.Count > 0)
                elements = ResolveElements(doc, ids, false);
            else
                elements = CollectMatchingElements(doc, args, 20000, out truncated);
            if (elements.Count == 0)
                throw new ToolFailure("Элементы не найдены: проверь elementIds или условия отбора (categories, family, type, level, filters).");
            var payloadItems = new JArray();
            var problems = new JArray();
            var lines = new List<string>();
            var missing = 0;
            var readOnly = 0;
            var unchanged = 0;
            var shown = 0;
            foreach (var element in elements)
            {
                var match = FindParameter(doc, element, parameter);
                if (match.Parameter == null)
                {
                    missing++;
                    continue;
                }
                if (match.Parameter.IsReadOnly)
                {
                    readOnly++;
                    continue;
                }
                var before = ParameterText(match.Parameter) ?? "";
                string after;
                bool clear = false;
                switch (operation)
                {
                    case "set": after = value; break;
                    case "prefix": after = value + before; break;
                    case "suffix": after = before + value; break;
                    case "find_replace":
                        if (find.Length > 0 && before.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0)
                            after = System.Text.RegularExpressions.Regex.Replace(before, System.Text.RegularExpressions.Regex.Escape(find), replace ?? "", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                        else
                            after = before;
                        break;
                    default: after = ""; clear = true; break;
                }
                if (!clear && after == before)
                {
                    unchanged++;
                    continue;
                }
                if (clear && string.IsNullOrWhiteSpace(before))
                {
                    unchanged++;
                    continue;
                }
                if (shown < 10)
                {
                    lines.Add(DescribeElement(doc, element) + (match.IsTypeParameter ? " [тип]" : "") + ": «" + before + "» → «" + (clear ? "(очистить)" : after) + "»");
                    shown++;
                }
                var item = new JObject
                {
                    ["elementId"] = IdValue(element.Id),
                    ["parameter"] = parameter,
                    ["clear"] = clear,
                };
                if (!clear)
                    item["value"] = after;
                payloadItems.Add(item);
            }
            if (payloadItems.Count == 0)
            {
                return Plan("Изменить параметр «" + parameter + "»", new[] { "Подходящих элементов для изменения нет." }, new JObject(),
                    "Нет элементов, у которых параметр «" + parameter + "» можно изменить (" + (missing > 0 ? "не найден: " + missing + ", " : "") + (readOnly > 0 ? "только чтение: " + readOnly + ", " : "") + "без изменений: " + unchanged + ").");
            }
            if (payloadItems.Count > shown)
                lines.Add("…и ещё " + (payloadItems.Count - shown) + " элементов");
            if (missing > 0) lines.Add("Пропущено (параметр не найден): " + missing);
            if (readOnly > 0) lines.Add("Пропущено (только чтение): " + readOnly);
            if (unchanged > 0) lines.Add("Без изменений: " + unchanged);
            if (truncated) lines.Add("Проверены первые 20000 найденных элементов: сузь условия.");
            var payload = new JObject { ["items"] = payloadItems };
            return Plan("Изменить параметр «" + parameter + "»: " + payloadItems.Count + " элементов", lines, payload);
        }

        private JObject ApplyParameterItems(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["items"] as JArray) ?? new JArray();
            var problems = new JArray((payload["skipped"] as JArray) ?? new JArray());
            var unverified = new JArray();
            var applied = 0;
            var failed = 0;
            List<string> warnings;
            var outcome = InTransaction(doc, "RevitIntelligentChat: параметры", () =>
            {
                foreach (JObject item in items)
                {
                    var id = (long)item["elementId"];
                    var parameter = (string)item["parameter"];
                    var clear = item["clear"] != null && (bool)item["clear"];
                    var valueToken = item["value"];
                    var element = doc.GetElement(MakeId(id));
                    if (element == null)
                    {
                        failed++;
                        problems.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["reason"] = "элемент исчез до применения" });
                        continue;
                    }
                    var match = FindParameter(doc, element, parameter);
                    if (match.Parameter == null || match.Parameter.IsReadOnly)
                    {
                        failed++;
                        problems.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["reason"] = match.Error ?? "параметр только для чтения" });
                        continue;
                    }
                    string before, after, error;
                    var ok = TrySetParameterValue(match.Parameter, valueToken, clear, out before, out after, out error);
                    if (!ok)
                    {
                        failed++;
                        problems.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["reason"] = error ?? "не удалось записать" });
                        continue;
                    }
                    applied++;
                    var expected = clear ? "" : (valueToken == null || valueToken.Type == JTokenType.Null ? "" : (valueToken.Type == JTokenType.String ? (string)valueToken : valueToken.ToString(Newtonsoft.Json.Formatting.None)));
                    var verified = clear
                        ? string.IsNullOrWhiteSpace(after)
                        : string.Equals(after.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase) || after != before || NumbersEqual(after, expected);
                    if (!verified)
                        unverified.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["expected"] = expected, ["actual"] = after });
                }
                return applied;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = applied,
                ["failed"] = failed,
                ["verified"] = unverified.Count == 0,
            };
            if (problems.Count > 0)
                result["problems"] = new JArray(problems.Take(50));
            if (unverified.Count > 0)
                result["unverified"] = new JArray(unverified.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private static bool NumbersEqual(string a, string b)
        {
            double na, nb;
            return TryNumber(a, out na) && TryNumber(b, out nb) && Math.Abs(na - nb) <= Math.Max(1e-9, Math.Abs(na) * 1e-9);
        }

        // ---- transform_elements ----

        private RevitWritePlan PrepareTransformElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var elements = ResolveElements(doc, ids, true);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            var payload = new JObject
            {
                ["action"] = action,
                ["elementIds"] = ToJArray(ids),
            };
            var lines = new List<string>();
            string title;
            switch (action)
            {
                case "move":
                    if (args["offset"] == null) throw new ToolFailure("Для move нужен offset ({x,y,z} в мм).");
                    var moveOffset = ToVector(args["offset"]);
                    if (moveOffset.GetLength() < 1e-9) throw new ToolFailure("offset равен нулю.");
                    payload["offset"] = args["offset"].DeepClone();
                    title = "Переместить элементы: " + ids.Count;
                    lines.Add("Смещение, мм: " + Round(ToMm(moveOffset.X), 2) + "; " + Round(ToMm(moveOffset.Y), 2) + "; " + Round(ToMm(moveOffset.Z), 2));
                    break;
                case "rotate":
                    var angle = OptNum(args, "angle");
                    if (!angle.HasValue) throw new ToolFailure("Для rotate нужен angle (градусы).");
                    payload["angle"] = angle.Value;
                    var axis = (Str(args, "axis", "z") ?? "z").ToLowerInvariant();
                    if (axis != "x" && axis != "y" && axis != "z") throw new ToolFailure("axis должен быть x, y или z.");
                    payload["axis"] = axis;
                    if (args["center"] != null && args["center"].Type != JTokenType.Null)
                    {
                        ToXyz(args["center"]);
                        payload["center"] = args["center"].DeepClone();
                    }
                    if (args["axisStart"] != null && args["axisEnd"] != null)
                    {
                        var a = ToXyz(args["axisStart"]);
                        var b = ToXyz(args["axisEnd"]);
                        if (a.IsAlmostEqualTo(b)) throw new ToolFailure("axisStart и axisEnd совпадают.");
                        payload["axisStart"] = args["axisStart"].DeepClone();
                        payload["axisEnd"] = args["axisEnd"].DeepClone();
                        lines.Add("Ось поворота: от " + PointJson(a).ToString(Newtonsoft.Json.Formatting.None) + " до " + PointJson(b).ToString(Newtonsoft.Json.Formatting.None) + " мм");
                    }
                    else
                        lines.Add("Ось поворота: " + axis.ToUpperInvariant());
                    lines.Add("Угол: " + angle.Value.ToString("0.###", CultureInfo.InvariantCulture) + "°");
                    title = "Повернуть элементы: " + ids.Count;
                    break;
                case "copy":
                    if (args["offset"] != null && args["offset"].Type != JTokenType.Null)
                    {
                        ToVector(args["offset"]);
                        payload["offset"] = args["offset"].DeepClone();
                    }
                    var targetViewId = OptLong(args, "targetViewId");
                    if (targetViewId.HasValue)
                    {
                        if (!(doc.GetElement(MakeId(targetViewId.Value)) is View))
                            throw new ToolFailure("Вид назначения " + targetViewId.Value + " не найден.");
                        payload["targetViewId"] = targetViewId.Value;
                    }
                    if (payload["offset"] == null && !targetViewId.HasValue)
                        throw new ToolFailure("Для copy нужен offset или targetViewId.");
                    title = "Скопировать элементы: " + ids.Count;
                    if (payload["offset"] != null) lines.Add("Смещение копий: " + args["offset"].ToString(Newtonsoft.Json.Formatting.None));
                    if (targetViewId.HasValue) lines.Add("Вид назначения: " + targetViewId.Value);
                    break;
                case "mirror":
                    if (args["planeOrigin"] == null || args["planeNormal"] == null)
                        throw new ToolFailure("Для mirror нужны planeOrigin и planeNormal.");
                    var origin = ToXyz(args["planeOrigin"]);
                    var normal = ToVector(args["planeNormal"]);
                    if (normal.GetLength() < 1e-9) throw new ToolFailure("planeNormal не может быть нулевым.");
                    payload["planeOrigin"] = args["planeOrigin"].DeepClone();
                    payload["planeNormal"] = args["planeNormal"].DeepClone();
                    var mirrorCopies = Bool(args, "mirrorCopies", false);
                    payload["mirrorCopies"] = mirrorCopies;
                    title = (mirrorCopies ? "Отразить с копированием: " : "Отразить элементы: ") + ids.Count;
                    lines.Add("Плоскость: точка " + PointJson(origin).ToString(Newtonsoft.Json.Formatting.None) + ", нормаль " + PointJson(normal).ToString(Newtonsoft.Json.Formatting.None));
                    break;
                case "array":
                    var count = Int(args, "count", 0);
                    if (count < 1 || count > 200) throw new ToolFailure("count для array должен быть от 1 до 200.");
                    if (args["offset"] == null) throw new ToolFailure("Для array нужен offset — шаг между копиями в мм.");
                    var step = ToVector(args["offset"]);
                    if (step.GetLength() < 1e-9) throw new ToolFailure("Шаг array не может быть нулевым.");
                    payload["count"] = count;
                    payload["offset"] = args["offset"].DeepClone();
                    title = "Создать линейный массив: " + ids.Count + " × " + count + " копий";
                    lines.Add("Шаг, мм: " + PointJson(step).ToString(Newtonsoft.Json.Formatting.None));
                    break;
                case "pin":
                    title = "Закрепить элементы: " + ids.Count;
                    break;
                case "unpin":
                    title = "Открепить элементы: " + ids.Count;
                    break;
                default:
                    throw new ToolFailure("action должен быть move, rotate, copy, mirror, array, pin или unpin.");
            }
            lines.InsertRange(0, DescribeElements(doc, elements, 5));
            return Plan(title, lines, payload);
        }

        private JObject ApplyTransformElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            var newIds = new List<long>();
            List<string> warnings;
            var outcome = InTransaction(doc, "RevitIntelligentChat: " + action, () =>
            {
                switch (action)
                {
                    case "move":
                        ElementTransformUtils.MoveElements(doc, ids, ToVector(payload["offset"]));
                        break;
                    case "rotate":
                        {
                            var angle = (double)payload["angle"] * Math.PI / 180.0;
                            Line axisLine;
                            if (payload["axisStart"] != null && payload["axisEnd"] != null)
                                axisLine = Line.CreateBound(ToXyz(payload["axisStart"]), ToXyz(payload["axisEnd"]));
                            else
                            {
                                var axis = (string)payload["axis"] ?? "z";
                                var direction = axis == "x" ? XYZ.BasisX : axis == "y" ? XYZ.BasisY : XYZ.BasisZ;
                                XYZ center;
                                if (payload["center"] != null)
                                    center = ToXyz(payload["center"]);
                                else
                                {
                                    var sum = XYZ.Zero;
                                    var count = 0;
                                    foreach (var eid in ids)
                                    {
                                        var el = doc.GetElement(eid);
                                        var box = el?.get_BoundingBox(null);
                                        if (box == null) continue;
                                        sum += (box.Min + box.Max) / 2.0;
                                        count++;
                                    }
                                    center = count > 0 ? sum / count : XYZ.Zero;
                                }
                                axisLine = Line.CreateUnbound(center, direction);
                            }
                            ElementTransformUtils.RotateElements(doc, ids, axisLine, angle);
                            break;
                        }
                    case "copy":
                        {
                            var offset = payload["offset"] != null ? ToVector(payload["offset"]) : XYZ.Zero;
                            ICollection<ElementId> copied;
                            if (payload["targetViewId"] != null)
                            {
                                var targetView = doc.GetElement(MakeId((long)payload["targetViewId"])) as View;
                                if (targetView == null) throw new ToolFailure("Вид назначения не найден.");
                                var sourceView = doc.ActiveView;
                                if (sourceView == null) throw new ToolFailure("Нет активного вида для копирования.");
                                copied = ElementTransformUtils.CopyElements(sourceView, ids, targetView, Transform.CreateTranslation(offset), new CopyPasteOptions());
                            }
                            else
                                copied = ElementTransformUtils.CopyElements(doc, ids, offset);
                            if (copied != null)
                                foreach (var id in copied) newIds.Add(IdValue(id));
                            break;
                        }
                    case "mirror":
                        {
                            var plane = Plane.CreateByNormalAndOrigin(ToVector(payload["planeNormal"]).Normalize(), ToXyz(payload["planeOrigin"]));
                            var copies = payload["mirrorCopies"] != null && (bool)payload["mirrorCopies"];
                            var result = ElementTransformUtils.MirrorElements(doc, ids, plane, copies);
                            if (result != null)
                                foreach (var id in result) newIds.Add(IdValue(id));
                            break;
                        }
                    case "array":
                        {
                            var count = (int)payload["count"];
                            var step = ToVector(payload["offset"]);
                            for (var i = 1; i <= count; i++)
                            {
                                var copied = ElementTransformUtils.CopyElements(doc, ids, step * i);
                                if (copied != null)
                                    foreach (var id in copied) newIds.Add(IdValue(id));
                            }
                            break;
                        }
                    case "pin":
                    case "unpin":
                        {
                            var pin = action == "pin";
                            foreach (var eid in ids)
                            {
                                var element = doc.GetElement(eid);
                                if (element != null)
                                    element.Pinned = pin;
                            }
                            break;
                        }
                }
                return 0;
            }, out warnings);
            var answer = new JObject
            {
                ["applied"] = true,
                ["action"] = action,
                ["count"] = ids.Count,
            };
            if (newIds.Count > 0)
                answer["newElementIds"] = ToJArray(newIds);
            AddWarnings(answer, warnings);
            return answer;
        }

        // ---- delete_elements ----

        private RevitWritePlan PrepareDeleteElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var elements = ResolveElements(doc, ids, false);
            if (elements.Count == 0)
                throw new ToolFailure("Ни один из указанных элементов не найден.");
            var lines = new List<string> { "Будет удалено элементов: " + elements.Count };
            lines.AddRange(DescribeElements(doc, elements, 8));
            lines.Add("Вместе с элементами Revit может удалить зависимые от них марки, размеры и размещённые элементы.");
            var payload = new JObject { ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))) };
            return Plan("Удалить элементы: " + elements.Count, lines, payload);
        }

        private JObject ApplyDeleteElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            List<string> warnings;
            ICollection<ElementId> deleted = null;
            InTransaction(doc, "RevitIntelligentChat: удаление элементов", () =>
            {
                deleted = doc.Delete(ids);
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = true,
                ["deletedCount"] = deleted != null ? deleted.Count : ids.Count,
            };
            if (deleted != null)
                result["deletedIds"] = ToJArray(deleted.Take(300).Select(IdValue));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- change_element_type ----

        private RevitWritePlan PrepareChangeElementType(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var elements = ResolveElements(doc, ids, true);
            var target = ResolveType(doc, args, typeof(ElementType), allowDefault: false, what: "тип");
            var valid = new List<Element>();
            var skipped = new JArray();
            foreach (var element in elements)
            {
                if (element is ElementType)
                {
                    skipped.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "это тип, а не экземпляр" });
                    continue;
                }
                var catId = element.Category != null ? element.Category.Id : ElementId.InvalidElementId;
                var targetCatId = target.Category != null ? target.Category.Id : ElementId.InvalidElementId;
                if (catId == ElementId.InvalidElementId || catId != targetCatId)
                {
                    skipped.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "категория не совпадает с категорией типа «" + (target.Name ?? "") + "»" });
                    continue;
                }
                var currentTypeId = element.GetTypeId();
                if (currentTypeId != null && currentTypeId == target.Id)
                {
                    skipped.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "уже этот тип" });
                    continue;
                }
                valid.Add(element);
            }
            if (valid.Count == 0)
                throw new ToolFailure("Ни один элемент нельзя перевести на тип «" + (target.Name ?? "") + "»: " + (skipped.Count > 0 ? (string)skipped[0]["reason"] : "нет подходящих элементов") + ".");
            var lines = new List<string>
            {
                "Новый тип: " + FamilyName(doc, target) + (string.IsNullOrEmpty(FamilyName(doc, target)) ? "" : ": ") + (target.Name ?? "") + " (id " + IdValue(target.Id) + ")",
                "Будет изменено элементов: " + valid.Count,
            };
            lines.AddRange(DescribeElements(doc, valid, 5));
            if (skipped.Count > 0)
                lines.Add("Пропущено: " + skipped.Count);
            var payload = new JObject
            {
                ["elementIds"] = ToJArray(valid.Select(e => IdValue(e.Id))),
                ["typeId"] = IdValue(target.Id),
            };
            return Plan("Сменить тип элементов: " + valid.Count, lines, payload);
        }

        private JObject ApplyChangeElementType(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var typeId = MakeId((long)payload["typeId"]);
            var ids = Ids(payload, "elementIds");
            var changed = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: смена типа", () =>
            {
                // Новый тип семейства должен быть активирован, иначе ChangeTypeId вернёт InvalidElementId.
                var targetType = doc.GetElement(typeId) as ElementType;
                var targetSymbol = targetType as FamilySymbol;
                if (targetSymbol != null && !targetSymbol.IsActive)
                {
                    try { targetSymbol.Activate(); doc.Regenerate(); } catch (Exception) { }
                }
                foreach (var id in ids)
                {
                    var element = doc.GetElement(MakeId(id));
                    if (element == null)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = "элемент не найден" });
                        continue;
                    }
                    try
                    {
                        // ChangeTypeId возвращает InvalidElementId и при успешной смене типа (без пересоздания элемента),
                        // и при отказе — поэтому проверяем фактический тип элемента после вызова.
                        element.ChangeTypeId(typeId);
                        var after = doc.GetElement(MakeId(id));
                        if (after != null && after.GetTypeId() != null && after.GetTypeId() == typeId)
                            changed++;
                        else
                            problems.Add(new JObject { ["elementId"] = id, ["reason"] = "Revit не изменил тип" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = changed > 0, ["changed"] = changed, ["failed"] = problems.Count };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_levels ----

        private RevitWritePlan PrepareCreateLevels(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var levels = Objects(args, "levels").ToList();
            if (levels.Count == 0) throw new ToolFailure("Не заданы уровни (levels).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in levels)
            {
                var name = RequiredStr(item, "name");
                var elevation = OptNum(item, "elevation");
                if (!elevation.HasValue) throw new ToolFailure("У уровня «" + name + "» не задана отметка elevation (мм).");
                var createPlan = Bool(item, "createPlanView", true);
                var createCeiling = Bool(item, "createCeilingPlan", false);
                var isStory = Bool(item, "isBuildingStory", true);
                payloadItems.Add(new JObject
                {
                    ["name"] = name,
                    ["elevation"] = elevation.Value,
                    ["isBuildingStory"] = isStory,
                    ["createPlanView"] = createPlan,
                    ["createCeilingPlan"] = createCeiling,
                });
                lines.Add("Уровень «" + name + "»: отметка " + elevation.Value.ToString("0.###", CultureInfo.InvariantCulture) + " мм" +
                    (createPlan ? ", создать план этажа" : "") + (createCeiling ? ", создать план потолка" : ""));
            }
            return Plan("Создать уровни: " + payloadItems.Count, lines, new JObject { ["levels"] = payloadItems });
        }

        private JObject ApplyCreateLevels(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["levels"] as JArray) ?? new JArray();
            var created = new JArray();
            var views = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание уровней", () =>
            {
                ViewFamilyType floorPlanType = null, ceilingPlanType = null;
                foreach (var vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
                {
                    if (vft.ViewFamily == ViewFamily.FloorPlan) floorPlanType = floorPlanType ?? vft;
                    if (vft.ViewFamily == ViewFamily.CeilingPlan) ceilingPlanType = ceilingPlanType ?? vft;
                }
                foreach (JObject item in items)
                {
                    var level = Level.Create(doc, FromMm((double)item["elevation"]));
                    if (level == null) throw new ToolFailure("Не удалось создать уровень «" + (string)item["name"] + "».");
                    level.Name = (string)item["name"];
                    try
                    {
                        var storyParam = level.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY);
                        if (storyParam != null && !storyParam.IsReadOnly)
                            storyParam.Set(item["isBuildingStory"] != null && (bool)item["isBuildingStory"] ? 1 : 0);
                    }
                    catch (Exception)
                    {
                    }
                    created.Add(new JObject { ["id"] = IdValue(level.Id), ["name"] = level.Name ?? "", ["elevation_mm"] = (double)item["elevation"] });
                    if (item["createPlanView"] != null && (bool)item["createPlanView"] && floorPlanType != null)
                    {
                        var view = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                        if (view != null)
                            views.Add(new JObject { ["id"] = IdValue(view.Id), ["name"] = view.Name ?? "", ["levelId"] = IdValue(level.Id), ["type"] = "FloorPlan" });
                    }
                    if (item["createCeilingPlan"] != null && (bool)item["createCeilingPlan"] && ceilingPlanType != null)
                    {
                        var view = ViewPlan.Create(doc, ceilingPlanType.Id, level.Id);
                        if (view != null)
                            views.Add(new JObject { ["id"] = IdValue(view.Id), ["name"] = view.Name ?? "", ["levelId"] = IdValue(level.Id), ["type"] = "CeilingPlan" });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["created"] = created, ["views"] = views };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_grids ----

        private RevitWritePlan PrepareCreateGrids(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var grids = Objects(args, "grids").ToList();
            if (grids.Count == 0) throw new ToolFailure("Не заданы оси (grids).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in grids)
            {
                if (item["start"] == null || item["end"] == null)
                    throw new ToolFailure("У оси должны быть start и end (мм).");
                var start = ToXyz(item["start"]);
                var end = ToXyz(item["end"]);
                if (start.IsAlmostEqualTo(end))
                    throw new ToolFailure("Начало и конец оси совпадают.");
                payloadItems.Add(new JObject
                {
                    ["name"] = Str(item, "name") ?? "",
                    ["start"] = item["start"].DeepClone(),
                    ["end"] = item["end"].DeepClone(),
                });
                lines.Add("Ось «" + (Str(item, "name") ?? "") + "»: " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None) + " мм");
            }
            return Plan("Создать оси: " + payloadItems.Count, lines.Take(20), new JObject { ["grids"] = payloadItems });
        }

        private JObject ApplyCreateGrids(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["grids"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание осей", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var grid = Grid.Create(doc, Line.CreateBound(ToXyz(item["start"]), ToXyz(item["end"])));
                        if (grid == null)
                        {
                            problems.Add(new JObject { ["name"] = (string)item["name"], ["reason"] = "Revit не создал ось" });
                            continue;
                        }
                        var name = (string)item["name"];
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            try { grid.Name = name; } catch (Exception) { }
                        }
                        ids.Add(IdValue(grid.Id));
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["name"] = (string)item["name"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_walls ----

        private RevitWritePlan PrepareCreateWalls(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var walls = Objects(args, "walls").ToList();
            if (walls.Count == 0) throw new ToolFailure("Не заданы стены (walls).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            var defaultTypeUsed = false;
            foreach (var item in walls)
            {
                if (item["start"] == null || item["end"] == null)
                    throw new ToolFailure("У стены должны быть start и end (мм).");
                var start = ToXyz(item["start"]);
                var end = ToXyz(item["end"]);
                if (start.IsAlmostEqualTo(end)) throw new ToolFailure("Начало и конец стены совпадают.");
                WallType wallType;
                if (item["typeId"] == null && string.IsNullOrWhiteSpace(Str(item, "typeName")))
                {
                    // По умолчанию берём обычную (Basic) стену, а не первый по алфавиту витраж/составную.
                    var wallTypes = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().ToList();
                    wallType = wallTypes.Where(t => { try { return t.Kind == WallKind.Basic; } catch (Exception) { return false; } })
                        .OrderBy(t => t.Name).FirstOrDefault()
                        ?? wallTypes.OrderBy(t => t.Name).FirstOrDefault();
                    if (wallType == null) throw new ToolFailure("В модели нет типов стен.");
                    defaultTypeUsed = true;
                }
                else
                {
                    wallType = ResolveType(doc, item, typeof(WallType), allowDefault: false, what: "тип стены") as WallType;
                    if (wallType == null) throw new ToolFailure("Указанный тип не является типом стены.");
                }
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var height = Num(item, "height", 3000);
                if (height <= 0) throw new ToolFailure("Высота стены должна быть больше нуля.");
                var baseOffset = Num(item, "baseOffset", 0);
                payloadItems.Add(new JObject
                {
                    ["start"] = item["start"].DeepClone(),
                    ["end"] = item["end"].DeepClone(),
                    ["typeId"] = IdValue(wallType.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["height"] = height,
                    ["baseOffset"] = baseOffset,
                    ["structural"] = Bool(item, "structural", false),
                    ["flip"] = Bool(item, "flip", false),
                });
                lines.Add("Стена " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None) +
                    " мм, тип " + (wallType.Name ?? "") + ", уровень " + level.Name + ", высота " + height.ToString("0.###", CultureInfo.InvariantCulture) + " мм");
            }
            if (defaultTypeUsed) lines.Add("Для части стен тип не указан — взят первый доступный тип стены.");
            return Plan("Создать стены: " + payloadItems.Count, lines.Take(20), new JObject { ["walls"] = payloadItems });
        }

        private JObject ApplyCreateWalls(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["walls"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание стен", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var wall = Wall.Create(doc, Line.CreateBound(ToXyz(item["start"]), ToXyz(item["end"])),
                            MakeId((long)item["typeId"]), MakeId((long)item["levelId"]),
                            FromMm((double)item["height"]), FromMm((double)item["baseOffset"]),
                            item["flip"] != null && (bool)item["flip"], item["structural"] != null && (bool)item["structural"]);
                        if (wall != null)
                            ids.Add(IdValue(wall.Id));
                        else
                            problems.Add(new JObject { ["reason"] = "Revit не создал стену" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_floors / create_ceilings ----

        private RevitWritePlan PrepareCreateFloors(UIApplication app, JObject args, bool ceiling)
        {
            var doc = RequireDoc(app);
#if !REVIT2022_OR_LATER
            if (ceiling)
                throw new ToolFailure("Создание потолков через Revit API доступно начиная с Revit 2022. В этой версии добавь потолок вручную или используй другой элемент.");
#endif
            var arrayName = ceiling ? "ceilings" : "floors";
            var items = Objects(args, arrayName).ToList();
            if (items.Count == 0) throw new ToolFailure("Не задан список " + arrayName + ".");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var points = item["points"] as JArray;
                if (points == null || points.Count < 3) throw new ToolFailure("Контур " + (ceiling ? "потолка" : "перекрытия") + " должен содержать не менее трёх точек.");
                foreach (var p in points) ToXyz(p);
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                ElementType type = ceiling
                    ? ResolveType(doc, item, typeof(CeilingType), allowDefault: true, what: "тип потолка")
                    : ResolveType(doc, item, typeof(FloorType), allowDefault: true, what: "тип перекрытия");
                var offset = Num(item, "offset", 0);
                payloadItems.Add(new JObject
                {
                    ["points"] = points.DeepClone(),
                    ["typeId"] = IdValue(type.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["offset"] = offset,
                    ["structural"] = Bool(item, "structural", false),
                    ["ceiling"] = ceiling,
                });
                lines.Add((ceiling ? "Потолок" : "Перекрытие") + ": " + points.Count + " точек, тип " + (type.Name ?? "") + ", уровень " + level.Name + (Math.Abs(offset) > 1e-9 ? ", смещение " + offset.ToString("0.###", CultureInfo.InvariantCulture) + " мм" : ""));
            }
            return Plan((ceiling ? "Создать потолки: " : "Создать перекрытия: ") + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyCreateFloors(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["items"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание перекрытий и потолков", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var ceiling = item["ceiling"] != null && (bool)item["ceiling"];
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        var typeId = MakeId((long)item["typeId"]);
                        var offset = (double)item["offset"];
                        var points = (JArray)item["points"];
                        var z = level != null ? level.Elevation : 0.0;
                        var loop = LoopFromPoints(points, z);
                        Element created;
#if REVIT2022_OR_LATER
                        var loops = new List<CurveLoop> { loop };
                        if (ceiling)
                            created = Ceiling.Create(doc, loops, typeId, MakeId((long)item["levelId"]));
                        else
                            created = Floor.Create(doc, loops, typeId, MakeId((long)item["levelId"]));
#else
                        var curves = new CurveArray();
                        foreach (Curve c in loop)
                            curves.Append(c);
                        if (ceiling)
                            throw new ToolFailure("Создание потолков через Revit API доступно начиная с Revit 2022.");
                        var floorType = doc.GetElement(typeId) as FloorType;
                        created = doc.Create.NewFloor(curves, floorType, level, item["structural"] != null && (bool)item["structural"]);
#endif
                        if (created == null)
                        {
                            problems.Add(new JObject { ["reason"] = "Revit не создал элемент" });
                            continue;
                        }
                        if (Math.Abs(offset) > 1e-9)
                        {
                            try
                            {
                                var bip = ceiling ? BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM : BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM;
                                var p = created.get_Parameter(bip);
                                if (p != null && !p.IsReadOnly)
                                    p.Set(FromMm(offset));
                            }
                            catch (Exception)
                            {
                            }
                        }
                        ids.Add(IdValue(created.Id));
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_rooms / create_spaces ----

        private RevitWritePlan PrepareCreateRooms(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "rooms").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы помещения (rooms).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                if (item["point"] == null) throw new ToolFailure("У помещения не задана точка point (мм).");
                var p = ToXyz(item["point"]);
                payloadItems.Add(new JObject
                {
                    ["levelId"] = IdValue(level.Id),
                    ["x"] = Round(ToMm(p.X), 2),
                    ["y"] = Round(ToMm(p.Y), 2),
                    ["name"] = Str(item, "name") ?? "",
                    ["number"] = Str(item, "number") ?? "",
                });
                lines.Add("Помещение на уровне " + level.Name + " в точке " + Round(ToMm(p.X), 0) + "; " + Round(ToMm(p.Y), 0) + " мм" +
                    (string.IsNullOrEmpty(Str(item, "name")) ? "" : ", имя «" + Str(item, "name") + "»"));
            }
            return Plan("Создать помещения: " + payloadItems.Count, lines, new JObject { ["rooms"] = payloadItems });
        }

        private JObject ApplyCreateRooms(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["rooms"] as JArray) ?? new JArray();
            var created = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание помещений", () =>
            {
                foreach (JObject item in items)
                {
                    var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                    if (level == null) continue;
                    var uv = new UV(FromMm((double)item["x"]), FromMm((double)item["y"]));
                    var room = doc.Create.NewRoom(level, uv);
                    if (room == null) continue;
                    var name = (string)item["name"];
                    var number = (string)item["number"];
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        try { room.Name = name; } catch (Exception) { }
                    }
                    if (!string.IsNullOrWhiteSpace(number))
                    {
                        try { room.Number = number; } catch (Exception) { }
                    }
                    created.Add(new JObject { ["id"] = IdValue(room.Id), ["name"] = room.Name ?? "", ["number"] = room.Number ?? "" });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareCreateSpaces(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "spaces").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы пространства (spaces).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                if (item["point"] == null) throw new ToolFailure("У пространства не задана точка point (мм).");
                var p = ToXyz(item["point"]);
                payloadItems.Add(new JObject
                {
                    ["levelId"] = IdValue(level.Id),
                    ["x"] = Round(ToMm(p.X), 2),
                    ["y"] = Round(ToMm(p.Y), 2),
                    ["name"] = Str(item, "name") ?? "",
                    ["number"] = Str(item, "number") ?? "",
                });
                lines.Add("Пространство на уровне " + level.Name + " в точке " + Round(ToMm(p.X), 0) + "; " + Round(ToMm(p.Y), 0) + " мм");
            }
            return Plan("Создать пространства: " + payloadItems.Count, lines, new JObject { ["spaces"] = payloadItems });
        }

        private JObject ApplyCreateSpaces(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["spaces"] as JArray) ?? new JArray();
            var created = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание пространств", () =>
            {
                foreach (JObject item in items)
                {
                    var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                    if (level == null) continue;
                    var space = doc.Create.NewSpace(level, new UV(FromMm((double)item["x"]), FromMm((double)item["y"])));
                    if (space == null) continue;
                    var name = (string)item["name"];
                    var number = (string)item["number"];
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        try { space.Name = name; } catch (Exception) { }
                    }
                    if (!string.IsNullOrWhiteSpace(number))
                    {
                        try { space.Number = number; } catch (Exception) { }
                    }
                    created.Add(new JObject { ["id"] = IdValue(space.Id), ["name"] = space.Name ?? "", ["number"] = space.Number ?? "" });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_family_instances ----

        private static XYZ PointForLevel(Level level, JToken token)
        {
            var p = ToXyz(token);
            var hasZ = token is JObject o && o["z"] != null && o["z"].Type != JTokenType.Null;
            if (!hasZ)
                return new XYZ(p.X, p.Y, level != null ? level.Elevation : 0);
            return p;
        }

        private RevitWritePlan PrepareCreateFamilyInstances(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "instances").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы экземпляры (instances).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var symbol = ResolveType(doc, item, typeof(FamilySymbol), allowDefault: false, what: "тип семейства") as FamilySymbol;
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var mode = (Str(item, "mode", "point") ?? "point").ToLowerInvariant();
                var entry = new JObject
                {
                    ["typeId"] = IdValue(symbol.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["mode"] = mode,
                };
                if (mode == "line")
                {
                    if (item["start"] == null || item["end"] == null) throw new ToolFailure("Для mode=line нужны start и end (мм).");
                    var s = PointForLevel(level, item["start"]);
                    var e = PointForLevel(level, item["end"]);
                    if (s.IsAlmostEqualTo(e)) throw new ToolFailure("Начало и конец линейного экземпляра совпадают.");
                    entry["start"] = item["start"].DeepClone();
                    entry["end"] = item["end"].DeepClone();
                    lines.Add("Линейный экземпляр " + FamilyName(doc, symbol) + ": " + (symbol.Name ?? "") + " на уровне " + level.Name + " от " + PointJson(s).ToString(Newtonsoft.Json.Formatting.None) + " до " + PointJson(e).ToString(Newtonsoft.Json.Formatting.None));
                }
                else
                {
                    if (item["point"] == null) throw new ToolFailure("Для mode=point нужна точка point (мм).");
                    var p = PointForLevel(level, item["point"]);
                    var rotation = Num(item, "rotation", 0);
                    entry["point"] = item["point"].DeepClone();
                    entry["rotation"] = rotation;
                    lines.Add("Экземпляр " + FamilyName(doc, symbol) + ": " + (symbol.Name ?? "") + " на уровне " + level.Name + " в точке " + PointJson(p).ToString(Newtonsoft.Json.Formatting.None) + (Math.Abs(rotation) > 1e-9 ? ", поворот " + rotation.ToString("0.###", CultureInfo.InvariantCulture) + "°" : ""));
                }
                payloadItems.Add(entry);
            }
            return Plan("Разместить экземпляры семейств: " + payloadItems.Count, lines.Take(20), new JObject { ["instances"] = payloadItems });
        }

        private JObject ApplyCreateFamilyInstances(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["instances"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: размещение семейств", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var symbol = doc.GetElement(MakeId((long)item["typeId"])) as FamilySymbol;
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        if (symbol == null || level == null)
                        {
                            problems.Add(new JObject { ["reason"] = "тип или уровень не найдены" });
                            continue;
                        }
                        if (!symbol.IsActive)
                        {
                            symbol.Activate();
                            doc.Regenerate();
                        }
                        FamilyInstance instance;
                        if ((string)item["mode"] == "line")
                        {
                            var curve = Line.CreateBound(PointForLevel(level, item["start"]), PointForLevel(level, item["end"]));
                            instance = doc.Create.NewFamilyInstance(curve, symbol, level, StructuralType.NonStructural);
                        }
                        else
                        {
                            var point = PointForLevel(level, item["point"]);
                            instance = doc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural);
                            var rotation = item["rotation"] != null ? (double)item["rotation"] : 0;
                            if (instance != null && Math.Abs(rotation) > 1e-9)
                                ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateUnbound(point, XYZ.BasisZ), rotation * Math.PI / 180.0);
                        }
                        if (instance != null)
                            ids.Add(IdValue(instance.Id));
                        else
                            problems.Add(new JObject { ["reason"] = "Revit не создал экземпляр" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_structural_members ----

        private static StructuralType StructuralTypeOf(string kind)
        {
            switch (kind)
            {
                case "column": return StructuralType.Column;
                case "beam": return StructuralType.Beam;
                case "brace": return StructuralType.Brace;
                default: return StructuralType.Footing;
            }
        }

        private RevitWritePlan PrepareCreateStructuralMembers(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "members").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы элементы (members).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = (RequiredStr(item, "kind") ?? "").ToLowerInvariant();
                if (kind != "column" && kind != "beam" && kind != "brace" && kind != "foundation")
                    throw new ToolFailure("kind должен быть column, beam, brace или foundation.");
                var symbol = ResolveType(doc, item, typeof(FamilySymbol), allowDefault: false, what: "тип несущего элемента") as FamilySymbol;
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var entry = new JObject { ["kind"] = kind, ["typeId"] = IdValue(symbol.Id), ["levelId"] = IdValue(level.Id) };
                if (kind == "beam" || kind == "brace")
                {
                    if (item["start"] == null || item["end"] == null) throw new ToolFailure("Для " + kind + " нужны start и end (мм).");
                    var s = PointForLevel(level, item["start"]);
                    var e = PointForLevel(level, item["end"]);
                    entry["start"] = item["start"].DeepClone();
                    entry["end"] = item["end"].DeepClone();
                    lines.Add(kind + ": " + FamilyName(doc, symbol) + " " + (symbol.Name ?? "") + " " + PointJson(s).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(e).ToString(Newtonsoft.Json.Formatting.None));
                }
                else
                {
                    if (item["point"] == null) throw new ToolFailure("Для " + kind + " нужна точка point (мм).");
                    var p = PointForLevel(level, item["point"]);
                    entry["point"] = item["point"].DeepClone();
                    lines.Add(kind + ": " + FamilyName(doc, symbol) + " " + (symbol.Name ?? "") + " в точке " + PointJson(p).ToString(Newtonsoft.Json.Formatting.None));
                }
                payloadItems.Add(entry);
            }
            return Plan("Создать несущие элементы: " + payloadItems.Count, lines.Take(20), new JObject { ["members"] = payloadItems });
        }

        private JObject ApplyCreateStructuralMembers(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["members"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: несущие элементы", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var kind = (string)item["kind"];
                        var symbol = doc.GetElement(MakeId((long)item["typeId"])) as FamilySymbol;
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        if (symbol == null || level == null)
                        {
                            problems.Add(new JObject { ["reason"] = "тип или уровень не найдены" });
                            continue;
                        }
                        if (!symbol.IsActive)
                        {
                            symbol.Activate();
                            doc.Regenerate();
                        }
                        FamilyInstance instance;
                        var structuralType = StructuralTypeOf(kind);
                        if (kind == "beam" || kind == "brace")
                            instance = doc.Create.NewFamilyInstance(Line.CreateBound(PointForLevel(level, item["start"]), PointForLevel(level, item["end"])), symbol, level, structuralType);
                        else
                            instance = doc.Create.NewFamilyInstance(PointForLevel(level, item["point"]), symbol, level, structuralType);
                        if (instance != null) ids.Add(IdValue(instance.Id));
                        else problems.Add(new JObject { ["reason"] = "Revit не создал элемент" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_material / assign_material ----

        private RevitWritePlan PrepareCreateMaterial(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "materials").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы материалы (materials).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var name = RequiredStr(item, "name");
                var entry = new JObject
                {
                    ["name"] = name,
                    ["duplicateFrom"] = Str(item, "duplicateFrom") ?? "",
                    ["description"] = Str(item, "description") ?? "",
                };
                foreach (var key in new[] { "colorR", "colorG", "colorB", "transparency", "shininess", "smoothness" })
                {
                    var value = OptInt(item, key);
                    if (value.HasValue)
                        entry[key] = value.Value;
                }
                payloadItems.Add(entry);
                lines.Add("Материал «" + name + "»" + (string.IsNullOrWhiteSpace(Str(item, "duplicateFrom")) ? "" : " (копия «" + Str(item, "duplicateFrom") + "»)"));
            }
            return Plan("Создать материалы: " + payloadItems.Count, lines, new JObject { ["materials"] = payloadItems });
        }

        private JObject ApplyCreateMaterial(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["materials"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: материалы", () =>
            {
                foreach (JObject item in items)
                {
                    var name = (string)item["name"];
                    try
                    {
                        Material material = null;
                        var duplicateFrom = (string)item["duplicateFrom"];
                        if (!string.IsNullOrWhiteSpace(duplicateFrom))
                        {
                            var source = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                                .FirstOrDefault(m => string.Equals(m.Name, duplicateFrom, StringComparison.OrdinalIgnoreCase));
                            if (source == null)
                            {
                                problems.Add(new JObject { ["name"] = name, ["reason"] = "материал-образец «" + duplicateFrom + "» не найден" });
                                continue;
                            }
                            material = source.Duplicate(name) as Material;
                        }
                        else
                        {
                            var createdId = Material.Create(doc, name);
                            material = createdId != null && createdId != ElementId.InvalidElementId ? doc.GetElement(createdId) as Material : null;
                        }
                        if (material == null)
                        {
                            problems.Add(new JObject { ["name"] = name, ["reason"] = "Revit не создал материал" });
                            continue;
                        }
                        var r = item["colorR"] != null && item["colorR"].Type != JTokenType.Null ? (int)item["colorR"] : (int?)null;
                        var g = item["colorG"] != null && item["colorG"].Type != JTokenType.Null ? (int)item["colorG"] : (int?)null;
                        var b = item["colorB"] != null && item["colorB"].Type != JTokenType.Null ? (int)item["colorB"] : (int?)null;
                        if (r.HasValue || g.HasValue || b.HasValue)
                            material.Color = new Color((byte)(r ?? 0), (byte)(g ?? 0), (byte)(b ?? 0));
                        if (item["transparency"] != null && item["transparency"].Type != JTokenType.Null) material.Transparency = Math.Max(0, Math.Min(100, (int)item["transparency"]));
                        if (item["shininess"] != null && item["shininess"].Type != JTokenType.Null) material.Shininess = Math.Max(0, Math.Min(100, (int)item["shininess"]));
                        if (item["smoothness"] != null && item["smoothness"].Type != JTokenType.Null) material.Smoothness = Math.Max(0, Math.Min(100, (int)item["smoothness"]));
                        var description = (string)item["description"];
                        if (!string.IsNullOrWhiteSpace(description))
                        {
                            try
                            {
                                var dp = material.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
                                if (dp != null && !dp.IsReadOnly)
                                    dp.Set(description);
                            }
                            catch (Exception)
                            {
                            }
                        }
                        created.Add(new JObject { ["id"] = IdValue(material.Id), ["name"] = material.Name ?? "" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["name"] = name, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private Material ResolveMaterial(Document doc, JObject args)
        {
            var materialId = OptLong(args, "materialId");
            if (materialId.HasValue)
            {
                var byId = doc.GetElement(MakeId(materialId.Value)) as Material;
                if (byId == null) throw new ToolFailure("Материал с id " + materialId.Value + " не найден.");
                return byId;
            }
            var name = Str(args, "materialName");
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Укажи materialName или materialId.");
            var all = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().ToList();
            var exact = all.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = all.Where(m => (m.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("Материал «" + name + "» " + (partial.Count == 0 ? "не найден." : "неоднозначен: " + string.Join(", ", partial.Take(8).Select(m => m.Name))));
        }

        private RevitWritePlan PrepareAssignMaterial(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var material = ResolveMaterial(doc, args);
            var elements = ResolveElements(doc, ids, false);
            var valid = new List<Element>();
            var skipped = 0;
            foreach (var element in elements)
            {
                Parameter p = null;
                try { p = element.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM); } catch (Exception) { }
                if (p == null || p.IsReadOnly)
                {
                    skipped++;
                    continue;
                }
                valid.Add(element);
            }
            if (valid.Count == 0)
                throw new ToolFailure("Ни одному из элементов нельзя назначить материал через параметр MATERIAL_ID_PARAM (для стен и перекрытий материал задаётся слоями конструкции).");
            var lines = new List<string>
            {
                "Материал: «" + (material.Name ?? "") + "» (id " + IdValue(material.Id) + ")",
                "Будет изменено элементов: " + valid.Count,
            };
            lines.AddRange(DescribeElements(doc, valid, 5));
            if (skipped > 0) lines.Add("Пропущено (материал не назначается параметром): " + skipped);
            return Plan("Назначить материал: " + valid.Count, lines, new JObject
            {
                ["elementIds"] = ToJArray(valid.Select(e => IdValue(e.Id))),
                ["materialId"] = IdValue(material.Id),
            });
        }

        private JObject ApplyAssignMaterial(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var materialId = MakeId((long)payload["materialId"]);
            var ids = Ids(payload, "elementIds");
            var applied = 0;
            var failed = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: назначение материала", () =>
            {
                foreach (var id in ids)
                {
                    var element = doc.GetElement(MakeId(id));
                    var p = element?.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM);
                    if (p == null || p.IsReadOnly)
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        p.Set(materialId);
                        applied++;
                    }
                    catch (Exception)
                    {
                        failed++;
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied, ["failed"] = failed };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- set_element_phase ----

        private RevitWritePlan PrepareSetElementPhase(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var phaseText = RequiredStr(args, "phase");
            var kind = (Str(args, "kind", "created") ?? "created").ToLowerInvariant();
            if (kind != "created" && kind != "demolished")
                throw new ToolFailure("kind должен быть created или demolished.");
            Phase phase = null;
            var clear = kind == "demolished" && (string.Equals(phaseText, "нет", StringComparison.OrdinalIgnoreCase) || string.Equals(phaseText, "none", StringComparison.OrdinalIgnoreCase) || phaseText == "-");
            if (!clear)
                phase = ResolvePhase(doc, phaseText);
            var bip = kind == "created" ? BuiltInParameter.PHASE_CREATED : BuiltInParameter.PHASE_DEMOLISHED;
            var elements = ResolveElements(doc, ids, false);
            var valid = new List<Element>();
            foreach (var element in elements)
            {
                Parameter p = null;
                try { p = element.get_Parameter(bip); } catch (Exception) { }
                if (p == null || p.IsReadOnly)
                    continue;
                valid.Add(element);
            }
            if (valid.Count == 0)
                throw new ToolFailure("Ни одному из элементов нельзя изменить фазу (" + (kind == "created" ? "создания" : "сноса") + ").");
            var lines = new List<string>
            {
                "Фаза " + (kind == "created" ? "создания" : "сноса") + ": " + (clear ? "очистить" : (phase.Name ?? "")),
                "Элементов: " + valid.Count,
            };
            lines.AddRange(DescribeElements(doc, valid, 5));
            return Plan("Установить фазу элементов: " + valid.Count, lines, new JObject
            {
                ["elementIds"] = ToJArray(valid.Select(e => IdValue(e.Id))),
                ["phaseId"] = clear ? -1L : IdValue(phase.Id),
                ["clear"] = clear,
                ["kind"] = kind,
            });
        }

        private JObject ApplySetElementPhase(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var kind = (string)payload["kind"];
            var clear = payload["clear"] != null && (bool)payload["clear"];
            var phaseId = clear ? ElementId.InvalidElementId : MakeId((long)payload["phaseId"]);
            var bip = kind == "created" ? BuiltInParameter.PHASE_CREATED : BuiltInParameter.PHASE_DEMOLISHED;
            var ids = Ids(payload, "elementIds");
            var applied = 0;
            var failed = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: фаза элементов", () =>
            {
                foreach (var id in ids)
                {
                    var p = doc.GetElement(MakeId(id))?.get_Parameter(bip);
                    if (p == null || p.IsReadOnly)
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        p.Set(phaseId);
                        applied++;
                    }
                    catch (Exception)
                    {
                        failed++;
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied, ["failed"] = failed };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_groups ----

        private RevitWritePlan PrepareManageGroups(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action == "create")
            {
                var ids = RequiredIds(args);
                var elements = ResolveElements(doc, ids, true);
                if (elements.Count < 1) throw new ToolFailure("Нужен хотя бы один элемент для группы.");
                var name = Str(args, "name");
                var lines = new List<string> { "Создать группу" + (string.IsNullOrWhiteSpace(name) ? "" : " «" + name + "»") + ": элементов " + elements.Count };
                lines.AddRange(DescribeElements(doc, elements, 5));
                return Plan("Создать группу из " + elements.Count + " элементов", lines, new JObject
                {
                    ["action"] = "create",
                    ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
                    ["name"] = name ?? "",
                });
            }
            if (action == "ungroup")
            {
                Group group = null;
                var groupId = OptLong(args, "groupId");
                if (groupId.HasValue)
                    group = doc.GetElement(MakeId(groupId.Value)) as Group;
                var groupName = Str(args, "groupName");
                if (group == null && !string.IsNullOrWhiteSpace(groupName))
                {
                    group = new FilteredElementCollector(doc).OfClass(typeof(Group)).Cast<Group>()
                        .FirstOrDefault(g => string.Equals(g.GroupType?.Name, groupName, StringComparison.OrdinalIgnoreCase) || string.Equals(SafeElementName(g), groupName, StringComparison.OrdinalIgnoreCase));
                }
                if (group == null)
                    throw new ToolFailure("Группа не найдена: укажи groupId (ElementId экземпляра группы) или groupName.");
                return Plan("Разгруппировать группу", new[]
                {
                    "Группа: " + DescribeElement(doc, group) + (group.GroupType != null ? " (тип «" + group.GroupType.Name + "»)" : ""),
                    "Элементы группы станут отдельными элементами модели.",
                }, new JObject { ["action"] = "ungroup", ["groupId"] = IdValue(group.Id) });
            }
            throw new ToolFailure("action должен быть create или ungroup.");
        }

        private JObject ApplyManageGroups(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: группы", () =>
            {
                if (action == "create")
                {
                    var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
                    var group = doc.Create.NewGroup(ids);
                    if (group != null)
                    {
                        var name = (string)payload["name"];
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            try { group.GroupType.Name = name; } catch (Exception) { }
                        }
                        result["groupId"] = IdValue(group.Id);
                        if (group.GroupType != null)
                            result["groupTypeId"] = IdValue(group.GroupType.Id);
                    }
                    else
                        throw new ToolFailure("Revit не создал группу из указанных элементов.");
                }
                else
                {
                    var group = doc.GetElement(MakeId((long)payload["groupId"])) as Group;
                    if (group == null)
                        throw new ToolFailure("Группа не найдена.");
                    var members = group.UngroupMembers();
                    if (members != null)
                        result["memberIds"] = ToJArray(members.Select(IdValue));
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_join ----

        private RevitWritePlan PrepareManageJoin(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "join" && action != "unjoin") throw new ToolFailure("action должен быть join или unjoin.");
            var ids = RequiredIds(args);
            if (ids.Count < 2) throw new ToolFailure("Для соединения нужно не менее двух элементов в elementIds.");
            var elements = ResolveElements(doc, ids, true);
            var lines = new List<string>
            {
                (action == "join" ? "Соединить геометрию" : "Разъединить геометрию") + ": элементов " + elements.Count,
                "Первый элемент соединяется с каждым следующим.",
            };
            lines.AddRange(DescribeElements(doc, elements, 5));
            return Plan((action == "join" ? "Соединить элементы: " : "Разъединить элементы: ") + elements.Count, lines, new JObject
            {
                ["action"] = action,
                ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
            });
        }

        private JObject ApplyManageJoin(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var ids = Ids(payload, "elementIds");
            var applied = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: соединение геометрии", () =>
            {
                var first = doc.GetElement(MakeId(ids[0]));
                if (first == null) throw new ToolFailure("Первый элемент не найден.");
                for (var i = 1; i < ids.Count; i++)
                {
                    var other = doc.GetElement(MakeId(ids[i]));
                    if (other == null)
                    {
                        problems.Add(new JObject { ["elementId"] = ids[i], ["reason"] = "элемент не найден" });
                        continue;
                    }
                    try
                    {
                        if (action == "join")
                            JoinGeometryUtils.JoinGeometry(doc, first, other);
                        else
                            JoinGeometryUtils.UnjoinGeometry(doc, first, other);
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = ids[i], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied > 0, ["joined"] = applied, ["failed"] = problems.Count };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}

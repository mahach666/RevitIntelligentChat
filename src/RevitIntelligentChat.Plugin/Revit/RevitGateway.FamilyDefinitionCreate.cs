using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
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
        [ThreadStatic]
        private static List<string> _defCreateActiveProblems;

        private static void DefCreateNote(Exception ex, string context)
        {
            var list = _defCreateActiveProblems;
            if (list == null) return;
            var message = context + ": " + (ex != null ? ex.Message : "unknown error");
            if (list.Count < 200 && !list.Contains(message)) list.Add(message);
        }

        private static XYZ DefDir(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            var x = token["x"] != null ? token["x"].Value<double>() : 0.0;
            var y = token["y"] != null ? token["y"].Value<double>() : 0.0;
            var z = token["z"] != null ? token["z"].Value<double>() : 0.0;
            return new XYZ(x, y, z);
        }

        private static Plane DefPlaneFromJson(JObject planeJson)
        {
            if (planeJson == null) return null;
            var origin = ToXyz(planeJson["origin"]);
            var xDir = DefDir(planeJson["xDir"]);
            var yDir = DefDir(planeJson["yDir"]);
            var normal = DefDir(planeJson["normal"]);
            if (xDir != null && yDir != null && xDir.GetLength() > 1e-12 && yDir.GetLength() > 1e-12)
                return Plane.CreateByOriginAndBasis(origin, xDir.Normalize(), yDir.Normalize());
            if (normal != null && normal.GetLength() > 1e-12)
                return Plane.CreateByNormalAndOrigin(normal.Normalize(), origin);
            throw new ToolFailure("Definition plane has neither basis vectors nor a normal.");
        }

        private static JObject DefPlaneJsonForCurve(JObject cJson)
        {
            if (cJson == null) return null;
            var existing = cJson["plane"] as JObject;
            if (existing != null) return existing;
            var c = cJson["curve"] as JObject;
            if (c == null) return null;
            var type = ((string)c["type"] ?? "").ToLowerInvariant();
            JObject plane = null;
            if (type == "line")
            {
                var p0 = ToXyz(c["p0"]);
                var p1 = ToXyz(c["p1"]);
                var dir = p1 - p0;
                if (dir.GetLength() < 1e-12) return null;
                dir = dir.Normalize();
                var hint = Math.Abs(dir.DotProduct(XYZ.BasisZ)) < 0.9 ? XYZ.BasisZ : XYZ.BasisX;
                var normal = (hint - dir * dir.DotProduct(hint)).Normalize();
                var yDir = normal.CrossProduct(dir).Normalize();
                plane = new JObject
                {
                    ["origin"] = DefPoint(p0),
                    ["normal"] = DefVector(dir.CrossProduct(yDir).Normalize()),
                    ["xDir"] = DefVector(dir),
                    ["yDir"] = DefVector(yDir),
                };
            }
            else if (type == "arc" || type == "ellipse")
            {
                var center = ToXyz(c["center"] ?? c["p0"]);
                var xDir = DefDir(c["xDir"]);
                var yDir = DefDir(c["yDir"]);
                if (xDir == null || yDir == null)
                {
                    var p0 = ToXyz(c["p0"]);
                    var p1 = ToXyz(c["p1"]);
                    var mid = ToXyz(c["mid"]);
                    try { plane = DefPlane(Plane.CreateByThreePoints(p0, mid, p1)); } catch (Exception defEx) { DefCreateNote(defEx, "DefPlaneJsonForCurve"); }
                }
                else
                {
                    var n = xDir.CrossProduct(yDir).Normalize();
                    plane = new JObject
                    {
                        ["origin"] = DefPoint(center),
                        ["normal"] = DefVector(n),
                        ["xDir"] = DefVector(xDir.Normalize()),
                        ["yDir"] = DefVector(yDir.Normalize()),
                    };
                }
            }
            else if (type == "hermite" || type == "nurb" || type == "polyline")
            {
                var arr = c["controlPoints"] as JArray ?? c["points"] as JArray;
                if (arr != null)
                {
                    var pts = arr.OfType<JObject>().Select(t => ToXyz(t)).ToList();
                    for (int i = 1; i + 1 < pts.Count; i++)
                    {
                        var n = (pts[i] - pts[0]).CrossProduct(pts[i + 1] - pts[0]);
                        if (n.GetLength() < 1e-9) continue;
                        var xDir = (pts[i] - pts[0]).Normalize();
                        var normal = n.Normalize();
                        var yDir = normal.CrossProduct(xDir).Normalize();
                        plane = new JObject
                        {
                            ["origin"] = DefPoint(pts[0]),
                            ["normal"] = DefVector(xDir.CrossProduct(yDir).Normalize()),
                            ["xDir"] = DefVector(xDir),
                            ["yDir"] = DefVector(yDir),
                        };
                        break;
                    }
                }
            }
            if (plane == null)
            {
                plane = new JObject
                {
                    ["origin"] = DefPoint(XYZ.Zero),
                    ["normal"] = DefVector(XYZ.BasisZ),
                    ["xDir"] = DefVector(XYZ.BasisX),
                    ["yDir"] = DefVector(XYZ.BasisY),
                };
            }
            return plane;
        }

        private static void AppendDefCurve(CurveArray target, JObject c)
        {
            if (c == null || target == null) return;
            var type = ((string)c["type"] ?? "").ToLowerInvariant();
            if (type == "arc" && c["cyclic"] != null && (bool)c["cyclic"])
            {
                var center = ToXyz(c["center"]);
                var radius = FromMm((double)c["radius"]);
                var xDir = DefDir(c["xDir"]).Normalize();
                var yDir = DefDir(c["yDir"]).Normalize();
                var start = (double)c["start"];
                var end = (double)c["end"];
                if (end - start >= Math.PI * 2 - 1e-7)
                {
                    var mid = start + Math.PI;
                    target.Append(Arc.Create(center, radius, start, mid, xDir, yDir));
                    target.Append(Arc.Create(center, radius, mid, end, xDir, yDir));
                    return;
                }
                target.Append(Arc.Create(center, radius, start, end, xDir, yDir));
                return;
            }
            var curve = DefCurveToCurve(c);
            if (curve != null) target.Append(curve);
        }

        private static List<Curve> DefCurvesForElements(JObject c)
        {
            var arr = new CurveArray();
            AppendDefCurve(arr, c);
            var list = new List<Curve>();
            foreach (Curve curve in arr) list.Add(curve);
            return list;
        }

        private static SketchPlane DefFindExistingSketchPlane(Document doc, Plane plane)
        {
            if (doc == null || plane == null) return null;
            try
            {
                foreach (SketchPlane sp in new FilteredElementCollector(doc).OfClass(typeof(SketchPlane)).Cast<SketchPlane>())
                {
                    try
                    {
                        var pl = sp.GetPlane();
                        if (pl == null) continue;
                        if (Math.Abs(pl.Normal.DotProduct(plane.Normal)) > 0.999 && pl.Origin.DistanceTo(plane.Origin) < 1e-3)
                            return sp;
                    }
                    catch (Exception defEx) { DefCreateNote(defEx, "DefFindExistingSketchPlane"); }
                }
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefFindExistingSketchPlane"); }
            return null;
        }

        private static Curve DefCurveToCurve(JObject c)
        {
            if (c == null) return null;
            var type = ((string)c["type"] ?? "").ToLowerInvariant();
            if (type == "line")
                return Line.CreateBound(ToXyz(c["p0"]), ToXyz(c["p1"]));
            if (type == "arc")
            {
                if (c["cyclic"] != null && (bool)c["cyclic"])
                {
                    var center = ToXyz(c["center"]);
                    var radius = FromMm((double)c["radius"]);
                    var xDir = DefDir(c["xDir"]).Normalize();
                    var yDir = DefDir(c["yDir"]).Normalize();
                    var start = (double)c["start"];
                    var end = (double)c["end"];
                    return Arc.Create(center, radius, start, end, xDir, yDir);
                }
                return Arc.Create(ToXyz(c["p0"]), ToXyz(c["p1"]), ToXyz(c["mid"]));
            }
            if (type == "ellipse")
            {
                return Ellipse.CreateCurve(ToXyz(c["center"]), FromMm((double)c["radiusX"]), FromMm((double)c["radiusY"]),
                    DefDir(c["xDir"]).Normalize(), DefDir(c["yDir"]).Normalize(), (double)c["start"], (double)c["end"]);
            }
            if (type == "hermite")
            {
                var pts = new List<XYZ>();
                foreach (var t in (JArray)c["controlPoints"]) pts.Add(ToXyz(t));
                var periodic = c["periodic"] != null && (bool)c["periodic"];
                return HermiteSpline.Create(pts, periodic);
            }
            if (type == "nurb")
            {
                var pts = new List<XYZ>();
                var weights = new List<double>();
                foreach (var t in (JArray)c["controlPoints"]) pts.Add(ToXyz(t));
                var wArr = c["weights"] as JArray;
                if (wArr != null) foreach (var t in wArr) weights.Add((double)t);
                if (weights.Count == pts.Count && weights.Count > 0)
                    return NurbSpline.CreateCurve(pts, weights);
                return HermiteSpline.Create(pts, false);
            }
            if (type == "polyline")
            {
                var pts = new List<XYZ>();
                foreach (var t in (JArray)c["points"]) pts.Add(ToXyz(t));
                if (pts.Count >= 2)
                    return Line.CreateBound(pts[0], pts[pts.Count - 1]);
                throw new ToolFailure("Polyline curve has fewer than two points.");
            }
            throw new ToolFailure("Unsupported curve type: " + type);
        }

        private static CurveArray DefCurveArrayToCurves(JArray curves)
        {
            var arr = new CurveArray();
            if (curves == null) return arr;
            foreach (JObject c in curves.OfType<JObject>())
                AppendDefCurve(arr, c);
            return arr;
        }

        private static CurveArrArray DefLoopsToCurveArrArray(JArray loops)
        {
            var arr = new CurveArrArray();
            if (loops == null) return arr;
            foreach (JArray loop in loops.OfType<JArray>())
            {
                var ca = DefCurveArrayToCurves(loop);
                if (ca.Size > 0) arr.Append(ca);
            }
            return arr;
        }

        private static CurveArrArray TranslateLoops(CurveArrArray loops, XYZ offset)
        {
            if (loops == null || offset == null || offset.GetLength() < 1e-12)
                return loops;
            var transform = Transform.CreateTranslation(offset);
            var result = new CurveArrArray();
            foreach (CurveArray loop in loops)
            {
                var newLoop = new CurveArray();
                foreach (Curve c in loop)
                    newLoop.Append(c.CreateTransformed(transform));
                result.Append(newLoop);
            }
            return result;
        }

        private static Transform PlaneToPlaneTransform(Plane from, Plane to)
        {
            var fromBasis = Transform.Identity;
            fromBasis.Origin = from.Origin;
            fromBasis.BasisX = from.XVec;
            fromBasis.BasisY = from.YVec;
            fromBasis.BasisZ = from.Normal;
            var toBasis = Transform.Identity;
            toBasis.Origin = to.Origin;
            toBasis.BasisX = to.XVec;
            toBasis.BasisY = to.YVec;
            toBasis.BasisZ = to.Normal;
            return fromBasis * toBasis.Inverse;
        }

        private static bool DefLoopsAreDisjoint(CurveArrArray loops)
        {
            if (loops == null || loops.Size < 2) return false;
            var boxes = new List<double[]>();
            foreach (CurveArray loop in loops)
            {
                double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
                foreach (Curve c in loop)
                {
                    IEnumerable<XYZ> pts = null;
                    try { pts = c.Tessellate(); } catch (Exception defEx) { DefCreateNote(defEx, "DefLoopsAreDisjoint"); }
                    if (pts == null)
                    {
                        try { pts = new[] { c.GetEndPoint(0), c.Evaluate(0.5, true), c.GetEndPoint(1) }; } catch (Exception defEx) { DefCreateNote(defEx, "DefLoopsAreDisjoint"); pts = new XYZ[0]; }
                    }
                    foreach (var p in pts)
                    {
                        if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y; if (p.Z < minZ) minZ = p.Z;
                        if (p.X > maxX) maxX = p.X; if (p.Y > maxY) maxY = p.Y; if (p.Z > maxZ) maxZ = p.Z;
                    }
                }
                if (minX > maxX) return false;
                boxes.Add(new[] { minX, minY, minZ, maxX, maxY, maxZ });
            }
            const double eps = 1e-6;
            for (int i = 0; i < boxes.Count; i++)
            {
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    var a = boxes[i]; var b = boxes[j];
                    bool disjoint = a[3] < b[0] - eps || b[3] < a[0] - eps
                        || a[4] < b[1] - eps || b[4] < a[1] - eps
                        || a[5] < b[2] - eps || b[5] < a[2] - eps;
                    if (!disjoint) return false;
                }
            }
            return true;
        }

        private static CurveArrArray TransformLoops(CurveArrArray loops, Plane from, Plane to)
        {
            if (loops == null || from == null || to == null) return loops;
            var xf = PlaneToPlaneTransform(from, to);
            var result = new CurveArrArray();
            foreach (CurveArray loop in loops)
            {
                var ca = new CurveArray();
                foreach (Curve c in loop) ca.Append(c.CreateTransformed(xf));
                result.Append(ca);
            }
            return result;
        }

        private static CurveArray TranslateCurveArray(CurveArray curveArray, XYZ offset)
        {
            if (curveArray == null || offset == null || offset.GetLength() < 1e-12)
                return curveArray;
            var transform = Transform.CreateTranslation(offset);
            var result = new CurveArray();
            foreach (Curve c in curveArray)
                result.Append(c.CreateTransformed(transform));
            return result;
        }

        private static bool DefViewSupportsDetail(View v)
        {
            if (v == null || v.IsTemplate) return false;
            switch (v.ViewType)
            {
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                case ViewType.AreaPlan:
                case ViewType.Section:
                case ViewType.Detail:
                    return true;
                default:
                    return false;
            }
        }

        private static View DefActiveView(Document doc)
        {
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(v => v != null && !v.IsTemplate && v.ViewType != ViewType.ProjectBrowser).ToList();
            var active = doc.ActiveView;
            if (active != null && !active.IsTemplate && active.ViewType != ViewType.ProjectBrowser && DefViewSupportsDetail(active)) return active;
            var plan = views.FirstOrDefault(v => DefViewSupportsDetail(v) && v is ViewPlan);
            if (plan != null) return plan;
            var detail = views.FirstOrDefault(DefViewSupportsDetail);
            if (detail != null) return detail;
            var sheet = views.FirstOrDefault(v => v.ViewType == ViewType.DrawingSheet);
            if (sheet != null) return sheet;
            if (active != null && !active.IsTemplate && active.ViewType != ViewType.ProjectBrowser) return active;
            return views.FirstOrDefault();
        }

        private static string DefParameterSpecForCreate(FamilyParameter fp)
        {
            return DefParameterSpec(fp);
        }

        private static FamilyParameter FindFamilyParameter(FamilyManager fm, string name)
        {
            if (fm == null || string.IsNullOrEmpty(name)) return null;
            try
            {
                foreach (FamilyParameter fp in fm.Parameters)
                    if (fp != null && fp.Definition != null && string.Equals(fp.Definition.Name ?? "", name, StringComparison.OrdinalIgnoreCase))
                        return fp;
            }
            catch (Exception defEx) { DefCreateNote(defEx, "FindFamilyParameter"); }
            return null;
        }

        private static FamilyType FindFamilyType(FamilyManager fm, string name)
        {
            if (fm == null) return null;
            try
            {
                foreach (FamilyType ft in fm.Types)
                    if (ft != null && string.Equals(ft.Name ?? "", name, StringComparison.OrdinalIgnoreCase))
                        return ft;
            }
            catch (Exception defEx) { DefCreateNote(defEx, "FindFamilyType"); }
            return null;
        }

        private static BuiltInCategory? ResolveDefinitionBuiltInCategory(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return null;
            var token = spec;
            var colon = token.IndexOf(':');
            if (colon >= 0) token = token.Substring(colon + 1);
            var dash = token.IndexOf('-');
            if (dash > 0) token = token.Substring(0, dash);
            token = token.Trim().ToLowerInvariant();
            if (token == "doors") return BuiltInCategory.OST_Doors;
            if (token == "windows") return BuiltInCategory.OST_Windows;
            if (token == "entourage") return BuiltInCategory.OST_Entourage;
            var wanted = "OST_" + token;
            foreach (var value in Enum.GetValues(typeof(BuiltInCategory)))
            {
                var name = value.ToString() ?? "";
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name.Replace("_", ""), "OST" + token, StringComparison.OrdinalIgnoreCase))
                    return (BuiltInCategory)value;
            }
            return null;
        }

        private string DefCreateDummyCategoryFamilyFile(UIApplication app, BuiltInCategory bic)
        {
            var token = bic.ToString().Replace("OST_", "");
            string placement = null;
            if (string.Equals(token, "Doors", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "Windows", StringComparison.OrdinalIgnoreCase))
                placement = "OneLevelBasedHosted";
            else if (string.Equals(token, "Entourage", StringComparison.OrdinalIgnoreCase))
                placement = "OneLevelBased";
            else if (string.Equals(token, "GenericAnnotation", StringComparison.OrdinalIgnoreCase))
                placement = "ViewBased";
            string relative;
            var template = placement != null && RevitFamilyTemplateCatalog.TryGetExact((long)(int)bic, placement, out relative)
                ? ResolveFamilyTemplateFromMap(app, relative)
                : null;
            if (template == null && placement != null)
                template = ResolveGenericTemplateForPlacement(app, placement);
            if (template == null)
                template = ResolveGenericTemplateForPlacement(app, "");
            if (template == null)
                throw new ToolFailure("A family template was not found for category placeholder " + bic + ".");
            var dir = Path.Combine(Path.GetTempPath(), "RevitIntelligentChat");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "cat_" + Guid.NewGuid().ToString("N") + ".rfa");
            Document d = null;
            try
            {
                d = app.Application.NewFamilyDocument(template);
                if (d == null) throw new ToolFailure("Could not open a family template for a category placeholder.");
                List<string> w;
                InTransaction(d, "RevitIntelligentChat: category placeholder", () =>
                {
                    var fm = d.FamilyManager;
                    var wanted = MakeId((long)(int)bic);
                    if (d.OwnerFamily.FamilyCategory == null || IdValue(d.OwnerFamily.FamilyCategory.Id) != IdValue(wanted))
                        d.OwnerFamily.FamilyCategoryId = wanted;
                    if (fm.CurrentType == null) fm.NewType("Placeholder");
                    return 0;
                }, out w);
                d.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true });
                d.Close(false);
                d = null;
                return path;
            }
            catch (Exception)
            {
                if (d != null) { try { d.Close(false); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateDummyCategoryFamilyFile"); } }
                try { if (File.Exists(path)) File.Delete(path); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateDummyCategoryFamilyFile"); }
                throw;
            }
        }

        private static Category ResolveDefinitionCategory(Document doc, string spec)
        {
            if (doc == null || string.IsNullOrWhiteSpace(spec)) return null;
            var token = spec;
            var colon = token.IndexOf(':');
            if (colon >= 0) token = token.Substring(colon + 1);
            var dash = token.IndexOf('-');
            if (dash > 0) token = token.Substring(0, dash);
            token = token.Trim().ToLowerInvariant();
            if (token.Length == 0) return null;
            try
            {
                var map = new Dictionary<string, BuiltInCategory>(StringComparer.OrdinalIgnoreCase)
                {
                    { "doors", BuiltInCategory.OST_Doors },
                    { "windows", BuiltInCategory.OST_Windows },
                    { "entourage", BuiltInCategory.OST_Entourage },
                };
                BuiltInCategory bic;
                if (map.TryGetValue(token, out bic))
                {
                    var cat = Category.GetCategory(doc, bic);
                    if (cat != null) return cat;
                }
                var wanted = "OST_" + token;
                foreach (var value in Enum.GetValues(typeof(BuiltInCategory)))
                {
                    var name = value.ToString() ?? "";
                    if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name.Replace("_", ""), "OST" + token, StringComparison.OrdinalIgnoreCase))
                    {
                        var cat = Category.GetCategory(doc, (BuiltInCategory)value);
                        if (cat != null) return cat;
                    }
                }
            }
            catch (Exception defEx) { DefCreateNote(defEx, "ResolveDefinitionCategory"); }
            return null;
        }

#if !REVIT2022_OR_LATER
        private static ParameterType LegacyParameterTypeForSpec(string spec, string storage)
        {
            var s = (spec ?? "").ToLowerInvariant();
            if (s.Contains("length") || s.Contains("ductsize") || s.Contains("pipesize") || s.Contains("pipedi"))
                return ParameterType.Length;
            if (s.Contains("area")) return ParameterType.Area;
            if (s.Contains("volume")) return ParameterType.Volume;
            if (s.Contains("angle")) return ParameterType.Angle;
            if (s.Contains("number") || s.Contains("factor") || s.Contains("coefficient") || s.Contains("power"))
                return ParameterType.Number;
            if (s.Contains("integer") || s.Contains("int64") || s.Contains("numberofpoles"))
                return ParameterType.Integer;
            if (s.Contains("bool")) return ParameterType.YesNo;
            if (s.Contains("string") || s.Contains("url")) return ParameterType.Text;
            ParameterType parsed;
            if (!string.IsNullOrWhiteSpace(spec) && Enum.TryParse(spec, true, out parsed) && parsed != ParameterType.Invalid)
                return parsed;
            if (string.Equals(storage, "Integer", StringComparison.OrdinalIgnoreCase)) return ParameterType.Integer;
            if (string.Equals(storage, "Double", StringComparison.OrdinalIgnoreCase)) return ParameterType.Number;
            return ParameterType.Text;
        }
#endif

#if REVIT2022_OR_LATER
        private static ForgeTypeId FamilySpecTypeIdForDefinition(string spec, string storage)
        {
            var s = (spec ?? "").ToLowerInvariant();
            if (s.Contains("string") || s.Contains("url")) return SpecTypeId.String.Text;
            if (s.Contains("bool")) return SpecTypeId.Boolean.YesNo;
            if (s.Contains("int64") || s.Contains("integer") || s.Contains("numberofpoles")) return SpecTypeId.Int.Integer;
            if (s.Contains("length") || s.Contains("ductsize") || s.Contains("pipesize") || s.Contains("sectiondimension")
                || s.Contains("bardiameter") || s.Contains("reinforcementlength") || s.Contains("displacement")) return SpecTypeId.Length;
            if (s.Contains("area")) return SpecTypeId.Area;
            if (s.Contains("volume")) return SpecTypeId.Volume;
            if (s.Contains("angle")) return SpecTypeId.Angle;
            if (s.Contains("power")) return SpecTypeId.ElectricalPower;
            if (s.Contains("pressure")) return SpecTypeId.HvacPressure;
            if (s.Contains("airflow")) return SpecTypeId.AirFlow;
            if (s.Contains("url")) return SpecTypeId.String.Url;
            if (string.Equals(storage, "Integer", StringComparison.OrdinalIgnoreCase)) return SpecTypeId.Int.Integer;
            if (string.Equals(storage, "Double", StringComparison.OrdinalIgnoreCase)) return SpecTypeId.Number;
            if (string.Equals(storage, "String", StringComparison.OrdinalIgnoreCase)) return SpecTypeId.String.Text;
            return SpecTypeId.String.Text;
        }
#endif

        private static FamilyParameter AddDefinitionParameter(FamilyManager fm, Document doc, JObject p, List<string> problems)
        {
            var name = (string)p["name"] ?? "";
            if (name.Length == 0) return null;
            var spec = (string)p["spec"] ?? "";
            var group = (string)p["group"] ?? "";
            var storage = (string)p["storage"] ?? "String";
            var isInstance = p["isInstance"] != null && (bool)p["isInstance"];
            var isCategorySpec = spec.IndexOf("autodesk.revit.category.family:", StringComparison.OrdinalIgnoreCase) >= 0;
#if REVIT2022_OR_LATER
            ForgeTypeId groupId;
            try
            {
                groupId = string.IsNullOrWhiteSpace(group) ? GroupTypeId.Data : new ForgeTypeId(group);
            }
            catch (Exception defEx)
            {
                DefCreateNote(defEx, "AddDefinitionParameter group");
                groupId = GroupTypeId.Data;
            }
            if (isCategorySpec)
            {
                var category = ResolveDefinitionCategory(doc, spec);
                if (category == null) throw new ToolFailure("Category parameter spec <" + spec + "> could not be resolved.");
                return fm.AddParameter(name, groupId, category, isInstance);
            }
            ForgeTypeId specId;
            try
            {
                specId = string.IsNullOrWhiteSpace(spec) ? SpecTypeId.String.Text : new ForgeTypeId(spec);
            }
            catch (Exception defEx)
            {
                DefCreateNote(defEx, "AddDefinitionParameter spec");
                specId = FamilySpecTypeId(storage == "Double" ? "Number" : spec);
            }
            try
            {
                return fm.AddParameter(name, groupId, specId, isInstance);
            }
            catch (Exception ex)
            {
                if (ex.Message.IndexOf("spec", StringComparison.OrdinalIgnoreCase) < 0) throw;
                var fallback = FamilySpecTypeIdForDefinition(spec, storage);
                return fm.AddParameter(name, groupId, fallback, isInstance);
            }
#else
            ParameterType ptype = LegacyParameterTypeForSpec(spec, storage);
            BuiltInParameterGroup pgroup;
            if (string.IsNullOrWhiteSpace(group) || !Enum.TryParse(group, true, out pgroup))
                pgroup = BuiltInParameterGroup.PG_DATA;
            if (isCategorySpec)
            {
                var category = ResolveDefinitionCategory(doc, spec);
                if (category == null) throw new ToolFailure("Category parameter spec <" + spec + "> could not be resolved.");
                return fm.AddParameter(name, pgroup, category, isInstance);
            }
            return fm.AddParameter(name, pgroup, ptype, isInstance);
#endif
        }
        private static string DefElementKey(Element e)
        {
            if (e == null) return "";
            try
            {
                var n = e.Name ?? "";
                if (n.Length == 0 && e is ElementType et) n = et.Name ?? "";
                return n.Trim();
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefElementKey"); return ""; }
        }

        private static ElementId DefResolveElementIdByName(Document doc, string name, string spec)
        {
            if (doc == null || string.IsNullOrWhiteSpace(name)) return null;
            var wanted = name.Trim();
            var s = (spec ?? "").ToLowerInvariant();
            try
            {
                if (s.Contains("material"))
                {
                    foreach (Material m in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>())
                        if (string.Equals(m.Name ?? "", wanted, StringComparison.OrdinalIgnoreCase)) return m.Id;
                    // Create the material in the family document if it does not exist yet.
                    var matId = Material.Create(doc, wanted);
                    if (matId != null && IdValue(matId) >= 0) return matId;
                }
                foreach (Element e in new FilteredElementCollector(doc).WhereElementIsElementType().Cast<Element>())
                {
                    if (string.Equals(DefElementKey(e), wanted, StringComparison.OrdinalIgnoreCase)) return e.Id;
                }
                foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType().Cast<Element>())
                {
                    if (string.Equals(DefElementKey(e), wanted, StringComparison.OrdinalIgnoreCase)) return e.Id;
                }
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefResolveElementIdByName"); }
            return null;
        }

        private static void SetFamilyRawValue(FamilyManager fm, FamilyParameter fp, JToken value, Document doc = null, string valueName = null)
        {
            if (fp == null || value == null || value.Type == JTokenType.Null) return;
            if (fp.IsReadOnly) return;
            if (fp.StorageType == StorageType.ElementId)
            {
                ElementId resolved = null;
                if (!string.IsNullOrWhiteSpace(valueName) && doc != null)
                {
                    resolved = DefResolveElementIdByName(doc, valueName, DefParameterSpec(fp));
                    // Never fall back to the source document's raw ElementId when a descriptive name is known
                    // but not present in the new family; ids are document-local and may denote a wrong element kind.
                }
                else if (doc != null)
                {
                    long rawId;
                    if (long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out rawId) && rawId > 0)
                    {
                        try { if (doc.GetElement(MakeId(rawId)) != null) resolved = MakeId(rawId); } catch (Exception defEx) { DefCreateNote(defEx, "SetFamilyRawValue"); }
                    }
                }
                if (resolved != null) fm.Set(fp, resolved);
                return;
            }
            switch (fp.StorageType)
            {
                case StorageType.Double:
                    if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float)
                        fm.Set(fp, value.Value<double>());
                    else
                    {
                        double d;
                        if (double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                            fm.Set(fp, d);
                    }
                    break;
                case StorageType.Integer:
                    if (value.Type == JTokenType.Integer) fm.Set(fp, value.Value<int>());
                    else if (value.Type == JTokenType.Boolean) fm.Set(fp, value.Value<bool>() ? 1 : 0);
                    else if (value.Type == JTokenType.Float) fm.Set(fp, (int)Math.Round(value.Value<double>()));
                    else { int i; if (int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) fm.Set(fp, i); }
                    break;
                case StorageType.String:
                    fm.Set(fp, value.Type == JTokenType.String ? (string)value : value.ToString());
                    break;

            }
        }

        private static bool TryDefTransaction(Document doc, string name, Action body, List<string> warnings, List<string> problems, string label)
        {
            try
            {
                List<string> w;
                InTransaction(doc, name, () => { body(); return 0; }, out w);
                if (w != null)
                    foreach (var x in w.Take(20))
                        if (!warnings.Contains(x)) warnings.Add(x);
                return true;
            }
            catch (Exception ex)
            {
                problems.Add(label + ": " + ex.Message);
                return false;
            }
        }

        private static bool DefCurvesMatch(Curve a, Curve b, out double score)
        {
            score = double.MaxValue;
            if (a == null || b == null) return false;
            try
            {
                if (Math.Abs(a.Length - b.Length) > 1e-3) return false;
                var ap0 = a.GetEndPoint(0); var ap1 = a.GetEndPoint(1);
                var bp0 = b.GetEndPoint(0); var bp1 = b.GetEndPoint(1);
                var d1 = ap0.DistanceTo(bp0) + ap1.DistanceTo(bp1);
                var d2 = ap0.DistanceTo(bp1) + ap1.DistanceTo(bp0);
                var d = Math.Min(d1, d2);
                if (d > 1e-3) return false;
                score = d;
                return true;
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefCurvesMatch"); return false; }
        }

        private static bool ReferencePlaneMatchesDef(ReferencePlane rp, JObject def)
        {
            try
            {
                var b = ToXyz(def["bubbleEnd"]);
                var f = ToXyz(def["freeEnd"]);
                if (rp.BubbleEnd.DistanceTo(b) < 1e-3 && rp.FreeEnd.DistanceTo(f) < 1e-3) return true;
                var n = DefDir(def["normal"]);
                var plane = rp.GetPlane();
                if (n != null && n.GetLength() > 1e-9 && Math.Abs(plane.Normal.DotProduct(n.Normalize())) > 0.999
                    && plane.Origin.DistanceTo(b) < 1e-3) return true;
            }
            catch (Exception defEx) { DefCreateNote(defEx, "ReferencePlaneMatchesDef"); }
            return false;
        }

        private static Reference DefCreateConnectorHelperFace(Document doc, XYZ origin, XYZ direction, JObject cDef, View view)
        {
            if (view == null) view = DefActiveView(doc);
            if (view == null) return null;
            var dir = direction.Normalize();
            var xAxis = dir.CrossProduct(Math.Abs(dir.X) < 0.9 ? XYZ.BasisX : XYZ.BasisY);
            if (xAxis.GetLength() < 1e-9) xAxis = dir.CrossProduct(XYZ.BasisZ);
            xAxis = xAxis.Normalize();
            var yAxis = dir.CrossProduct(xAxis).Normalize();
            double halfMm = 5.0;
            try { if (cDef["radius"] != null) halfMm = Math.Max(halfMm, (double)cDef["radius"] + 2.0); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateConnectorHelperFace"); }
            try { if (cDef["width"] != null) halfMm = Math.Max(halfMm, (double)cDef["width"] / 2.0 + 2.0); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateConnectorHelperFace"); }
            try { if (cDef["height"] != null) halfMm = Math.Max(halfMm, (double)cDef["height"] / 2.0 + 2.0); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateConnectorHelperFace"); }
            var h = FromMm(halfMm);
            var p0 = origin + xAxis * h + yAxis * h;
            var p1 = origin - xAxis * h + yAxis * h;
            var p2 = origin - xAxis * h - yAxis * h;
            var p3 = origin + xAxis * h - yAxis * h;
            var profile = new CurveArrArray();
            var loop = new CurveArray();
            loop.Append(Line.CreateBound(p0, p1));
            loop.Append(Line.CreateBound(p1, p2));
            loop.Append(Line.CreateBound(p2, p3));
            loop.Append(Line.CreateBound(p3, p0));
            profile.Append(loop);
            var sp = SketchPlane.Create(doc, Plane.CreateByOriginAndBasis(origin, xAxis, yAxis));
            var form = doc.FamilyCreate.NewExtrusion(true, profile, sp, FromMm(5.0));
            if (form == null) return null;
            try { doc.Regenerate(); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateConnectorHelperFace"); }
            try
            {
                var fv = new FamilyElementVisibility(FamilyElementVisibilityType.Model)
                {
                    IsShownInCoarse = false,
                    IsShownInMedium = false,
                    IsShownInFine = false,
                    IsShownInFrontBack = false,
                    IsShownInLeftRight = false,
                    IsShownInTopBottom = false,
                    IsShownInPlanRCPCut = false,
                };
                form.SetVisibility(fv);
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefCreateConnectorHelperFace"); }
            return DefFindConnectorFace(doc, origin, dir);
        }

        private static Reference DefFindConnectorFace(Document doc, XYZ origin, XYZ direction)
        {
            Reference bestRef = null;
            double bestScore = double.MaxValue;
            var opts = new Options { ComputeReferences = true, DetailLevel = ViewDetailLevel.Fine };
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (!(e is GenericForm)) continue;
                GeometryElement geo = null;
                try { geo = e.get_Geometry(opts); } catch (Exception defEx) { DefCreateNote(defEx, "DefFindConnectorFace"); continue; }
                if (geo == null) continue;
                foreach (GeometryObject go in geo)
                {
                    var solid = go as Solid;
                    if (solid == null) continue;
                    foreach (Face face in solid.Faces)
                    {
                        var pf = face as PlanarFace;
                        if (pf == null) continue;
                        try
                        {
                            var n = pf.FaceNormal;
                            if (n == null || n.GetLength() < 1e-9) continue;
                            n = n.Normalize();
                            var dot = n.DotProduct(direction);
                            if (Math.Abs(dot) < 0.98) continue;
                            var dist = Math.Abs((origin - pf.Origin).DotProduct(n));
                            if (dist > FromMm(3)) continue;
                            var score = dist * 1000.0 + (1.0 - Math.Abs(dot)) * 10.0 + (dot > 0 ? 0 : 0.1);
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestRef = pf.Reference;
                            }
                        }
                        catch (Exception defEx) { DefCreateNote(defEx, "DefFindConnectorFace"); }
                    }
                }
            }
            return bestRef;
        }

        private static ElementId DefFilledRegionTypeId(Document doc, string typeName, bool masking)
        {
            var types = new List<FilledRegionType>();
            try
            {
                foreach (FilledRegionType t in new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>())
                    if (t != null) types.Add(t);
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefFilledRegionTypeId"); }
            if (!string.IsNullOrEmpty(typeName))
            {
                var named = types.FirstOrDefault(t => string.Equals(t.Name ?? "", typeName, StringComparison.OrdinalIgnoreCase));
                if (named != null) return named.Id;
            }
            if (types.Count > 0)
            {
                var defaultType = types.FirstOrDefault(t => t.IsMasking == masking) ?? types[0];
                if (!string.IsNullOrEmpty(typeName))
                {
                    try
                    {
                        var dup = defaultType.Duplicate(typeName) as FilledRegionType;
                        if (dup != null) return dup.Id;
                    }
                    catch (Exception defEx) { DefCreateNote(defEx, "DefFilledRegionTypeId"); }
                }
                return defaultType.Id;
            }
            try
            {
                var id = doc.GetDefaultElementTypeId(ElementTypeGroup.FilledRegionType);
                if (id != null && IdValue(id) >= 0)
                {
                    var type = doc.GetElement(id) as FilledRegionType;
                    if (type != null) return type.Id;
                }
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefFilledRegionTypeId"); }
            return null;
        }

        private static ElementId DefTextTypeId(Document doc, string typeName)
        {
            var types = new List<ElementType>();
            try
            {
                foreach (ElementType et in new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<ElementType>())
                    if (et != null) types.Add(et);
            }
            catch (Exception defEx) { DefCreateNote(defEx, "DefTextTypeId"); }
            if (types.Count == 0) return null;
            if (!string.IsNullOrEmpty(typeName))
            {
                var named = types.FirstOrDefault(t => string.Equals(t.Name ?? "", typeName, StringComparison.OrdinalIgnoreCase));
                if (named != null) return named.Id;
            }
            var fallback = types[0];
            if (!string.IsNullOrEmpty(typeName))
            {
                try
                {
                    var dup = fallback.Duplicate(typeName);
                    if (dup != null) return dup.Id;
                }
                catch (Exception defEx) { DefCreateNote(defEx, "DefTextTypeId"); }
            }
            return fallback.Id;
        }

        private static View DefViewForText(Document doc, JObject spec)
        {
            var ownerType = (string)spec["ownerViewType"] ?? "";
            ViewType vt;
            if (!string.IsNullOrEmpty(ownerType) && Enum.TryParse(ownerType, true, out vt))
            {
                var match = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                    .FirstOrDefault(v => v != null && !v.IsTemplate && v.ViewType == vt);
                if (match != null) return match;
            }
            return DefActiveView(doc);
        }

        private string DefCreateTempFamilyFile(UIApplication app, JObject definition, List<string> warnings, List<string> problems, int depth, bool preferGenericTemplate = false, CancellationToken ct = default)
        {
            var dir = Path.Combine(Path.GetTempPath(), "RevitIntelligentChat");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".rfa");
            Document nd = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                string templateNotice = null;
                string template = null;
                if (preferGenericTemplate)
                    template = ResolveGenericTemplateForPlacement(app, (string)definition["placementType"] ?? "");
                if (string.IsNullOrWhiteSpace(template))
                {
                    template = ResolveTemplateForDefinition(app, definition, out templateNotice);
                    if (!preferGenericTemplate && !string.IsNullOrWhiteSpace(templateNotice) && !warnings.Contains(templateNotice))
                        warnings.Add(templateNotice);
                }
                if (string.IsNullOrWhiteSpace(template)) throw new ToolFailure("A family template for the nested family could not be resolved.");
                nd = app.Application.NewFamilyDocument(template);
                if (nd == null) throw new ToolFailure("Revit did not create a temporary family document.");
                ApplyFamilyDefinition(app, null, nd, definition, new JObject(), warnings, problems, depth, ct);
                nd.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true });
                nd.Close(false);
                nd = null;
                return path;
            }
            catch (Exception)
            {
                if (nd != null) { try { nd.Close(false); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateTempFamilyFile"); } }
                try { if (File.Exists(path)) File.Delete(path); } catch (Exception defEx) { DefCreateNote(defEx, "DefCreateTempFamilyFile"); }
                throw;
            }
        }

        private JObject ApplyFamilyDefinition(UIApplication app, Document projectDoc, Document familyDoc, JObject definition, JObject payload, List<string> warnings, List<string> problems, int depth, CancellationToken ct = default)
        {
            var tempFiles = new List<string>();
            var previousProblems = _defCreateActiveProblems;
            _defCreateActiveProblems = problems;
            try
            {
                return ApplyFamilyDefinitionCore(app, projectDoc, familyDoc, definition, payload, warnings, problems, depth, tempFiles, ct);
            }
            finally
            {
                foreach (var tf in tempFiles)
                {
                    try { if (File.Exists(tf)) File.Delete(tf); } catch (Exception defEx) { DefCreateNote(defEx, "TempCleanup"); }
                }
                _defCreateActiveProblems = previousProblems;
            }
        }

        private JObject ApplyFamilyDefinitionCore(UIApplication app, Document projectDoc, Document familyDoc, JObject definition, JObject payload, List<string> warnings, List<string> problems, int depth, List<string> tempFiles, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var fm = familyDoc.FamilyManager;
            if (fm == null) throw new ToolFailure("The new family has no FamilyManager.");
            var summary = new JObject();
            var loadedFamilies = new Dictionary<string, Dictionary<string, FamilySymbol>>(StringComparer.OrdinalIgnoreCase);
            long wantedCategoryId = 0;
            try { if (definition["categoryId"] != null) wantedCategoryId = (long)definition["categoryId"]; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
            if (wantedCategoryId != 0)
            {
                try
                {
                    var ownerFamily = familyDoc.OwnerFamily;
                    if (ownerFamily != null && IdValue(ownerFamily.FamilyCategory.Id) != wantedCategoryId)
                    {
                        TryDefTransaction(familyDoc, "RevitIntelligentChat: family category", () =>
                        {
                            ownerFamily.FamilyCategoryId = MakeId(wantedCategoryId);
                        }, warnings, problems, "Family category");
                        summary["categoryRequested"] = wantedCategoryId;
                        summary["categoryApplied"] = ownerFamily.FamilyCategory == null ? null : (JToken)IdValue(ownerFamily.FamilyCategory.Id);
                    }
                }
                catch (Exception ex)
                {
                    problems.Add("Family category: " + ex.Message);
                }
            }
            var paramsByName = new Dictionary<string, FamilyParameter>(StringComparer.OrdinalIgnoreCase);
            var userParamNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var existing = new List<FamilyParameter>();
            foreach (FamilyParameter fp in fm.Parameters) existing.Add(fp);
            foreach (var fp in existing)
            {
                if (fp == null || fp.Definition == null) continue;
                var name = fp.Definition.Name ?? "";
                if (name.Length == 0) continue;
                paramsByName[name] = fp;
            }
            var formulaNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var defParams = definition["parameters"] as JArray ?? new JArray();
            int addedParams = 0, sharedAsNormal = 0, paramProblems = 0;
            var defTypes = definition["types"] as JArray ?? new JArray();
            var typeObjs = defTypes.OfType<JObject>().ToList();
            var rawTypeNames = typeObjs.Select(t => (string)t["name"] ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (rawTypeNames.Count == 0)
            {
                var fallback = Str(payload, "typeName");
                if (string.IsNullOrWhiteSpace(fallback)) fallback = (string)definition["familyName"] ?? "Standard";
                rawTypeNames.Add(string.IsNullOrWhiteSpace(fallback) ? "Standard" : fallback.Trim());
            }
            var typeEntries = new List<KeyValuePair<string, string>>();
            var usedSafeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int typeIndex = 0;
            foreach (var rawName in rawTypeNames)
            {
                typeIndex++;
                var safe = (rawName ?? "").Trim();
                if (safe.Length == 0 || safe.IndexOfAny(new[] { '\n', '\r', '\t' }) >= 0)
                    safe = typeIndex == 1 ? "Standard" : "Type " + typeIndex;
                var candidate = safe;
                int suffix = 2;
                while (!usedSafeNames.Add(candidate))
                    candidate = safe + " " + suffix++;
                typeEntries.Add(new KeyValuePair<string, string>(rawName, candidate));
            }
            Func<string, string> safeTypeName = name =>
            {
                foreach (var kv in typeEntries)
                    if (string.Equals(kv.Key, name ?? "", StringComparison.OrdinalIgnoreCase)) return kv.Value;
                return (name ?? "").Trim();
            };
            int addedTypes = 0, formulasSet = 0, formulasFailed = 0;
            var categoryDummyFamilyIds = new List<ElementId>();
            if (app != null)
            {
                var neededCategorySpecs = defParams.OfType<JObject>()
                    .Select(p => (string)p["spec"] ?? "")
                    .Where(s => s.IndexOf("autodesk.revit.category.family:", StringComparison.OrdinalIgnoreCase) >= 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                foreach (var spec in neededCategorySpecs)
                {
                    ct.ThrowIfCancellationRequested();
                    var bic = ResolveDefinitionBuiltInCategory(spec);
                    if (!bic.HasValue) continue;
                    try
                    {
                        // If the family document already contains a family of this category, no placeholder is needed.
                        bool exists = false;
                        try
                        {
                            foreach (Family existingFam in new FilteredElementCollector(familyDoc).OfClass(typeof(Family)).Cast<Family>())
                            {
                                if (existingFam == null) continue;
                                if (familyDoc.OwnerFamily != null && existingFam.Id == familyDoc.OwnerFamily.Id) continue;
                                if (existingFam.FamilyCategory != null && existingFam.FamilyCategory.Id == MakeId((long)(int)bic.Value)) { exists = true; break; }
                            }
                        }
                        catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        if (exists) continue;
                        var dummyPath = DefCreateDummyCategoryFamilyFile(app, bic.Value);
                        tempFiles.Add(dummyPath);
                        var dummyPathLocal = dummyPath;
                        TryDefTransaction(familyDoc, "RevitIntelligentChat: load category placeholder", () =>
                        {
                            Family loaded = null;
                            bool ok = familyDoc.LoadFamily(dummyPathLocal, out loaded);
                            if (loaded != null) categoryDummyFamilyIds.Add(loaded.Id);
                            if (loaded == null || !ok) throw new ToolFailure("LoadFamily returned no placeholder family.");
                        }, warnings, problems, "Category placeholder");
                    }
                    catch (Exception ex) { warnings.Add("Category placeholder " + bic.Value + ": " + ex.Message); }
                }
            }
            TryDefTransaction(familyDoc, "RevitIntelligentChat: family definition parameters and types", () =>
            {
                var firstTypeName = typeEntries[0].Value;
                var current = fm.CurrentType;
                if (current == null)
                {
                    try { fm.NewType(firstTypeName); } catch (Exception ex) { problems.Add("Type \"" + firstTypeName + "\": " + ex.Message); }
                }
                else if (!string.Equals(current.Name ?? "", firstTypeName, StringComparison.OrdinalIgnoreCase))
                {
                    try { fm.RenameCurrentType(firstTypeName); }
                    catch (Exception ex) { problems.Add("Rename type to \"" + firstTypeName + "\": " + ex.Message); }
                }
                foreach (JObject dp in defParams.OfType<JObject>())
                {
                    var name = (string)dp["name"] ?? "";
                    if (name.Length == 0) continue;
                    var builtIn = (string)dp["builtIn"] ?? "";
                    var formula = (string)dp["formula"] ?? "";
                    if (formula.Length > 0) formulaNames.Add(name);
                    if (builtIn.Length > 0) continue;
                    FamilyParameter fp;
                    if (paramsByName.TryGetValue(name, out fp)) { userParamNames.Add(name); continue; }
                    try
                    {
                        fp = AddDefinitionParameter(fm, familyDoc, dp, problems);
                        if (fp == null) { problems.Add("Parameter \"" + name + "\" was not added."); paramProblems++; continue; }
                        paramsByName[name] = fp;
                        userParamNames.Add(name);
                        addedParams++;
                        if (dp["isShared"] != null && (bool)dp["isShared"]) sharedAsNormal++;
                    }
                    catch (Exception ex)
                    {
                        paramProblems++;
                        problems.Add("Parameter \"" + name + "\": " + ex.Message);
                    }
                }
                foreach (var entry in typeEntries.Skip(1))
                {
                    var tn = entry.Value;
                    if (FindFamilyType(fm, tn) != null) continue;
                    try { fm.NewType(tn); addedTypes++; }
                    catch (Exception ex)
                    {
                        problems.Add("Type \"" + tn + "\": " + ex.Message);
                        var retryName = tn + " " + (++addedTypes);
                        try { fm.NewType(retryName); usedSafeNames.Add(retryName); addedTypes++; }
                        catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    }
                }
                foreach (var defType in typeObjs)
                {
                    var typeName = (string)defType["name"] ?? "";
                    if (typeName.Length == 0) continue;
                    var ft = FindFamilyType(fm, safeTypeName(typeName));
                    if (ft == null) continue;
                    try { fm.CurrentType = ft; } catch (Exception ex) { problems.Add("Current type \"" + typeName + "\": " + ex.Message); continue; }
                    var values = defType["values"] as JObject;
                    if (values == null) continue;
                    var valueNames = defType["valueNames"] as JObject;
                    foreach (var prop in values.Properties())
                    {
                        if (!paramsByName.ContainsKey(prop.Name)) continue;
                        FamilyParameter fp;
                        if (!paramsByName.TryGetValue(prop.Name, out fp)) continue;
                        var valName = valueNames != null && valueNames[prop.Name] != null ? (string)valueNames[prop.Name] : null;
                        try { SetFamilyRawValue(fm, fp, prop.Value, familyDoc, valName); }
                        catch (Exception ex) { problems.Add("Value " + typeName + "." + prop.Name + ": " + ex.Message); }
                    }
                }
                foreach (JObject dp in defParams.OfType<JObject>())
                {
                    var name = (string)dp["name"] ?? "";
                    var formula = (string)dp["formula"] ?? "";
                    if (name.Length == 0 || formula.Length == 0) continue;
                    FamilyParameter fp;
                    if (!paramsByName.TryGetValue(name, out fp)) continue;
                    try
                    {
                        var apiFormula = formula;
                        // Revit formula API does not accept >= or <= operators; rewrite them.
                        if (apiFormula.Contains(">=") || apiFormula.Contains("<="))
                        {
                            apiFormula = System.Text.RegularExpressions.Regex.Replace(apiFormula, @"([^\s=<>!]+)\s*>=\s*([^\s,)]+)", "not($1 < $2)");
                            apiFormula = System.Text.RegularExpressions.Regex.Replace(apiFormula, @"([^\s=<>!]+)\s*<=\s*([^\s,)]+)", "not($1 > $2)");
                        }
                        fm.SetFormula(fp, apiFormula);
                        formulasSet++;
                    }
                    catch (Exception ex)
                    {
                        formulasFailed++;
                        var w = "Formula " + name + "=" + formula + ": " + ex.Message;
                        if (!warnings.Contains(w)) warnings.Add(w);
                    }
                }
                var wantedCurrent = (string)definition["currentType"] ?? "";
                if (wantedCurrent.Length > 0)
                {
                    var curType = FindFamilyType(fm, safeTypeName(wantedCurrent));
                    if (curType != null) { try { fm.CurrentType = curType; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); } }
                }
                try
                {
                    var desiredTypes = new HashSet<string>(typeEntries.Select(kv => kv.Value), StringComparer.OrdinalIgnoreCase);
                    var currentTypes = fm.Types.Cast<FamilyType>().Where(ft => ft != null).ToList();
                    var keep = currentTypes.FirstOrDefault(ft => desiredTypes.Contains(ft.Name ?? "")) ?? currentTypes.FirstOrDefault();
                    if (keep != null) { try { fm.CurrentType = keep; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); } }
                    foreach (var ft in currentTypes)
                    {
                        if (ft == null || desiredTypes.Contains(ft.Name ?? "")) continue;
                        try
                        {
                            fm.CurrentType = ft;
                            fm.DeleteCurrentType();
                        }
                        catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    }
                    if (keep != null) { try { fm.CurrentType = keep; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); } }
                }
                catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
            }, warnings, problems, "Family parameters/types");
            summary["parametersAdded"] = addedParams;
            summary["sharedParametersCreatedAsNormal"] = sharedAsNormal;
            summary["parameterProblems"] = paramProblems;
            summary["typesCreated"] = addedTypes + 1;
            summary["formulasSet"] = formulasSet;
            summary["formulasFailed"] = formulasFailed;
            // Category placeholder families are intentionally kept in the document: removing them would also
            // remove the category-bound family parameters, but their temporary files are cleaned by the wrapper.

            var view = DefActiveView(familyDoc);
            if (view == null)
            {
                problems.Add("Family document has no view for reference plane/curve creation.");
                return summary;
            }

            // Remove default template geometry/annotation content that is not part of the definition.
            try
            {
                Action<long> silentDelete = id =>
                {
                    try
                    {
                        var eid = MakeId(id);
                        if (familyDoc.GetElement(eid) == null) return;
                        List<string> w;
                        InTransaction(familyDoc, "RevitIntelligentChat: remove template element", () => { familyDoc.Delete(eid); return 0; }, out w);
                    }
                    catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                };
                var formIds = new List<long>();
                var curveIds = new List<long>();
                var filledIds = new List<long>();
                var textIds = new List<long>();
                var dimIds = new List<long>();
                var instIds = new List<long>();
                foreach (Element e in new FilteredElementCollector(familyDoc).WhereElementIsNotElementType())
                {
                    if (e is GenericForm || e is FreeFormElement) formIds.Add(IdValue(e.Id));
                    else if (e is CurveElement) curveIds.Add(IdValue(e.Id));
                    else if (e is FilledRegion) filledIds.Add(IdValue(e.Id));
                    else if (e is TextElement) textIds.Add(IdValue(e.Id));
                    else if (e is Dimension) dimIds.Add(IdValue(e.Id));
                    else if (e is FamilyInstance) instIds.Add(IdValue(e.Id));
                }
                foreach (var id in formIds) silentDelete(id);
                foreach (var id in curveIds) silentDelete(id);
                foreach (var id in filledIds) silentDelete(id);
                foreach (var id in dimIds) silentDelete(id);
                foreach (var id in instIds) silentDelete(id);
                // Template text notes are kept and updated by the text recreation step when possible.
            }
            catch (Exception ex) { problems.Add("Template cleanup: " + ex.Message); }
            // Remove extra user parameters that came from the template but not from the definition.
            try
            {
                var definitionParamNames = new HashSet<string>((definition["parameters"] as JArray ?? new JArray()).OfType<JObject>()
                    .Select(p => (string)p["name"] ?? "").Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
                var snapshot = new List<FamilyParameter>();
                foreach (FamilyParameter fp in fm.Parameters) if (fp != null) snapshot.Add(fp);
                foreach (var fp in snapshot)
                {
                    if (fp == null || fp.Definition == null) continue;
                    var pn = fp.Definition.Name ?? "";
                    if (pn.Length == 0 || definitionParamNames.Contains(pn)) continue;
                    if (DefParameterBuiltIn(fp).Length > 0) continue;
                    if (fp.IsShared) continue;
                    bool removed = false;
                    TryDefTransaction(familyDoc, "RevitIntelligentChat: remove template parameter", () =>
                    {
                        fm.RemoveParameter(fp);
                        removed = true;
                    }, warnings, new List<string>(), "Template parameter removal");
                    if (removed) paramsByName.Remove(pn);
                }
            }
            catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }

            // Recreate and load nested families from embedded definitions.
            var embeddedToLoad = new List<KeyValuePair<JObject, bool>>();
            foreach (JObject nf in (definition["nestedFamilies"] as JArray ?? new JArray()).OfType<JObject>()) embeddedToLoad.Add(new KeyValuePair<JObject, bool>(nf, false));
            foreach (JObject pf in (definition["profileFamilies"] as JArray ?? new JArray()).OfType<JObject>()) embeddedToLoad.Add(new KeyValuePair<JObject, bool>(pf, true));
            if (app != null && depth < RevitFamilyDefinitionLimits.MaxNestingDepth)
            {
                foreach (var pair in embeddedToLoad)
                {
                    ct.ThrowIfCancellationRequested();
                    var embedded = pair.Key;
                    var isProfileFamily = pair.Value;
                    var famName = (string)embedded["familyName"] ?? "";
                    var famDef = embedded["definition"] as JObject;
                    if (famName.Length == 0 || famDef == null) continue;
                    if (loadedFamilies.ContainsKey(famName)) continue;
                    try
                    {
                        var tempPath = DefCreateTempFamilyFile(app, famDef, warnings, problems, depth + 1, !isProfileFamily, ct);
                        tempFiles.Add(tempPath);
                        var tempPathLocal = tempPath;
                        var symbols = new Dictionary<string, FamilySymbol>(StringComparer.OrdinalIgnoreCase);
                        Family loadedResult = null;
                        TryDefTransaction(familyDoc, "RevitIntelligentChat: load nested family", () =>
                        {
                            Family loaded = null;
                            bool loadOk = familyDoc.LoadFamily(tempPathLocal, out loaded);
                            loadedResult = loaded;
                            if (loaded != null)
                            {
                                if (!string.Equals(loaded.Name ?? "", famName, StringComparison.Ordinal))
                                {
                                    try { loaded.Name = famName; } catch (Exception rex) { warnings.Add("Nested family rename: " + rex.Message); }
                                }
                                foreach (var id in loaded.GetFamilySymbolIds())
                                {
                                    var sym = familyDoc.GetElement(id) as FamilySymbol;
                                    if (sym != null) symbols[sym.Name ?? ""] = sym;
                                }
                            }
                            if (loaded == null || symbols.Count == 0)
                                throw new ToolFailure("LoadFamily returned " + (loaded == null ? "no family" : "a family with no types") + " (ok=" + loadOk + ").");
                        }, warnings, problems, "Load nested family " + famName);
                        loadedFamilies[famName] = symbols;
                    }
                    catch (Exception ex) { problems.Add("Embedded family \"" + famName + "\": " + ex.Message); }
                }
            }

            // Reference planes: keep matching template planes, remove unmatched template planes, create the rest.
            var existingRefPlanes = new List<ReferencePlane>();
            try { foreach (var rp in new FilteredElementCollector(familyDoc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>()) if (rp != null) existingRefPlanes.Add(rp); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
            var defRefPlanes = (definition["referencePlanes"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            var matchedPlanes = new Dictionary<int, ReferencePlane>();
            var usedExisting = new HashSet<ElementId>();
            for (int i = 0; i < defRefPlanes.Count; i++)
            {
                var matched = existingRefPlanes.FirstOrDefault(rp => !usedExisting.Contains(rp.Id) && ReferencePlaneMatchesDef(rp, defRefPlanes[i]));
                if (matched != null)
                {
                    matchedPlanes[i] = matched;
                    usedExisting.Add(matched.Id);
                }
            }
            foreach (var rp in existingRefPlanes.ToList())
            {
                ct.ThrowIfCancellationRequested();
                if (usedExisting.Contains(rp.Id)) continue;
                var planeToDelete = rp;
                var deleted = TryDefTransaction(familyDoc, "RevitIntelligentChat: remove template reference plane", () =>
                {
                    familyDoc.Delete(planeToDelete.Id);
                }, warnings, new List<string>(), "ReferencePlane");
                if (deleted) existingRefPlanes.Remove(rp);
                else { var rw = "Template reference plane not removed: " + (planeToDelete.Name ?? ""); if (!warnings.Contains(rw)) warnings.Add(rw); }
            }
            int refPlanesCreated = 0, refPlanesReused = 0;
            for (int i = 0; i < defRefPlanes.Count; i++)
            {
                var rpJson = defRefPlanes[i];
                ReferencePlane matched;
                if (matchedPlanes.TryGetValue(i, out matched) && matched.IsValidObject)
                {
                    var defName = (string)rpJson["name"] ?? "";
                    if (defName.Length > 0 && !string.Equals(matched.Name ?? "", defName, StringComparison.OrdinalIgnoreCase)
                        && !existingRefPlanes.Any(p => p.Id != matched.Id && string.Equals(p.Name ?? "", defName, StringComparison.OrdinalIgnoreCase)))
                    {
                        TryDefTransaction(familyDoc, "RevitIntelligentChat: rename reference plane", () => { matched.Name = defName; }, warnings, problems, "ReferencePlane name");
                    }
                    refPlanesReused++;
                    continue;
                }
                ReferencePlane createdPlane = null;
                var ok = TryDefTransaction(familyDoc, "RevitIntelligentChat: family reference plane", () =>
                {
                    var bubble = ToXyz(rpJson["bubbleEnd"]);
                    var free = ToXyz(rpJson["freeEnd"]);
                    var u = free - bubble;
                    if (u.GetLength() < 1e-9) throw new ToolFailure("Reference plane has zero length.");
                    var normal = DefDir(rpJson["normal"]);
                    if (normal == null || normal.GetLength() < 1e-9) normal = XYZ.BasisZ;
                    normal = normal.Normalize();
                    var v = normal.CrossProduct(u.Normalize());
                    if (v.GetLength() < 1e-9) v = u.CrossProduct(XYZ.BasisZ);
                    if (v.GetLength() < 1e-9) v = u.CrossProduct(XYZ.BasisX);
                    v = v.Normalize();
                    var third = bubble + v * u.GetLength();
                    var rp = familyDoc.FamilyCreate.NewReferencePlane2(bubble, free, third, view);
                    if (rp == null) throw new ToolFailure("Revit did not create the reference plane.");
                    try { var rn = rp.Normal; if (rn != null && rn.DotProduct(normal) < 0) rp.Flip(); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    var name = (string)rpJson["name"] ?? "";
                    if (name.Length > 0 && !existingRefPlanes.Any(p => string.Equals(p.Name ?? "", name, StringComparison.OrdinalIgnoreCase)))
                    {
                        try { rp.Name = name; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    }
                    createdPlane = rp;
                }, warnings, problems, "ReferencePlane");
                if (ok && createdPlane != null)
                {
                    existingRefPlanes.Add(createdPlane);
                    refPlanesCreated++;
                }
            }
            summary["referencePlanesCreated"] = refPlanesCreated;
            summary["referencePlanesReused"] = refPlanesReused;

            // Curves, each isolated in its own transaction.
            var sketchPlanes = new Dictionary<string, SketchPlane>(StringComparer.Ordinal);
            int curvesCreated = 0, curvesSkipped3dDetail = 0;
            bool is2DFamily = false;
            try { is2DFamily = familyDoc.OwnerFamily != null && familyDoc.OwnerFamily.FamilyPlacementType == FamilyPlacementType.ViewBased; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
            foreach (JObject cJson in (definition["curves"] as JArray ?? new JArray()).OfType<JObject>())
            {
                ct.ThrowIfCancellationRequested();
                var cDef = cJson["curve"] as JObject;
                if (cDef == null) continue;
                var kind = ((string)cJson["kind"] ?? "").ToLowerInvariant();
                if (kind == "detail" && !is2DFamily)
                {
                    curvesSkipped3dDetail++;
                    var dw = "Detail curves are only supported in 2D families; skipped in a 3D family.";
                    if (!warnings.Contains(dw)) warnings.Add(dw);
                    continue;
                }
                var planeJson = DefPlaneJsonForCurve(cJson);
                var ok = TryDefTransaction(familyDoc, "RevitIntelligentChat: family curve", () =>
                {
                    var curves = DefCurvesForElements(cDef);
                    if (curves.Count == 0) throw new ToolFailure("Curve could not be constructed.");
                    Func<SketchPlane> getSketchPlane = () =>
                    {
                        if (planeJson == null) return null;
                        var key = planeJson.ToString(Newtonsoft.Json.Formatting.None);
                        SketchPlane sp;
                        if (sketchPlanes.TryGetValue(key, out sp) && sp != null && sp.IsValidObject) return sp;
                        var plane = DefPlaneFromJson(planeJson);
                        sp = DefFindExistingSketchPlane(familyDoc, plane);
                        if (sp == null)
                        {
                            try { sp = SketchPlane.Create(familyDoc, plane); }
                            catch (Exception) when (is2DFamily) { sp = null; }
                        }
                        if (sp != null) sketchPlanes[key] = sp;
                        return sp;
                    };
                    if (kind == "symbolic")
                    {
                        if (planeJson == null) throw new ToolFailure("Symbolic curve has no sketch plane.");
                        var sp = getSketchPlane();
                        if (sp == null && is2DFamily)
                        {
                            foreach (var curve in curves) familyDoc.FamilyCreate.NewDetailCurve(view, curve);
                            return;
                        }
                        if (sp == null) throw new ToolFailure("Symbolic curve sketch plane could not be created.");
                        foreach (var curve in curves) familyDoc.FamilyCreate.NewSymbolicCurve(curve, sp);
                    }
                    else if (kind == "model")
                    {
                        if (planeJson == null) throw new ToolFailure("Model curve has no sketch plane.");
                        var sp = getSketchPlane();
                        if (sp == null && is2DFamily)
                        {
                            foreach (var curve in curves) familyDoc.FamilyCreate.NewDetailCurve(view, curve);
                            return;
                        }
                        if (sp == null) throw new ToolFailure("Model curve sketch plane could not be created.");
                        foreach (var curve in curves)
                        {
                            var mc = familyDoc.FamilyCreate.NewModelCurve(curve, sp);
                            if (cJson["referenceLine"] != null && (bool)cJson["referenceLine"] && mc != null)
                            {
                                try { mc.ChangeToReferenceLine(); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            }
                        }
                    }
                    else if (kind == "detail")
                    {
                        foreach (var curve in curves) familyDoc.FamilyCreate.NewDetailCurve(view, curve);
                    }
                    else throw new ToolFailure("Curve kind \"" + kind + "\" is not supported.");
                }, warnings, problems, "Curve");
                if (ok) curvesCreated++;
            }
            summary["curvesCreated"] = curvesCreated;
            summary["curvesSkipped3dDetail"] = curvesSkipped3dDetail;

            // Forms, each isolated in its own transaction.
            int formsCreated = 0, formsFailed = 0;
            foreach (JObject form in (definition["forms"] as JArray ?? new JArray()).OfType<JObject>())
            {
                ct.ThrowIfCancellationRequested();
                var formKind = ((string)form["kind"] ?? "").ToLowerInvariant();
                ReferenceArray preparedSweepRefs = null;
                List<ModelCurve> preparedSweepHelpers = null;
                if (formKind == "sweep" && form["pathSketch"] == null && form["path3dLoops"] is JArray preLoops)
                {
                    var preparedModels = new List<ModelCurve>();
                    var preparedRefs = new ReferenceArray();
                    var preOk = TryDefTransaction(familyDoc, "RevitIntelligentChat: sweep path helper curves", () =>
                    {
                        foreach (JArray loop in preLoops.OfType<JArray>())
                        {
                            foreach (Curve pc in DefCurveArrayToCurves(loop))
                            {
                                var pl = DefPlaneForCurve(pc);
                                if (pl == null) throw new ToolFailure("Sweep path curve plane could not be determined.");
                                var sp = SketchPlane.Create(familyDoc, pl);
                                var helper = familyDoc.FamilyCreate.NewModelCurve(pc, sp);
                                if (helper == null || helper.GeometryCurve == null || helper.GeometryCurve.Reference == null)
                                    throw new ToolFailure("Sweep path helper curve could not be created.");
                                preparedModels.Add(helper);
                                preparedRefs.Append(helper.GeometryCurve.Reference);
                            }
                        }
                    }, warnings, problems, "Sweep path");
                    if (preOk && preparedRefs.Size > 0)
                    {
                        preparedSweepRefs = preparedRefs;
                        preparedSweepHelpers = preparedModels;
                    }
                }
                var ok = TryDefTransaction(familyDoc, "RevitIntelligentChat: family form", () =>
                {
                    var kind = formKind;
                    var solid = form["solid"] == null || (bool)form["solid"];
                    if (kind == "extrusion")
                    {
                        var sketch = form["sketch"] as JObject;
                        if (sketch == null) throw new ToolFailure("Extrusion has no sketch.");
                        var planeJson = sketch["plane"] as JObject;
                        var profile = DefLoopsToCurveArrArray(sketch["profile"] as JArray);
                        if (profile.Size == 0) throw new ToolFailure("Extrusion has no profile curves.");
                        var start = FromMm(FormDouble(form, "startOffset", 0));
                        var end = FromMm(FormDouble(form, "endOffset", 0));
                        var height = Math.Abs(end - start);
                        if (height <= 1e-9) throw new ToolFailure("Extrusion has zero height.");
                        var low = Math.Min(start, end);
                        var plane = DefPlaneFromJson(planeJson);
                        if (Math.Abs(low) > 1e-9)
                        {
                            var shift = plane.Normal * low;
                            plane = Plane.CreateByOriginAndBasis(plane.Origin + shift, plane.XVec, plane.YVec);
                            profile = TranslateLoops(profile, shift);
                        }
                        var sp = SketchPlane.Create(familyDoc, plane);
                        if (profile.Size > 1 && DefLoopsAreDisjoint(profile))
                        {
                            foreach (CurveArray loop in profile)
                            {
                                var single = new CurveArrArray();
                                single.Append(loop);
                                familyDoc.FamilyCreate.NewExtrusion(solid, single, sp, height);
                            }
                        }
                        else
                        {
                            familyDoc.FamilyCreate.NewExtrusion(solid, profile, sp, height);
                        }
                    }
                    else if (kind == "blend")
                    {
                        var bottomSketch = form["bottomSketch"] as JObject;
                        var topSketch = form["topSketch"] as JObject;
                        var bottomProfile = DefCurveArrayToCurves((form["bottomProfile"] as JArray ?? new JArray()).OfType<JArray>().FirstOrDefault());
                        var topProfile = DefCurveArrayToCurves((form["topProfile"] as JArray ?? new JArray()).OfType<JArray>().FirstOrDefault());
                        if (bottomProfile.Size == 0 && bottomSketch != null)
                            bottomProfile = DefCurveArrayToCurves((bottomSketch["profile"] as JArray ?? new JArray()).OfType<JArray>().FirstOrDefault());
                        if (topProfile.Size == 0 && topSketch != null)
                            topProfile = DefCurveArrayToCurves((topSketch["profile"] as JArray ?? new JArray()).OfType<JArray>().FirstOrDefault());
                        if (bottomProfile.Size == 0 || topProfile.Size == 0) throw new ToolFailure("Blend profiles are missing.");
                        var bottomOffset = FromMm(FormDouble(form, "bottomOffset", 0));
                        var topOffset = FromMm(FormDouble(form, "topOffset", 0));
                        var bottomPlane = bottomSketch != null ? DefPlaneFromJson(bottomSketch["plane"] as JObject) : Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero);
                        var topPlane = topSketch != null ? DefPlaneFromJson(topSketch["plane"] as JObject) : bottomPlane;
                        var bottomShifted = Plane.CreateByOriginAndBasis(bottomPlane.Origin + bottomPlane.Normal * bottomOffset, bottomPlane.XVec, bottomPlane.YVec);
                        var topShifted = Plane.CreateByOriginAndBasis(topPlane.Origin + topPlane.Normal * topOffset, topPlane.XVec, topPlane.YVec);
                        var bottomWorld = TranslateCurveArray(bottomProfile, bottomPlane.Normal * bottomOffset);
                        var topWorld = TranslateCurveArray(topProfile, topPlane.Normal * topOffset);
                        familyDoc.FamilyCreate.NewBlend(solid, topWorld, bottomWorld, null);
                    }
                    else if (kind == "revolution")
                    {
                        var sketch = form["sketch"] as JObject;
                        if (sketch == null) throw new ToolFailure("Revolution has no sketch.");
                        var profile = DefLoopsToCurveArrArray(sketch["profile"] as JArray);
                        if (profile.Size == 0) throw new ToolFailure("Revolution has no profile curves.");
                        var axisJson = form["axis"] as JObject;
                        if (axisJson == null) throw new ToolFailure("Revolution has no axis.");
                        var axisLine = DefCurveToCurve(axisJson) as Line;
                        if (axisLine == null) throw new ToolFailure("Revolution axis is not a line.");
                        var sp = SketchPlane.Create(familyDoc, DefPlaneFromJson(sketch["plane"] as JObject));
                        var startAngle = FormDouble(form, "startAngle", 0);
                        var endAngle = FormDouble(form, "endAngle", Math.PI * 2);
                        if (endAngle < startAngle)
                        {
                            axisLine = Line.CreateBound(axisLine.GetEndPoint(1), axisLine.GetEndPoint(0));
                            var oldStart = startAngle;
                            var oldEnd = endAngle;
                            startAngle = -oldStart;
                            endAngle = -oldEnd;
                        }
                        familyDoc.FamilyCreate.NewRevolution(solid, profile, sp, axisLine, startAngle, endAngle);
                    }
                    else if (kind == "sweep")
                    {
                        var pathSketch = form["pathSketch"] as JObject;
                        var profileSketch = form["profileSketch"] as JObject;
                        SweepProfile sweepProfile = null;
                        if (profileSketch != null)
                        {
                            var profilePlaneJson = profileSketch["plane"] as JObject;
                            var profilePlane = DefPlaneFromJson(profilePlaneJson);
                            var worldToLocal = Transform.Identity;
                            worldToLocal.Origin = profilePlane.Origin;
                            worldToLocal.BasisX = profilePlane.XVec;
                            worldToLocal.BasisY = profilePlane.YVec;
                            worldToLocal.BasisZ = profilePlane.Normal;
                            var inverse = worldToLocal.Inverse;
                            var localLoops = new CurveArrArray();
                            foreach (JArray loop in (profileSketch["profile"] as JArray ?? new JArray()).OfType<JArray>())
                            {
                                var worldLoop = DefCurveArrayToCurves(loop);
                                var ca = new CurveArray();
                                foreach (Curve c in worldLoop) ca.Append(c.CreateTransformed(inverse));
                                if (ca.Size > 0) localLoops.Append(ca);
                            }
                            if (localLoops.Size == 0) throw new ToolFailure("Sweep profile has no curves.");
                            sweepProfile = familyDoc.Application.Create.NewCurveLoopsProfile(localLoops);
                        }
                        else
                        {
                            var pf = (string)form["profileFamily"] ?? "";
                            var pt = (string)form["profileType"] ?? "";
                            Dictionary<string, FamilySymbol> syms;
                            FamilySymbol sym = null;
                            if (loadedFamilies.TryGetValue(pf, out syms) && syms != null)
                            {
                                if (!syms.TryGetValue(pt, out sym)) sym = syms.Values.FirstOrDefault();
                            }
                            if (sym == null)
                                throw new ToolFailure("Sweep profile family <" + pf + "> / <" + pt + "> is not available.");
                            sweepProfile = familyDoc.Application.Create.NewFamilySymbolProfile(sym);
                        }
                        var curveIndex = form["profileCurveIndex"] != null ? (int)form["profileCurveIndex"] : 0;
                        var planeLocation = ProfilePlaneLocation.Start;
                        try { Enum.TryParse((string)form["profilePlaneLocation"] ?? "Start", true, out planeLocation); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }

                        if (pathSketch != null)
                        {
                            var pathLoops = pathSketch["profile"] as JArray;
                            var pathCurves = DefCurveArrayToCurves(pathLoops != null && pathLoops.Count > 0 ? pathLoops[0] as JArray : null);
                            if (pathCurves.Size == 0) throw new ToolFailure("Sweep path has no curves.");
                            var pathPlane = SketchPlane.Create(familyDoc, DefPlaneFromJson(pathSketch["plane"] as JObject));
                            if (curveIndex < 0 || curveIndex >= pathCurves.Size) curveIndex = 0;
                            familyDoc.FamilyCreate.NewSweep(solid, pathCurves, pathPlane, sweepProfile, curveIndex, planeLocation);
                        }
                        else
                        {
                            var pathCurveCount = 0;
                            foreach (JArray loop in (form["path3dLoops"] as JArray ?? new JArray()).OfType<JArray>())
                                foreach (Curve ignored in DefCurveArrayToCurves(loop)) pathCurveCount++;
                            if (pathCurveCount == 0) throw new ToolFailure("Sweep has neither a path sketch nor a 3D path.");
                            if (preparedSweepRefs == null)
                                throw new ToolFailure("Sweep 3D path references could not be prepared.");
                            if (curveIndex < 0 || curveIndex >= pathCurveCount) curveIndex = 0;
                            familyDoc.FamilyCreate.NewSweep(solid, preparedSweepRefs, sweepProfile, curveIndex, planeLocation);
                            if (preparedSweepHelpers != null)
                            {
                                foreach (var mc in preparedSweepHelpers)
                                {
                                    try
                                    {
                                        mc.SetVisibility(new FamilyElementVisibility(FamilyElementVisibilityType.Model)
                                        {
                                            IsShownInCoarse = false,
                                            IsShownInMedium = false,
                                            IsShownInFine = false,
                                            IsShownInFrontBack = false,
                                            IsShownInLeftRight = false,
                                            IsShownInTopBottom = false,
                                            IsShownInPlanRCPCut = false,
                                        });
                                    }
                                    catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                                }
                            }
                        }
                    }
                    else if (kind == "sweptblend")
                    {
                        var pathSketch = form["pathSketch"] as JObject;
                        var bottomSketch = form["bottomSketch"] as JObject;
                        var topSketch = form["topSketch"] as JObject;
                        if ((bottomSketch == null || topSketch == null)
                            && (string.IsNullOrEmpty((string)form["bottomProfileFamily"]) || string.IsNullOrEmpty((string)form["topProfileFamily"])))
                            throw new ToolFailure("Swept blend sketches are missing.");
                        Curve pathCurve = null;
                        SketchPlane pathSp = null;
                        if (pathSketch != null)
                        {
                            var pathArrs = pathSketch["profile"] as JArray;
                            var pathCurves = DefCurveArrayToCurves(pathArrs != null && pathArrs.Count > 0 ? pathArrs[0] as JArray : null);
                            if (pathCurves.Size > 0) pathCurve = pathCurves.Cast<Curve>().First();
                            try { pathSp = SketchPlane.Create(familyDoc, DefPlaneFromJson(pathSketch["plane"] as JObject)); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        }
                        if (pathCurve == null && form["selectedPath"] is JObject selectedPathJson)
                        {
                            pathCurve = DefCurveToCurve(selectedPathJson);
                            if (pathCurve != null && pathSp == null)
                            {
                                try
                                {
                                    var cpl = DefPlaneForCurve(pathCurve);
                                    if (cpl != null) pathSp = SketchPlane.Create(familyDoc, cpl);
                                }
                                catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            }
                        }
                        if (pathCurve == null) throw new ToolFailure("Swept blend has no path curve.");
                        Func<JObject, SweepProfile> buildProfile = sk =>
                        {
                            var pl = DefPlaneFromJson(sk["plane"] as JObject);
                            var local = Transform.Identity;
                            local.Origin = pl.Origin;
                            local.BasisX = pl.XVec;
                            local.BasisY = pl.YVec;
                            local.BasisZ = pl.Normal;
                            var inv = local.Inverse;
                            var loops = new CurveArrArray();
                            foreach (JArray loop in (sk["profile"] as JArray ?? new JArray()).OfType<JArray>())
                            {
                                var world = DefCurveArrayToCurves(loop);
                                var ca = new CurveArray();
                                foreach (Curve c in world) ca.Append(c.CreateTransformed(inv));
                                if (ca.Size > 0) loops.Append(ca);
                            }
                            if (loops.Size == 0) throw new ToolFailure("Swept blend profile has no curves.");
                            return familyDoc.Application.Create.NewCurveLoopsProfile(loops);
                        };
                        SweepProfile bottomProfile = null;
                        SweepProfile topProfile = null;
                        if (bottomSketch != null) bottomProfile = buildProfile(bottomSketch);
                        else
                        {
                            var bpf = (string)form["bottomProfileFamily"] ?? "";
                            var bpt = (string)form["bottomProfileType"] ?? "";
                            Dictionary<string, FamilySymbol> bsyms = null;
                            FamilySymbol bsym = null;
                            if (loadedFamilies.TryGetValue(bpf, out bsyms) && bsyms != null && !bsyms.TryGetValue(bpt, out bsym)) bsym = bsyms.Values.FirstOrDefault();
                            if (bsym == null) throw new ToolFailure("Swept blend bottom profile family <" + bpf + "> is not available.");
                            bottomProfile = familyDoc.Application.Create.NewFamilySymbolProfile(bsym);
                        }
                        if (topSketch != null) topProfile = buildProfile(topSketch);
                        else
                        {
                            var tpf = (string)form["topProfileFamily"] ?? "";
                            var tpt = (string)form["topProfileType"] ?? "";
                            Dictionary<string, FamilySymbol> tsyms = null;
                            FamilySymbol tsym = null;
                            if (loadedFamilies.TryGetValue(tpf, out tsyms) && tsyms != null && !tsyms.TryGetValue(tpt, out tsym)) tsym = tsyms.Values.FirstOrDefault();
                            if (tsym == null) throw new ToolFailure("Swept blend top profile family <" + tpf + "> is not available.");
                            topProfile = familyDoc.Application.Create.NewFamilySymbolProfile(tsym);
                        }
                        familyDoc.FamilyCreate.NewSweptBlend(solid, pathCurve, pathSp, bottomProfile, topProfile);
                    }
                    else
                    {
                        throw new ToolFailure("Form kind \"" + kind + "\" is not supported yet.");
                    }
                }, warnings, problems, "Form " + ((string)form["kind"] ?? "?"));
                if (ok) formsCreated++; else formsFailed++;
            }
            summary["formsCreated"] = formsCreated;
            summary["formsFailed"] = formsFailed;

            // Connectors, each isolated in its own transaction.
            int connectorsCreated = 0, connectorsFailed = 0;
            foreach (JObject cDef in (definition["connectors"] as JArray ?? new JArray()).OfType<JObject>())
            {
                ct.ThrowIfCancellationRequested();
                var ok = TryDefTransaction(familyDoc, "RevitIntelligentChat: family connector", () =>
                {
                    var origin = ToXyz(cDef["origin"]);
                    var dir = DefDir(cDef["direction"]);
                    if (dir == null || dir.GetLength() < 1e-9) dir = XYZ.BasisZ;
                    dir = dir.Normalize();
                    var faceRef = DefFindConnectorFace(familyDoc, origin, dir);
                    if (faceRef == null)
                    {
                        faceRef = DefCreateConnectorHelperFace(familyDoc, origin, dir, cDef, view);
                    }
                    if (faceRef == null)
                        throw new ToolFailure("No planar form face was found at the connector plane.");
                    var domain = (string)cDef["domain"] ?? "";
                    var sysClass = (string)cDef["systemClassification"] ?? "";
                    ConnectorElement connector = null;
                    if (domain == "DomainPiping")
                    {
                        var pst = PipeSystemType.DomesticColdWater;
                        try { Enum.TryParse(sysClass, true, out pst); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        connector = ConnectorElement.CreatePipeConnector(familyDoc, pst, faceRef);
                    }
                    else if (domain == "DomainHvac")
                    {
                        var dst = DuctSystemType.SupplyAir;
                        try { Enum.TryParse(sysClass, true, out dst); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        var shape = ConnectorProfileType.Round;
                        try { Enum.TryParse((string)cDef["shape"] ?? "", true, out shape); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        connector = ConnectorElement.CreateDuctConnector(familyDoc, dst, shape, faceRef);
                    }
                    else if (domain == "DomainElectrical")
                    {
                        var est = ElectricalSystemType.PowerBalanced;
                        try { Enum.TryParse(sysClass, true, out est); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        var assocPre = cDef["associations"] as JObject;
                        if (assocPre != null && assocPre["Load Classification"] != null)
                        {
                            FamilyParameter loadFp;
                            if (paramsByName.TryGetValue((string)assocPre["Load Classification"] ?? "", out loadFp) && loadFp.StorageType == StorageType.ElementId)
                            {
                                try
                                {
                                    var lc = new FilteredElementCollector(familyDoc).OfClass(typeof(ElectricalLoadClassification)).OfType<ElectricalLoadClassification>().FirstOrDefault();
                                    if (lc == null) lc = ElectricalLoadClassification.Create(familyDoc, "Default");
                                    if (lc != null) fm.Set(loadFp, lc.Id);
                                }
                                catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            }
                        }
                        connector = ConnectorElement.CreateElectricalConnector(familyDoc, est, faceRef);
                    }
                    else if (domain == "DomainCableTrayConduit")
                    {
                        var cls = (string)cDef["class"] ?? "";
                        if (cls.IndexOf("CableTray", StringComparison.OrdinalIgnoreCase) >= 0)
                            connector = ConnectorElement.CreateCableTrayConnector(familyDoc, faceRef);
                        else
                            connector = ConnectorElement.CreateConduitConnector(familyDoc, faceRef);
                    }
                    else throw new ToolFailure("Connector domain \"" + domain + "\" is not supported.");
                    if (connector == null) throw new ToolFailure("Revit did not create the connector.");
                    try
                    {
                        var cd = connector.CoordinateSystem.BasisZ;
                        if (cd != null && cd.DotProduct(dir) < 0) connector.FlipDirection();
                    }
                    catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    if (cDef["isPrimary"] != null && (bool)cDef["isPrimary"])
                    {
                        try { connector.AssignAsPrimary(); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    }
                    var assoc = cDef["associations"] as JObject;
                    if (assoc != null)
                    {
                        foreach (var prop in assoc.Properties())
                        {
                            FamilyParameter fp;
                            if (!paramsByName.TryGetValue((string)prop.Value ?? "", out fp)) continue;
                            Parameter cp = null;
                            try
                            {
                                foreach (Parameter pp in connector.Parameters)
                                    if (pp != null && pp.Definition != null && string.Equals(pp.Definition.Name ?? "", prop.Name, StringComparison.OrdinalIgnoreCase))
                                    { cp = pp; break; }
                            }
                            catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            if (cp == null)
                            {
                                try
                                {
                                    BuiltInParameter bip;
                                    if (Enum.TryParse(prop.Name, true, out bip))
                                        cp = connector.get_Parameter(bip);
                                }
                                catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            }
                            if (cp != null)
                            {
                                try { fm.AssociateElementParameterToFamilyParameter(cp, fp); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            }
                        }
                    }
                }, warnings, problems, "Connector");
                if (ok) connectorsCreated++; else connectorsFailed++;
            }
            summary["connectorsCreated"] = connectorsCreated;
            summary["connectorsFailed"] = connectorsFailed;

            int nestedCreated = 0, nestedFailed = 0;
            var placeView = DefActiveView(familyDoc);
            foreach (JObject niJson in (definition["nestedInstances"] as JArray ?? new JArray()).OfType<JObject>())
            {
                ct.ThrowIfCancellationRequested();
                var ok = TryDefTransaction(familyDoc, "RevitIntelligentChat: family nested instance", () =>
                {
                    var famName = (string)niJson["family"] ?? "";
                    var typeName = (string)niJson["type"] ?? "";
                    Dictionary<string, FamilySymbol> syms;
                    FamilySymbol sym = null;
                    if (!loadedFamilies.TryGetValue(famName, out syms) || syms == null || syms.Count == 0)
                        throw new ToolFailure("Nested family \"" + famName + "\" is not loaded.");
                    if (!syms.TryGetValue(typeName, out sym)) sym = syms.Values.FirstOrDefault();
                    if (sym == null) throw new ToolFailure("Nested family type \"" + typeName + "\" was not found.");
                    if (placeView == null) throw new ToolFailure("No view is available for nested family placement.");
                    try { if (!sym.IsActive) sym.Activate(); } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    var origin = ToXyz(niJson["origin"]);
                    var bx = DefDir(niJson["basisX"]);
                    var by = DefDir(niJson["basisY"]);
                    var bz = DefDir(niJson["basisZ"]);
                    FamilyInstance inst = null;
                    var placementType = sym.Family != null ? sym.Family.FamilyPlacementType : FamilyPlacementType.ViewBased;
                    if (placementType == FamilyPlacementType.ViewBased)
                    {
                        View annotationView = null;
                        var views = new FilteredElementCollector(familyDoc).OfClass(typeof(View)).Cast<View>()
                            .Where(v => v != null && !v.IsTemplate && v.ViewType != ViewType.ProjectBrowser && v.ViewType != ViewType.ThreeD).ToList();
                        bool parentIs2D = false;
                        try { parentIs2D = familyDoc.OwnerFamily != null && familyDoc.OwnerFamily.FamilyPlacementType == FamilyPlacementType.ViewBased; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        if (parentIs2D)
                        {
                            annotationView = views.FirstOrDefault(v => v.ViewType == ViewType.DrawingSheet)
                                ?? views.FirstOrDefault(v => v.ViewType == ViewType.FloorPlan || v.ViewType == ViewType.CeilingPlan)
                                ?? views.FirstOrDefault(v => v.ViewType == ViewType.Detail || v.ViewType == ViewType.Section);
                        }
                        else
                        {
                            annotationView = views.FirstOrDefault(v => v.ViewType == ViewType.FloorPlan || v.ViewType == ViewType.CeilingPlan)
                                ?? views.FirstOrDefault(v => v.ViewType == ViewType.Detail || v.ViewType == ViewType.Section)
                                ?? views.FirstOrDefault(v => v.ViewType == ViewType.DrawingSheet);
                        }
                        if (annotationView == null) annotationView = placeView;
                        inst = familyDoc.FamilyCreate.NewFamilyInstance(origin, sym, annotationView);
                    }
                    else if (placementType == FamilyPlacementType.WorkPlaneBased)
                    {
                        ReferencePlane hostPlane = null;
                        try
                        {
                            var wantNormal = bz != null && bz.GetLength() > 1e-9 ? bz.Normalize() : XYZ.BasisZ;
                            foreach (var rp in new FilteredElementCollector(familyDoc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>())
                            {
                                try
                                {
                                    var pl = rp.GetPlane();
                                    if (Math.Abs(pl.Normal.DotProduct(wantNormal)) < 0.999) continue;
                                    if (Math.Abs((origin - pl.Origin).DotProduct(pl.Normal)) > FromMm(1)) continue;
                                    hostPlane = rp;
                                    break;
                                }
                                catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            }
                        }
                        catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                        var createdHostPlane = false;
                        if (hostPlane == null)
                        {
                            var wantNormal = bz != null && bz.GetLength() > 1e-9 ? bz.Normalize() : XYZ.BasisZ;
                            var xVec = bx != null && bx.GetLength() > 1e-9 ? bx.Normalize() : XYZ.BasisX;
                            var yVec = wantNormal.CrossProduct(xVec);
                            if (yVec.GetLength() < 1e-9) yVec = wantNormal.CrossProduct(XYZ.BasisX);
                            yVec = yVec.Normalize();
                            var second = origin + xVec;
                            var third = origin + yVec;
                            hostPlane = familyDoc.FamilyCreate.NewReferencePlane2(origin, second, third, placeView);
                            createdHostPlane = hostPlane != null;
                        }
                        if (hostPlane == null)
                            throw new ToolFailure("No reference plane matches the work-plane based nested instance placement.");
                        var dirVec = bx != null && bx.GetLength() > 1e-9 ? bx.Normalize() : XYZ.BasisX;
                        inst = familyDoc.FamilyCreate.NewFamilyInstance(hostPlane.GetReference(), origin, dirVec, sym);
                    }
                    else if (placementType == FamilyPlacementType.OneLevelBased || placementType == FamilyPlacementType.TwoLevelsBased)
                    {
                        inst = familyDoc.FamilyCreate.NewFamilyInstance(origin, sym, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
                    }
                    else
                    {
                        inst = familyDoc.FamilyCreate.NewFamilyInstance(origin, sym, placeView);
                    }
                    if (inst == null) throw new ToolFailure("Revit did not create the nested family instance.");
                    if (placementType != FamilyPlacementType.ViewBased && placementType != FamilyPlacementType.WorkPlaneBased)
                    {
                        var angle = bx != null && by != null ? Math.Atan2(bx.Y, bx.X) : 0;
                        if (Math.Abs(angle) > 1e-6)
                        {
                            var axis = Line.CreateBound(origin, origin + (bz != null && bz.GetLength() > 1e-9 ? bz.Normalize() : XYZ.BasisZ));
                            ElementTransformUtils.RotateElement(familyDoc, inst.Id, axis, angle);
                        }
                    }
                    if (niJson["mirrored"] != null && (bool)niJson["mirrored"])
                    {
                        try
                        {
                            // Mirror in place to keep a single instance; the basis rotation above already aligns its orientation.
                            ElementTransformUtils.MirrorElements(familyDoc, new List<ElementId> { inst.Id }, Plane.CreateByNormalAndOrigin(XYZ.BasisX, origin), false);
                        }
                        catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                    }
                }, warnings, problems, "Nested instance " + ((string)niJson["family"] ?? ""));
                if (ok) nestedCreated++; else nestedFailed++;
            }
            summary["nestedInstancesCreated"] = nestedCreated;
            summary["nestedInstancesFailed"] = nestedFailed;
            int filledCreated = 0, filledFailed = 0, filledSkipped = 0;
            foreach (JObject frJson in (definition["filledRegions"] as JArray ?? new JArray()).OfType<JObject>())
            {
                ct.ThrowIfCancellationRequested();
                var frTypeName = (string)frJson["typeName"] ?? "";
                var frMasking = frJson["isMasking"] != null && (bool)frJson["isMasking"];
                var frTypeId = DefFilledRegionTypeId(familyDoc, frTypeName, frMasking);
                if (frTypeId == null)
                {
                    filledSkipped++;
                    var fw = "Filled region skipped: the family template has no FilledRegionType and Revit cannot create one in a family document.";
                    if (!warnings.Contains(fw)) warnings.Add(fw);
                    continue;
                }
                var ok = TryDefTransaction(familyDoc, "RevitIntelligentChat: family filled region", () =>
                {
                    var frView = DefActiveView(familyDoc);
                    if (frView == null) throw new ToolFailure("No view supports filled region creation.");
                    var typeName = frTypeName;
                    var masking = frMasking;
                    var typeId = frTypeId;
                    var loops = new List<CurveLoop>();
                    foreach (JArray loopJson in (frJson["loops"] as JArray ?? new JArray()).OfType<JArray>())
                    {
                        var ca = DefCurveArrayToCurves(loopJson);
                        if (ca.Size == 0) continue;
                        var cl = new CurveLoop();
                        foreach (Curve c in ca) cl.Append(c);
                        loops.Add(cl);
                    }
                    if (loops.Count == 0) throw new ToolFailure("Filled region has no boundary loops.");
                    FilledRegion.Create(familyDoc, typeId, frView.Id, loops);
                }, warnings, problems, "FilledRegion");
                if (ok) filledCreated++; else filledFailed++;
            }
            int textsCreated = 0, textsFailed = 0, textsReused = 0;
            var existingTextNotes = new List<TextNote>();
            try
            {
                foreach (TextNote tn in new FilteredElementCollector(familyDoc).OfClass(typeof(TextNote)).Cast<TextNote>())
                    if (tn != null) existingTextNotes.Add(tn);
            }
            catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
            int reuseIndex = 0;
            foreach (JObject textJson in (definition["texts"] as JArray ?? new JArray()).OfType<JObject>())
            {
                ct.ThrowIfCancellationRequested();
                var kind = ((string)textJson["kind"] ?? "").ToLowerInvariant();
                var typeClass = (string)textJson["typeClass"] ?? "";
                var className = (string)textJson["class"] ?? "";
                var isLabel = string.Equals(typeClass, "TextElementType", StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(className, "TextElement", StringComparison.OrdinalIgnoreCase) && kind == "textelement");
                if (isLabel)
                {
                    textsFailed++;
                    var lw = "Annotation label text is not recreated yet.";
                    if (!warnings.Contains(lw)) warnings.Add(lw);
                    continue;
                }
                var text = (string)textJson["text"] ?? "";
                text = text.TrimEnd('\r', '\n');
                var coord = ToXyz(textJson["coord"]);
                var typeName = (string)textJson["typeName"] ?? "";
                if (reuseIndex < existingTextNotes.Count)
                {
                    var existingTn = existingTextNotes[reuseIndex];
                    if (existingTn != null && existingTn.IsValidObject)
                    {
                        reuseIndex++;
                        var okReuse = TryDefTransaction(familyDoc, "RevitIntelligentChat: update family text", () =>
                        {
                            existingTn.Text = text;
                            try { existingTn.Coord = coord; } catch (Exception defEx) { DefCreateNote(defEx, "ApplyFamilyDefinitionCore"); }
                            var typeId = DefTextTypeId(familyDoc, typeName);
                            if (typeId != null)
                            {
                                try { existingTn.ChangeTypeId(typeId); }
                                catch (Exception defEx) { DefCreateNote(defEx, "Text type"); }
                            }
                        }, warnings, problems, "Text");
                        if (okReuse) { textsReused++; textsCreated++; continue; }
                    }
                }
                var ok = TryDefTransaction(familyDoc, "RevitIntelligentChat: family text", () =>
                {
                    var typeId = DefTextTypeId(familyDoc, typeName);
                    if (typeId == null) throw new ToolFailure("No text note type is available in the family template.");
                    var tv = DefViewForText(familyDoc, textJson);
                    if (tv == null) throw new ToolFailure("No view is available for the text note.");
                    TextNote.Create(familyDoc, tv.Id, coord, text, typeId);
                }, warnings, problems, "Text");
                if (ok) textsCreated++; else textsFailed++;
            }
            summary["filledRegionsCreated"] = filledCreated;
            summary["filledRegionsFailed"] = filledFailed;
            summary["filledRegionsSkipped"] = filledSkipped;
            summary["textsCreated"] = textsCreated;
            summary["textsReused"] = textsReused;
            summary["textsFailed"] = textsFailed;
            return summary;
        }

        private static double FormDouble(JObject obj, string name, double fallback)
        {
            var t = obj?[name];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            try { return t.Value<double>(); } catch (Exception defEx) { DefCreateNote(defEx, "FormDouble"); return fallback; }
        }
    }
}

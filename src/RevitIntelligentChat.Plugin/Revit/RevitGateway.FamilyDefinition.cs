using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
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
        [ThreadStatic]
        private static List<string> _defActiveProblems;

        private static void DefNote(Exception ex, string context)
        {
            var list = _defActiveProblems;
            if (list == null) return;
            var message = context + ": " + (ex != null ? ex.Message : "unknown error");
            if (list.Count < 200 && !list.Contains(message)) list.Add(message);
        }


        private sealed class DefinitionExtractionBudget
        {
            public readonly Stopwatch Watch = Stopwatch.StartNew();
            public readonly Dictionary<string, JObject> FamilyCache = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Reasons = new List<string>();
            public CancellationToken Cancellation;
            public int NestedEntries;
            public bool Truncated;
            public bool TimedOut;

            public bool ShouldStop()
            {
                if (Cancellation.CanBeCanceled && Cancellation.IsCancellationRequested)
                    throw new OperationCanceledException(Cancellation);
                if (!TimedOut && Watch.ElapsedMilliseconds >= RevitFamilyDefinitionLimits.MaxExtractionMilliseconds)
                {
                    TimedOut = true;
                    Truncate("time limit reached (" + RevitFamilyDefinitionLimits.MaxExtractionMilliseconds + " ms)");
                }
                return TimedOut;
            }

            public void Truncate(string reason)
            {
                if (string.IsNullOrEmpty(reason)) return;
                Truncated = true;
                if (!Reasons.Contains(reason)) Reasons.Add(reason);
            }
        }

        private static JObject DefPoint(XYZ p)
        {
            if (p == null) return null;
            return new JObject
            {
                ["x"] = Math.Round(p.X * MmPerFoot, 7),
                ["y"] = Math.Round(p.Y * MmPerFoot, 7),
                ["z"] = Math.Round(p.Z * MmPerFoot, 7),
            };
        }

        private static JObject DefVector(XYZ p)
        {
            if (p == null) return null;
            return new JObject
            {
                ["x"] = Math.Round(p.X, 10),
                ["y"] = Math.Round(p.Y, 10),
                ["z"] = Math.Round(p.Z, 10),
            };
        }

        private static JObject DefPlane(Plane plane)
        {
            if (plane == null) return null;
            return new JObject
            {
                ["origin"] = DefPoint(plane.Origin),
                ["normal"] = DefVector(plane.Normal),
                ["xDir"] = DefVector(plane.XVec),
                ["yDir"] = DefVector(plane.YVec),
            };
        }

        private static JObject DefCurve(Curve curve)
        {
            if (curve == null) return null;
            if (curve is Line line)
            {
                return new JObject
                {
                    ["type"] = "line",
                    ["p0"] = DefPoint(line.GetEndPoint(0)),
                    ["p1"] = DefPoint(line.GetEndPoint(1)),
                };
            }
            if (curve is Arc arc)
            {
                var obj = new JObject { ["type"] = "arc" };
                bool arcClosed;
#if REVIT2021_OR_LATER
                arcClosed = arc.IsClosed;
#else
                arcClosed = !arc.IsBound;
                if (!arcClosed)
                {
                    try
                    {
                        var ap0 = arc.GetEndParameter(0);
                        var ap1 = arc.GetEndParameter(1);
                        arcClosed = Math.Abs((ap1 - ap0) - Math.PI * 2) < 1e-6;
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefCurve"); }
                }
#endif
                if (arcClosed)
                {
                    obj["cyclic"] = true;
                    obj["center"] = DefPoint(arc.Center);
                    obj["radius"] = Math.Round(arc.Radius * MmPerFoot, 7);
                    obj["xDir"] = DefVector(arc.XDirection);
                    obj["yDir"] = DefVector(arc.YDirection);
                    double start = 0.0, end = Math.PI * 2;
                    if (arc.IsBound)
                    {
                        try
                        {
                            start = arc.GetEndParameter(0);
                            end = arc.GetEndParameter(1);
                            if (end <= start) { start = 0.0; end = Math.PI * 2; }
                        }
                        catch (Exception defEx) { DefNote(defEx, "DefCurve arc parameters"); start = 0.0; end = Math.PI * 2; }
                    }
                    obj["start"] = start;
                    obj["end"] = end;
                }
                else
                {
                    obj["p0"] = DefPoint(arc.GetEndPoint(0));
                    obj["p1"] = DefPoint(arc.GetEndPoint(1));
                    obj["mid"] = DefPoint(arc.Evaluate(0.5, true));
                }
                return obj;
            }
            if (curve is Ellipse ellipse)
            {
                return new JObject
                {
                    ["type"] = "ellipse",
                    ["center"] = DefPoint(ellipse.Center),
                    ["radiusX"] = Math.Round(ellipse.RadiusX * MmPerFoot, 7),
                    ["radiusY"] = Math.Round(ellipse.RadiusY * MmPerFoot, 7),
                    ["xDir"] = DefVector(ellipse.XDirection),
                    ["yDir"] = DefVector(ellipse.YDirection),
                    ["start"] = ellipse.GetEndParameter(0),
                    ["end"] = ellipse.GetEndParameter(1),
                };
            }
            if (curve is HermiteSpline hermite)
            {
                var pts = new JArray();
                try { foreach (var pt in hermite.ControlPoints) pts.Add(DefPoint(pt)); } catch (Exception defEx) { DefNote(defEx, "DefCurve"); }
                return new JObject
                {
                    ["type"] = "hermite",
                    ["controlPoints"] = pts,
                    ["periodic"] = hermite.IsPeriodic,
                };
            }
            if (curve is NurbSpline nurb)
            {
                var pts = new JArray();
                var weights = new JArray();
                try { foreach (var pt in nurb.CtrlPoints) pts.Add(DefPoint(pt)); } catch (Exception defEx) { DefNote(defEx, "DefCurve"); }
                try { foreach (var w in nurb.Weights) weights.Add(w); } catch (Exception defEx) { DefNote(defEx, "DefCurve"); }
                return new JObject
                {
                    ["type"] = "nurb",
                    ["controlPoints"] = pts,
                    ["weights"] = weights,
                    ["rational"] = nurb.isRational,
                    ["degree"] = nurb.Degree,
                };
            }
            var tess = new JArray();
            try { foreach (var pt in curve.Tessellate()) tess.Add(DefPoint(pt)); } catch (Exception defEx) { DefNote(defEx, "DefCurve"); }
            return new JObject { ["type"] = "polyline", ["points"] = tess };
        }

        private static JArray DefCurveArray(CurveArray curves)
        {
            var arr = new JArray();
            if (curves == null) return arr;
            foreach (Curve c in curves)
                arr.Add(DefCurve(c));
            return arr;
        }

        private static JArray DefCurveArrArray(CurveArrArray loops)
        {
            var arr = new JArray();
            if (loops == null) return arr;
            foreach (CurveArray loop in loops)
                arr.Add(DefCurveArray(loop));
            return arr;
        }

        private static JArray DefCurveLoops(IList<CurveLoop> loops)
        {
            var arr = new JArray();
            if (loops == null) return arr;
            foreach (var loop in loops)
            {
                var loopArr = new JArray();
                if (loop == null) continue;
                foreach (Curve c in loop) loopArr.Add(DefCurve(c));
                arr.Add(loopArr);
            }
            return arr;
        }

        private static JObject DefSketch(Sketch sketch)
        {
            if (sketch == null) return null;
            var obj = new JObject();
            try { if (sketch.SketchPlane != null) obj["plane"] = DefPlane(sketch.SketchPlane.GetPlane()); } catch (Exception defEx) { DefNote(defEx, "DefSketch"); }
            try { obj["profile"] = DefCurveArrArray(sketch.Profile); } catch (Exception defEx) { DefNote(defEx, "DefSketch"); }
            return obj;
        }

        private static string DefParameterGroup(FamilyParameter fp)
        {
            if (fp == null || fp.Definition == null) return "";
#if REVIT2022_OR_LATER
            try
            {
                var g = fp.Definition.GetGroupTypeId();
                if (g != null) return g.TypeId ?? "";
            }
            catch (Exception defEx) { DefNote(defEx, "DefParameterGroup"); }
#else
            try
            {
                var idef = fp.Definition as InternalDefinition;
                if (idef != null) return idef.ParameterGroup.ToString();
            }
            catch (Exception defEx) { DefNote(defEx, "DefParameterGroup"); }
#endif
            return "";
        }

        private static string DefParameterSpec(FamilyParameter fp)
        {
            if (fp == null || fp.Definition == null) return "";
#if REVIT2022_OR_LATER
            try
            {
                var t = fp.Definition.GetDataType();
                if (t != null) return t.TypeId ?? "";
            }
            catch (Exception defEx) { DefNote(defEx, "DefParameterSpec"); }
#else
            try
            {
                var idef = fp.Definition as InternalDefinition;
                if (idef != null) return idef.ParameterType.ToString();
            }
            catch (Exception defEx) { DefNote(defEx, "DefParameterSpec"); }
#endif
            return "";
        }

        private static string DefParameterBuiltIn(FamilyParameter fp)
        {
            try
            {
                var idef = fp != null ? fp.Definition as InternalDefinition : null;
                if (idef == null) return "";
#pragma warning disable 618
                var bip = idef.BuiltInParameter;
#pragma warning restore 618
                return (int)bip == -1 ? "" : bip.ToString();
            }
            catch (Exception defEx) { DefNote(defEx, "DefParameterBuiltIn"); return ""; }
        }

        private static JArray DefParameters(FamilyManager fm, List<FamilyParameter> paramList, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            foreach (FamilyParameter fp in fm.Parameters)
            {
                if (budget != null && budget.ShouldStop()) break;
                if (fp == null || fp.Definition == null) continue;
                paramList.Add(fp);
                var obj = new JObject
                {
                    ["name"] = fp.Definition.Name ?? "",
                    ["isInstance"] = fp.IsInstance,
                    ["isShared"] = fp.IsShared,
                    ["storage"] = fp.StorageType.ToString(),
                    ["spec"] = DefParameterSpec(fp),
                    ["group"] = DefParameterGroup(fp),
                };
                var builtin = DefParameterBuiltIn(fp);
                if (builtin.Length > 0) obj["builtIn"] = builtin;
                if (fp.IsShared)
                {
                    try { obj["guid"] = fp.GUID.ToString("D"); } catch (Exception defEx) { DefNote(defEx, "DefParameters"); }
                }
                try { obj["formula"] = fp.Formula ?? ""; } catch (Exception defEx) { DefNote(defEx, "DefParameters"); }
                try { obj["canAssignFormula"] = fp.CanAssignFormula; } catch (Exception defEx) { DefNote(defEx, "DefParameters"); }
                try { obj["isReporting"] = fp.IsReporting; } catch (Exception defEx) { DefNote(defEx, "DefParameters"); }
                try { obj["userModifiable"] = fp.UserModifiable; } catch (Exception defEx) { DefNote(defEx, "DefParameters"); }
                arr.Add(obj);
            }
            return arr;
        }

        private static JToken DefRawValue(FamilyType ft, FamilyParameter fp)
        {
            if (ft == null || fp == null) return JValue.CreateNull();
            try
            {
                if (!ft.HasValue(fp)) return JValue.CreateNull();
                switch (fp.StorageType)
                {
                    case StorageType.Double: return new JValue(ft.AsDouble(fp));
                    case StorageType.Integer: return new JValue(ft.AsInteger(fp));
                    case StorageType.String: return new JValue(ft.AsString(fp) ?? "");
                    case StorageType.ElementId:
                        var id = ft.AsElementId(fp);
                        return new JValue(id == null ? -1L : IdValue(id));
                }
            }
            catch (Exception defEx) { DefNote(defEx, "DefRawValue"); }
            return JValue.CreateNull();
        }

        private static JArray DefTypes(Document doc, FamilyManager fm, List<FamilyParameter> paramList, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            foreach (FamilyType ft in fm.Types)
            {
                if (budget != null && budget.ShouldStop()) break;
                if (ft == null) continue;
                var values = new JObject();
                var names = new JObject();
                foreach (var fp in paramList)
                {
                    if (fp.Definition == null) continue;
                    var name = fp.Definition.Name ?? "";
                    if (name.Length == 0) continue;
                    var tok = DefRawValue(ft, fp);
                    if (tok.Type != JTokenType.Null)
                    {
                        values[name] = tok;
                        if (fp.StorageType == StorageType.ElementId && tok.Type == JTokenType.Integer && (long)tok >= 0)
                        {
                            try
                            {
                                var elem = doc.GetElement(MakeId((long)tok));
                                if (elem != null)
                                {
                                    var en = elem.Name ?? "";
                                    if (en.Length == 0 && elem is ElementType et) en = et.Name ?? "";
                                    if (en.Length > 0) names[name] = en;
                                }
                            }
                            catch (Exception defEx) { DefNote(defEx, "DefTypes"); }
                        }
                    }
                }
                var obj = new JObject
                {
                    ["name"] = ft.Name ?? "",
                    ["values"] = values,
                };
                if (names.Count > 0) obj["valueNames"] = names;
                arr.Add(obj);
            }
            return arr;
        }

        private static JArray DefReferencePlanes(Document doc, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            foreach (ReferencePlane rp in new FilteredElementCollector(doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>())
            {
                if (budget != null && budget.ShouldStop()) break;
                if (rp == null) continue;
                try
                {
                    var obj = new JObject
                    {
                        ["name"] = rp.Name ?? "",
                        ["bubbleEnd"] = DefPoint(rp.BubbleEnd),
                        ["freeEnd"] = DefPoint(rp.FreeEnd),
                        ["normal"] = DefVector(rp.Normal),
                        ["direction"] = DefVector(rp.Direction),
                    };
                    arr.Add(obj);
                }
                catch (Exception defEx) { DefNote(defEx, "DefReferencePlanes"); }
            }
            return arr;
        }

        private static string DefCurveKind(CurveElement ce)
        {
            if (ce is SymbolicCurve) return "symbolic";
            if (ce is ModelCurve) return "model";
            if (ce is DetailCurve) return "detail";
            return "other";
        }

        private static Plane DefPlaneForCurve(Curve curve)
        {
            if (curve == null) return null;
            try
            {
                if (curve is Arc arc)
                {
                    if (arc.IsBound) return Plane.CreateByThreePoints(arc.GetEndPoint(0), arc.Evaluate(0.5, true), arc.GetEndPoint(1));
                    return Plane.CreateByOriginAndBasis(arc.Center, arc.XDirection, arc.YDirection);
                }
                if (curve is Ellipse ellipse)
                    return Plane.CreateByOriginAndBasis(ellipse.Center, ellipse.XDirection, ellipse.YDirection);
                if (curve is Line line)
                {
                    var p0 = line.GetEndPoint(0);
                    var dir = (line.GetEndPoint(1) - p0).Normalize();
                    var hint = Math.Abs(dir.DotProduct(XYZ.BasisZ)) < 0.9 ? XYZ.BasisZ : XYZ.BasisX;
                    var normal = (hint - dir * dir.DotProduct(hint)).Normalize();
                    var yDir = normal.CrossProduct(dir).Normalize();
                    return Plane.CreateByOriginAndBasis(p0, dir, yDir);
                }
                var pts = curve.Tessellate();
                if (pts != null && pts.Count >= 3)
                {
                    for (int i = 1; i + 1 < pts.Count; i++)
                    {
                        var n = (pts[i] - pts[0]).CrossProduct(pts[i + 1] - pts[0]);
                        if (n.GetLength() > 1e-9)
                        {
                            var xDir = (pts[i] - pts[0]).Normalize();
                            var normal = n.Normalize();
                            var yDir = normal.CrossProduct(xDir).Normalize();
                            return Plane.CreateByOriginAndBasis(pts[0], xDir, yDir);
                        }
                    }
                }
            }
            catch (Exception defEx) { DefNote(defEx, "DefPlaneForCurve"); }
            return null;
        }

        private static JArray DefCurves(Document doc, List<string> problems, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            var sketchCurveIds = new HashSet<long>();
            var formSketches = new Dictionary<long, Sketch>();
            try
            {
                foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    if (budget != null && budget.ShouldStop()) break;
                    try
                    {
                        if (e is Extrusion ext)
                        {
                            if (ext.Sketch != null) formSketches[IdValue(ext.Sketch.Id)] = ext.Sketch;
                        }
                        else if (e is Blend blend)
                        {
                            if (blend.BottomSketch != null) formSketches[IdValue(blend.BottomSketch.Id)] = blend.BottomSketch;
                            if (blend.TopSketch != null) formSketches[IdValue(blend.TopSketch.Id)] = blend.TopSketch;
                        }
                        else if (e is Revolution rev)
                        {
                            if (rev.Sketch != null) formSketches[IdValue(rev.Sketch.Id)] = rev.Sketch;
                        }
                        else if (e is Sweep sweep)
                        {
                            if (sweep.PathSketch != null) formSketches[IdValue(sweep.PathSketch.Id)] = sweep.PathSketch;
                            if (sweep.ProfileSketch != null) formSketches[IdValue(sweep.ProfileSketch.Id)] = sweep.ProfileSketch;
                        }
                        else if (e is SweptBlend sblend)
                        {
                            if (sblend.PathSketch != null) formSketches[IdValue(sblend.PathSketch.Id)] = sblend.PathSketch;
                            if (sblend.BottomSketch != null) formSketches[IdValue(sblend.BottomSketch.Id)] = sblend.BottomSketch;
                            if (sblend.TopSketch != null) formSketches[IdValue(sblend.TopSketch.Id)] = sblend.TopSketch;
                        }
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefCurves form sketch"); }
                }
#if REVIT2022_OR_LATER
                // Preserve sketch ownership filtering for non-form elements that exist only in newer APIs.
                try
                {
                    foreach (Sketch sketch in new FilteredElementCollector(doc).OfClass(typeof(Sketch)).Cast<Sketch>())
                    {
                        if (sketch == null) continue;
                        Element owner = null;
                        try { owner = sketch.OwnerId == null ? null : doc.GetElement(sketch.OwnerId); } catch (Exception defEx) { DefNote(defEx, "DefCurves sketch owner"); }
                        if (owner is FreeFormElement || owner is FamilyInstance) formSketches[IdValue(sketch.Id)] = sketch;
                    }
                }
                catch (Exception defEx) { DefNote(defEx, "DefCurves owner sketches"); }
#endif
                foreach (var sketch in formSketches.Values)
                {
                    if (budget != null && budget.ShouldStop()) break;
                    try
                    {
#if REVIT2022_OR_LATER
                        foreach (ElementId id in sketch.GetAllElements())
                        {
                            if (id == null) continue;
                            sketchCurveIds.Add(IdValue(id));
                        }
#else
                        // Revit 2020-2021: map sketch profile curves to their owning CurveElement through Curve.Reference.
                        if (sketch.Profile != null)
                        {
                            foreach (CurveArray loop in sketch.Profile)
                            {
                                foreach (Curve c in loop)
                                {
                                    try
                                    {
                                        var r = c.Reference;
                                        if (r != null && r.ElementId != null && IdValue(r.ElementId) >= 0)
                                            sketchCurveIds.Add(IdValue(r.ElementId));
                                    }
                                    catch (Exception defEx) { DefNote(defEx, "DefCurves sketch reference"); }
                                }
                            }
                        }
#endif
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefCurves sketch"); }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception defEx) { DefNote(defEx, "DefCurves sketches"); }
            foreach (CurveElement ce in new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).Cast<CurveElement>())
            {
                if (budget != null && budget.ShouldStop()) break;
                if (ce == null) continue;
                if (sketchCurveIds.Contains(IdValue(ce.Id))) continue;
                try
                {
                    var curve = ce.GeometryCurve;
                    if (curve == null) continue;
                    var obj = new JObject
                    {
                        ["kind"] = DefCurveKind(ce),
                        ["class"] = ce.GetType().Name,
                        ["curve"] = DefCurve(curve),
                    };
                    JObject planeObj = null;
                    try
                    {
                        if (ce.SketchPlane != null) planeObj = DefPlane(ce.SketchPlane.GetPlane());
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefCurves"); }
                    if (planeObj == null)
                    {
                        try { planeObj = DefPlane(DefPlaneForCurve(curve)); } catch (Exception defEx) { DefNote(defEx, "DefCurves"); }
                    }
                    if (planeObj != null) obj["plane"] = planeObj;
                    if (ce is ModelCurve mc)
                    {
                        try { if (mc.IsReferenceLine) obj["referenceLine"] = true; } catch (Exception defEx) { DefNote(defEx, "DefCurves"); }
                    }
                    arr.Add(obj);
                }
                catch (Exception ex) { problems.Add("Curve#" + IdValue(ce.Id) + ": " + ex.Message); }
            }
            return arr;
        }

        private static void AddForm(Document doc, Element e, JArray forms, List<string> problems)
        {
            try
            {
                if (e is Extrusion ext)
                {
                    var gf = (GenericForm)ext;
                    var obj = new JObject
                    {
                        ["kind"] = "extrusion",
                        ["solid"] = gf.IsSolid,
                        ["startOffset"] = Math.Round(ext.StartOffset * MmPerFoot, 7),
                        ["endOffset"] = Math.Round(ext.EndOffset * MmPerFoot, 7),
                        ["sketch"] = DefSketch(ext.Sketch),
                    };
                    forms.Add(obj);
                }
                else if (e is Blend blend)
                {
                    var gf = (GenericForm)blend;
                    var obj = new JObject
                    {
                        ["kind"] = "blend",
                        ["solid"] = gf.IsSolid,
                        ["bottomOffset"] = Math.Round(blend.BottomOffset * MmPerFoot, 7),
                        ["topOffset"] = Math.Round(blend.TopOffset * MmPerFoot, 7),
                        ["bottomSketch"] = DefSketch(blend.BottomSketch),
                        ["topSketch"] = DefSketch(blend.TopSketch),
                    };
                    try { obj["bottomProfile"] = DefCurveArrArray(blend.BottomProfile); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try { obj["topProfile"] = DefCurveArrArray(blend.TopProfile); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    forms.Add(obj);
                }
                else if (e is Revolution rev)
                {
                    var gf = (GenericForm)rev;
                    var obj = new JObject
                    {
                        ["kind"] = "revolution",
                        ["solid"] = gf.IsSolid,
                        ["startAngle"] = rev.StartAngle,
                        ["endAngle"] = rev.EndAngle,
                        ["sketch"] = DefSketch(rev.Sketch),
                    };
                    try
                    {
                        var axisModelLine = rev.Axis;
                        if (axisModelLine != null) obj["axis"] = DefCurve(axisModelLine.GeometryCurve);
                    }
                    catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    forms.Add(obj);
                }
                else if (e is Sweep sweep)
                {
                    var gf = (GenericForm)sweep;
                    var obj = new JObject
                    {
                        ["kind"] = "sweep",
                        ["solid"] = gf.IsSolid,
                    };
                    try { if (sweep.PathSketch != null) obj["pathSketch"] = DefSketch(sweep.PathSketch); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try
                    {
                        if (sweep.Path3d != null)
                        {
                            var loops = new JArray();
                            var all = sweep.Path3d.AllCurveLoops;
                            if (all != null)
                            {
                                foreach (CurveArray ca in all)
                                {
                                    if (ca == null) continue;
                                    loops.Add(DefCurveArray(ca));
                                }
                            }
                            obj["path3dLoops"] = loops;
                        }
                    }
                    catch (Exception ex) { problems.Add("Sweep#" + IdValue(sweep.Id) + " path3d: " + ex.Message); }
                    try { if (sweep.ProfileSketch != null) obj["profileSketch"] = DefSketch(sweep.ProfileSketch); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try
                    {
                        if (sweep.ProfileSketch != null && sweep.ProfileSketch.SketchPlane != null)
                        {
                            var pathCurves = new List<Curve>();
                            if (sweep.PathSketch != null && sweep.PathSketch.Profile != null)
                            {
                                foreach (CurveArray loop in sweep.PathSketch.Profile)
                                    foreach (Curve pc in loop) pathCurves.Add(pc);
                            }
                            if (pathCurves.Count == 0 && sweep.Path3d != null)
                            {
                                foreach (CurveArray loop in sweep.Path3d.AllCurveLoops)
                                    foreach (Curve pc in loop) pathCurves.Add(pc);
                            }
                            var profilePlane = sweep.ProfileSketch.SketchPlane.GetPlane();
                            var origin = profilePlane != null ? profilePlane.Origin : XYZ.Zero;
                            int bestIndex = 0;
                            var bestLocation = ProfilePlaneLocation.MidPoint;
                            var bestDist = double.MaxValue;
                            for (int i = 0; i < pathCurves.Count; i++)
                            {
                                var c = pathCurves[i];
                                double t = 0.5;
                                double dist = double.MaxValue;
                                try
                                {
                                    var ir = c.Project(origin);
                                    if (ir != null && ir.XYZPoint != null)
                                    {
                                        dist = ir.XYZPoint.DistanceTo(origin);
                                        if (c.IsBound)
                                        {
                                            var p0 = c.GetEndParameter(0);
                                            var p1 = c.GetEndParameter(1);
                                            if (Math.Abs(p1 - p0) > 1e-12)
                                            {
                                                t = (ir.Parameter - p0) / (p1 - p0);
                                                if (t < 0) t = 0; else if (t > 1) t = 1;
                                            }
                                        }
                                    }
                                }
                                catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                                if (dist >= bestDist) continue;
                                bestDist = dist;
                                bestIndex = i;
                                bestLocation = t < 0.25 ? ProfilePlaneLocation.Start : (t > 0.75 ? ProfilePlaneLocation.End : ProfilePlaneLocation.MidPoint);
                            }
                            obj["profileCurveIndex"] = bestIndex;
                            obj["profilePlaneLocation"] = bestLocation.ToString();
                        }
                    }
                    catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try
                    {
                        if (sweep.ProfileSymbol != null)
                        {
                            var sym = sweep.ProfileSymbol.Profile;
                            obj["profileFamily"] = sym != null && sym.Family != null ? (sym.Family.Name ?? "") : "";
                            obj["profileType"] = sym != null ? (sym.Name ?? "") : "";
                        }
                    }
                    catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    forms.Add(obj);
                }
                else if (e is SweptBlend sblend)
                {
                    var gf = (GenericForm)sblend;
                    var obj = new JObject
                    {
                        ["kind"] = "sweptBlend",
                        ["solid"] = gf.IsSolid,
                    };
                    try { if (sblend.PathSketch != null) obj["pathSketch"] = DefSketch(sblend.PathSketch); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try { if (sblend.BottomSketch != null) obj["bottomSketch"] = DefSketch(sblend.BottomSketch); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try { if (sblend.TopSketch != null) obj["topSketch"] = DefSketch(sblend.TopSketch); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try { if (sblend.SelectedPath != null) obj["selectedPath"] = DefCurve(sblend.SelectedPath); } catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try
                    {
                        var bps = sblend.BottomProfileSymbol;
                        if (bps != null && bps.Profile != null)
                        {
                            obj["bottomProfileFamily"] = bps.Profile.Family != null ? (bps.Profile.Family.Name ?? "") : "";
                            obj["bottomProfileType"] = bps.Profile.Name ?? "";
                        }
                    }
                    catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    try
                    {
                        var tps = sblend.TopProfileSymbol;
                        if (tps != null && tps.Profile != null)
                        {
                            obj["topProfileFamily"] = tps.Profile.Family != null ? (tps.Profile.Family.Name ?? "") : "";
                            obj["topProfileType"] = tps.Profile.Name ?? "";
                        }
                    }
                    catch (Exception defEx) { DefNote(defEx, "AddForm"); }
                    forms.Add(obj);
                }
                else if (e is FreeFormElement ffe)
                {
                    forms.Add(new JObject { ["kind"] = "freeform", ["class"] = e.GetType().Name, ["id"] = IdValue(ffe.Id) });
                }
                else if (e is Form form)
                {
                    forms.Add(new JObject
                    {
                        ["kind"] = "form",
                        ["solid"] = form.IsSolid,
                        ["profileCount"] = form.ProfileCount,
                        ["pathCurveCount"] = form.PathCurveCount,
                    });
                }
            }
            catch (Exception ex)
            {
                problems.Add(e.GetType().Name + "#" + IdValue(e.Id) + ": " + ex.Message);
            }
        }

        private static JArray DefConnectors(Document doc, FamilyManager fm, List<string> problems, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            foreach (ConnectorElement ce in new FilteredElementCollector(doc).OfClass(typeof(ConnectorElement)).Cast<ConnectorElement>())
            {
                if (budget != null && budget.ShouldStop()) break;
                if (ce == null) continue;
                try
                {
                    var obj = new JObject
                    {
                        ["class"] = ce.GetType().Name,
                        ["domain"] = ce.Domain.ToString(),
                        ["shape"] = ce.Shape.ToString(),
                        ["origin"] = DefPoint(ce.Origin),
                    };
                    try { obj["direction"] = DefVector(ce.CoordinateSystem.BasisZ); } catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                    try
                    {
                        var sc = ce.SystemClassification;
                        obj["systemClassification"] = sc.ToString();
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                    try { obj["isPrimary"] = ce.IsPrimary; } catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                    try { if (ce.Radius > 0) obj["radius"] = Math.Round(ce.Radius * MmPerFoot, 7); } catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                    try { if (ce.Width > 0) obj["width"] = Math.Round(ce.Width * MmPerFoot, 7); } catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                    try { if (ce.Height > 0) obj["height"] = Math.Round(ce.Height * MmPerFoot, 7); } catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                    // Parameter values and associations with family parameters on the connector element.
                    var paramVals = new JObject();
                    var assoc = new JObject();
                    try
                    {
                        foreach (Parameter p in ce.Parameters)
                        {
                            if (p == null || p.Definition == null) continue;
                            var pname = p.Definition.Name ?? "";
                            if (pname.Length == 0) continue;
                            var val = ParameterText(p);
                            if (val != null) paramVals[pname] = val;
                            if (fm != null)
                            {
                                try
                                {
                                    var fp = fm.GetAssociatedFamilyParameter(p);
                                    if (fp != null && fp.Definition != null)
                                        assoc[pname] = fp.Definition.Name ?? "";
                                }
                                catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                            }
                        }
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefConnectors"); }
                    obj["parameters"] = paramVals;
                    obj["associations"] = assoc;
                    arr.Add(obj);
                }
                catch (Exception ex) { problems.Add("Connector#" + IdValue(ce.Id) + ": " + ex.Message); }
            }
            return arr;
        }

        private static JArray DefNestedInstances(Document doc, List<string> problems, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                if (budget != null && budget.ShouldStop()) break;
                if (fi == null) continue;
                try
                {
                    var sym = fi.Symbol;
                    var tr = fi.GetTransform();
                    var obj = new JObject
                    {
                        ["family"] = sym != null && sym.Family != null ? (sym.Family.Name ?? "") : "",
                        ["type"] = sym != null ? (sym.Name ?? "") : "",
                        ["origin"] = DefPoint(tr.Origin),
                        ["basisX"] = DefVector(tr.BasisX),
                        ["basisY"] = DefVector(tr.BasisY),
                        ["basisZ"] = DefVector(tr.BasisZ),
                    };
                    try { obj["mirrored"] = fi.Mirrored; } catch (Exception defEx) { DefNote(defEx, "DefNestedInstances"); }
                    arr.Add(obj);
                }
                catch (Exception ex) { problems.Add("FamilyInstance#" + IdValue(fi.Id) + ": " + ex.Message); }
            }
            return arr;
        }

        private static JArray DefFilledRegions(Document doc, List<string> problems, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            foreach (FilledRegion fr in new FilteredElementCollector(doc).OfClass(typeof(FilledRegion)).Cast<FilledRegion>())
            {
                if (budget != null && budget.ShouldStop()) break;
                if (fr == null) continue;
                try
                {
                    var obj = new JObject();
                    try
                    {
                        var type = doc.GetElement(fr.GetTypeId()) as ElementType;
                        obj["typeName"] = type != null ? (type.Name ?? "") : "";
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefFilledRegions"); }
                    if (string.IsNullOrEmpty((string)obj["typeName"]))
                    {
                        try
                        {
                            foreach (Parameter p in fr.Parameters)
                            {
                                if (p == null || p.Definition == null) continue;
                                if (!string.Equals(p.Definition.Name ?? "", "Type Name", StringComparison.OrdinalIgnoreCase)) continue;
                                obj["typeName"] = p.AsString() ?? "";
                                break;
                            }
                        }
                        catch (Exception defEx) { DefNote(defEx, "DefFilledRegions"); }
                    }
                    try { obj["isMasking"] = fr.IsMasking; } catch (Exception defEx) { DefNote(defEx, "DefFilledRegions"); }
                    try { obj["viewId"] = IdValue(fr.OwnerViewId); } catch (Exception defEx) { DefNote(defEx, "DefFilledRegions"); }
                    try { obj["loops"] = DefCurveLoops(fr.GetBoundaries()); } catch (Exception defEx) { DefNote(defEx, "DefFilledRegions"); }
                    arr.Add(obj);
                }
                catch (Exception ex) { problems.Add("FilledRegion#" + IdValue(fr.Id) + ": " + ex.Message); }
            }
            return arr;
        }

        private static JArray DefTextElements(Document doc, List<string> problems, DefinitionExtractionBudget budget = null)
        {
            var arr = new JArray();
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (budget != null && budget.ShouldStop()) break;
                try
                {
                    if (e is TextElement te)
                    {
                        var obj = new JObject
                        {
                            ["kind"] = e is TextNote ? "textNote" : "textElement",
                            ["text"] = te.Text ?? "",
                            ["coord"] = DefPoint(te.Coord),
                            ["baseDirection"] = DefVector(te.BaseDirection),
                            ["upDirection"] = DefVector(te.UpDirection),
                            ["class"] = e.GetType().Name,
                        };
                        var type = doc.GetElement(te.GetTypeId()) as ElementType;
                        if (type != null)
                        {
                            obj["typeName"] = type.Name ?? "";
                            obj["typeClass"] = type.GetType().Name;
                        }
                        try
                        {
                            var viewId = te.OwnerViewId;
                            if (viewId != null && IdValue(viewId) >= 0)
                            {
                                obj["ownerViewId"] = IdValue(viewId);
                                var v = doc.GetElement(viewId) as View;
                                if (v != null)
                                {
                                    obj["ownerViewName"] = v.Name ?? "";
                                    obj["ownerViewType"] = v.ViewType.ToString();
                                }
                            }
                        }
                        catch (Exception defEx) { DefNote(defEx, "DefTextElements"); }
                        arr.Add(obj);
                    }
                }
                catch (Exception ex) { problems.Add("Text#" + IdValue(e.Id) + ": " + ex.Message); }
            }
            return arr;
        }

        private static JArray DefEmbeddedFamilies(Document doc, int depth, HashSet<string> stack, List<string> problems, bool profilesOnly, DefinitionExtractionBudget budget)
        {
            budget = budget ?? new DefinitionExtractionBudget();
            var arr = new JArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var families = new List<Family>();
            try
            {
                if (profilesOnly)
                {
                    foreach (Sweep sw in new FilteredElementCollector(doc).OfClass(typeof(Sweep)).Cast<Sweep>())
                    {
                        if (budget.ShouldStop()) break;
                        try
                        {
                            var ps = sw.ProfileSymbol;
                            var sym = ps != null ? ps.Profile : null;
                            var fam = sym != null ? sym.Family : null;
                            if (fam != null) families.Add(fam);
                        }
                        catch (Exception defEx) { DefNote(defEx, "DefEmbeddedFamilies"); }
                    }
                    foreach (SweptBlend sb in new FilteredElementCollector(doc).OfClass(typeof(SweptBlend)).Cast<SweptBlend>())
                    {
                        if (budget.ShouldStop()) break;
                        try
                        {
                            var bp = sb.BottomProfileSymbol;
                            var bfam = bp != null && bp.Profile != null && bp.Profile.Family != null ? bp.Profile.Family : null;
                            if (bfam != null) families.Add(bfam);
                            var tp = sb.TopProfileSymbol;
                            var tfam = tp != null && tp.Profile != null && tp.Profile.Family != null ? tp.Profile.Family : null;
                            if (tfam != null) families.Add(tfam);
                        }
                        catch (Exception defEx) { DefNote(defEx, "DefEmbeddedFamilies"); }
                    }
                }
                else
                {
                    foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
                    {
                        if (budget.ShouldStop()) break;
                        try
                        {
                            var fam = fi.Symbol != null ? fi.Symbol.Family : null;
                            if (fam != null) families.Add(fam);
                        }
                        catch (Exception defEx) { DefNote(defEx, "DefEmbeddedFamilies"); }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception defEx) { DefNote(defEx, "DefEmbeddedFamilies"); }
            foreach (var fam in families)
            {
                Document nd = null;
                try
                {
                    if (budget.ShouldStop()) break;
                    var name = fam.Name ?? "";
                    if (name.Length == 0 || !seen.Add(name)) continue;
                    if (doc.OwnerFamily != null && fam.Id == doc.OwnerFamily.Id) continue;
                    if (stack.Contains(name)) continue;
                    JObject cached;
                    if (budget.FamilyCache.TryGetValue(name, out cached) && cached != null)
                    {
                        if (budget.NestedEntries >= RevitFamilyDefinitionLimits.MaxNestedFamilies)
                        {
                            budget.Truncate("nested family limit of " + RevitFamilyDefinitionLimits.MaxNestedFamilies + " reached; remaining nested families omitted");
                            break;
                        }
                        budget.NestedEntries++;
                        var cachedCopy = (JObject)cached.DeepClone();
                        cachedCopy["familyName"] = name;
                        arr.Add(new JObject
                        {
                            ["familyName"] = name,
                            ["definition"] = cachedCopy,
                        });
                        continue;
                    }
                    if (budget.NestedEntries >= RevitFamilyDefinitionLimits.MaxNestedFamilies)
                    {
                        budget.Truncate("nested family limit of " + RevitFamilyDefinitionLimits.MaxNestedFamilies + " reached; remaining nested families omitted");
                        break;
                    }
                    budget.NestedEntries++;
                    nd = doc.EditFamily(fam);
                    if (nd == null || !nd.IsFamilyDocument) continue;
                    stack.Add(name);
                    JObject def;
                    try
                    {
                        def = BuildFamilyDefinition(nd, true, false, depth + 1, stack, budget);
                    }
                    finally
                    {
                        stack.Remove(name);
                    }
                    def["familyName"] = name;
                    try
                    {
                        var fcat = fam.FamilyCategory;
                        if (fcat != null)
                        {
                            def["categoryId"] = IdValue(fcat.Id);
                            def["categoryName"] = fcat.Name ?? "";
                        }
                        def["placementType"] = fam.FamilyPlacementType.ToString();
                    }
                    catch (Exception defEx) { DefNote(defEx, "DefEmbeddedFamilies category"); }
                    budget.FamilyCache[name] = (JObject)def.DeepClone();
                    arr.Add(new JObject
                    {
                        ["familyName"] = name,
                        ["definition"] = def,
                    });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { problems.Add("Embedded family: " + ex.Message); }
                finally
                {
                    if (nd != null) { try { nd.Close(false); } catch (Exception defEx) { DefNote(defEx, "DefEmbeddedFamilies close"); } }
                }
            }
            return arr;
        }

        private static JObject BuildFamilyDefinition(Document doc, bool includeGeometry, bool summaryOnly)
        {
            return BuildFamilyDefinition(doc, includeGeometry, summaryOnly, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new DefinitionExtractionBudget());
        }

        private static JObject BuildFamilyDefinition(Document doc, bool includeGeometry, bool summaryOnly, int depth, HashSet<string> stack, DefinitionExtractionBudget budget)
        {
            if (doc == null || !doc.IsFamilyDocument)
                throw new ToolFailure("The document is not a Revit family document.");
            var fm = doc.FamilyManager;
            if (fm == null)
                throw new ToolFailure("The family document has no FamilyManager.");
            budget = budget ?? new DefinitionExtractionBudget();
            var problems = new List<string>();
            var previousProblems = _defActiveProblems;
            _defActiveProblems = problems;
            try
            {
                var result = new JObject { ["format"] = 1 };
                var localReasons = new List<string>();
                var truncatedSections = new JObject();
                var truncatedKept = new JObject();
                var fam = doc.OwnerFamily;
                string famName = "";
                if (fam != null)
                {
                    famName = fam.Name ?? "";
                    result["familyName"] = famName;
                    try
                    {
                        result["categoryId"] = IdValue(fam.FamilyCategory.Id);
                        result["categoryName"] = fam.FamilyCategory.Name ?? "";
                    }
                    catch (Exception defEx) { DefNote(defEx, "BuildFamilyDefinition"); }
                    try { result["placementType"] = fam.FamilyPlacementType.ToString(); } catch (Exception defEx) { DefNote(defEx, "BuildFamilyDefinition"); }
                    try { result["isInPlace"] = fam.IsInPlace; } catch (Exception defEx) { DefNote(defEx, "BuildFamilyDefinition"); }
                }
                try { result["currentType"] = fm.CurrentType != null ? (fm.CurrentType.Name ?? "") : ""; } catch (Exception defEx) { DefNote(defEx, "BuildFamilyDefinition"); }

                var paramList = new List<FamilyParameter>();
                var parameters = new JArray();
                if (!budget.ShouldStop()) parameters = DefParameters(fm, paramList, budget);
                var types = new JArray();
                if (!budget.ShouldStop()) types = DefTypes(doc, fm, paramList, budget);
                var refPlanes = new JArray();
                if (!budget.ShouldStop()) refPlanes = DefReferencePlanes(doc, budget);
                var curves = new JArray();
                if (!budget.ShouldStop()) curves = DefCurves(doc, problems, budget);
                var forms = new JArray();
                if (!budget.ShouldStop())
                {
                    foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                    {
                        if (budget.ShouldStop()) break;
                        if (e is GenericForm || e is FreeFormElement)
                            AddForm(doc, e, forms, problems);
                    }
                }
                var connectors = new JArray();
                if (!budget.ShouldStop()) connectors = DefConnectors(doc, fm, problems, budget);
                var nested = new JArray();
                if (!budget.ShouldStop()) nested = DefNestedInstances(doc, problems, budget);
                var filledRegions = new JArray();
                if (!budget.ShouldStop()) filledRegions = DefFilledRegions(doc, problems, budget);
                var texts = new JArray();
                if (!budget.ShouldStop()) texts = DefTextElements(doc, problems, budget);

                result["parameters"] = parameters;
                result["types"] = types;
                result["referencePlanes"] = refPlanes;
                result["curves"] = curves;
                result["forms"] = forms;
                result["connectors"] = connectors;
                result["nestedInstances"] = nested;
                result["filledRegions"] = filledRegions;
                result["texts"] = texts;

                Action<string, int> capSection = (section, limit) =>
                {
                    var token = result[section] as JArray;
                    if (token == null || token.Count <= limit) return;
                    var originalCount = token.Count;
                    result[section] = new JArray(token.Take(limit));
                    if (truncatedSections[section] == null) truncatedSections[section] = originalCount;
                    truncatedKept[section] = limit;
                    var label = string.IsNullOrEmpty(famName) ? "" : "family \"" + famName + "\": ";
                    var reason = label + section + " capped at " + limit + " items (original " + originalCount + ")";
                    localReasons.Add(reason);
                    budget.Truncate(reason);
                };
                capSection("curves", RevitFamilyDefinitionLimits.MaxCurvesPerFamily);
                capSection("forms", RevitFamilyDefinitionLimits.MaxFormsPerFamily);
                foreach (var section in new[] { "parameters", "types", "referencePlanes", "connectors", "nestedInstances", "filledRegions", "texts" })
                    capSection(section, RevitFamilyDefinitionLimits.MaxArrayItems);

                // Summary counts for all relevant authored element categories.
                var summary = new JObject
                {
                    ["typeCount"] = ((JArray)result["types"]).Count,
                    ["parameterCount"] = ((JArray)result["parameters"]).Count,
                    ["referencePlaneCount"] = ((JArray)result["referencePlanes"]).Count,
                    ["curveCount"] = ((JArray)result["curves"]).Count,
                    ["formCount"] = ((JArray)result["forms"]).Count,
                    ["connectorCount"] = ((JArray)result["connectors"]).Count,
                    ["nestedInstanceCount"] = ((JArray)result["nestedInstances"]).Count,
                    ["filledRegionCount"] = ((JArray)result["filledRegions"]).Count,
                    ["textCount"] = ((JArray)result["texts"]).Count,
                };
                var dims = 0; var groups = 0; var modelCurves = 0; var symbolic = 0; var detail = 0;
                try
                {
                    foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                    {
                        if (budget.ShouldStop()) break;
                        if (e is Dimension) dims++;
                        else if (e is Group) groups++;
                        else if (e is SymbolicCurve) symbolic++;
                        else if (e is ModelCurve) modelCurves++;
                        else if (e is DetailCurve) detail++;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception defEx) { DefNote(defEx, "BuildFamilyDefinition"); }
                summary["dimensionCount"] = dims;
                summary["groupCount"] = groups;
                summary["modelCurveCount"] = modelCurves;
                summary["symbolicCurveCount"] = symbolic;
                summary["detailCurveCount"] = detail;
                result["summary"] = summary;

                if (!summaryOnly && depth < RevitFamilyDefinitionLimits.MaxNestingDepth && !budget.ShouldStop())
                {
                    try { result["nestedFamilies"] = DefEmbeddedFamilies(doc, depth, stack, problems, false, budget); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception defEx) { DefNote(defEx, "BuildFamilyDefinition nested"); result["nestedFamilies"] = new JArray(); }
                    if (!budget.ShouldStop())
                    {
                        try { result["profileFamilies"] = DefEmbeddedFamilies(doc, depth, stack, problems, true, budget); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception defEx) { DefNote(defEx, "BuildFamilyDefinition profiles"); result["profileFamilies"] = new JArray(); }
                    }
                }

                if (localReasons.Count > 0 || truncatedSections.Count > 0)
                {
                    result["truncated"] = true;
                    result["truncationReasons"] = new JArray(localReasons);
                    if (truncatedSections.Count > 0)
                    {
                        result["truncatedSections"] = truncatedSections;
                        result["truncatedKept"] = truncatedKept;
                    }
                }
                if (depth == 0 && budget.Truncated)
                {
                    result["truncated"] = true;
                    var reasonArray = result["truncationReasons"] as JArray;
                    if (reasonArray == null)
                    {
                        reasonArray = new JArray();
                        result["truncationReasons"] = reasonArray;
                    }
                    foreach (var reason in budget.Reasons)
                    {
                        bool exists = false;
                        foreach (var item in reasonArray)
                        {
                            if (string.Equals((string)item, reason, StringComparison.Ordinal)) { exists = true; break; }
                        }
                        if (!exists) reasonArray.Add(reason);
                    }
                }
                if (problems.Count > 0)
                {
                    result["problemCount"] = problems.Count;
                    result["problems"] = new JArray(problems.Take(100));
                    if (problems.Count > 100) result["problemsTruncated"] = problems.Count - 100;
                }

                if (summaryOnly)
                {
                    result.Remove("revision");
                    result["referencePlanes"] = new JArray();
                    result["curves"] = new JArray();
                    result["forms"] = new JArray();
                    result["connectors"] = new JArray();
                    result["nestedInstances"] = new JArray();
                    result["filledRegions"] = new JArray();
                    result["texts"] = new JArray();
                }
                else if (!includeGeometry)
                {
                    result["curves"] = new JArray();
                    result["forms"] = new JArray();
                    result["filledRegions"] = new JArray();
                }
                return result;
            }
            finally
            {
                _defActiveProblems = previousProblems;
            }
        }

        private RevitReadResult GetFamilyDefinition(UIApplication app, JObject args, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var requestedPath = RequiredStr(args, "path");
            var path = Path.GetFullPath(requestedPath);
            if (!path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("Only .rfa family files are supported.");
            if (!File.Exists(path))
                throw new ToolFailure("Family file not found: " + path);
            var summaryOnly = Bool(args, "summaryOnly", false);
            var includeGeometry = Bool(args, "includeGeometry", true);
            Document doc = null;
            var opened = false;
            var sourceIsOpenInRevit = false;
            var unsavedChanges = false;
            try
            {
                try
                {
                    foreach (Document d in app.Application.Documents)
                    {
                        if (d == null || string.IsNullOrEmpty(d.PathName)) continue;
                        string openPath;
                        try { openPath = Path.GetFullPath(d.PathName); } catch (Exception defEx) { openPath = d.PathName; DefNote(defEx, "GetFamilyDefinition document path"); }
                        if (!string.Equals(openPath, path, StringComparison.OrdinalIgnoreCase)) continue;
                        doc = d;
                        sourceIsOpenInRevit = true;
                        try { unsavedChanges = d.IsModified; } catch (Exception defEx) { DefNote(defEx, "GetFamilyDefinition modified state"); }
                        break;
                    }
                }
                catch (Exception defEx) { DefNote(defEx, "GetFamilyDefinition open documents"); }
                if (doc == null)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
                        doc = app.Application.OpenDocumentFile(modelPath, new OpenOptions { Audit = false });
                    }
                    catch (Exception firstEx)
                    {
                        try
                        {
                            doc = app.Application.OpenDocumentFile(path);
                        }
                        catch (Exception secondEx)
                        {
                            throw new ToolFailure("Revit could not open family file " + path + ": " + secondEx.Message + " (ModelPath open attempt: " + firstEx.Message + ")");
                        }
                    }
                    opened = true;
                }
                if (doc == null || !doc.IsFamilyDocument)
                    throw new ToolFailure("The file is not a Revit family document: " + path);
                var budget = new DefinitionExtractionBudget { Cancellation = ct };
                var def = BuildFamilyDefinition(doc, includeGeometry, summaryOnly, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase), budget);
                def["sourcePath"] = path;
                def["sourceFile"] = Path.GetFileName(path);
                def["sourceIsOpenInRevit"] = sourceIsOpenInRevit;
                def["unsavedChanges"] = unsavedChanges;
                def = RevitFamilyDefinitionLimits.TrimToBudget(def);
                return RevitReadResult.FromJson(def);
            }
            finally
            {
                if (opened && doc != null)
                {
                    try { doc.Close(false); } catch (Exception defEx) { DefNote(defEx, "GetFamilyDefinition close"); }
                }
            }
        }
    }
}

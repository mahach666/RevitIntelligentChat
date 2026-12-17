using System;
using System.Collections.Generic;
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
        private static BoundingBoxXYZ RectangularCrop(View view, XYZ min, XYZ max)
        {
            if (view == null || view.IsTemplate || view is View3D || view is ViewSheet || view is ViewSchedule)
                throw new ToolFailure("Select a non-template plan, section or elevation view.");
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z) throw new ToolFailure("bboxMin must be less than or equal to bboxMax on each model axis.");
            var box = view.CropBox;
            if (box == null) throw new ToolFailure("This view does not support a crop box.");
            var manager = view.GetCropRegionShapeManager();
            if (manager == null || manager.ShapeSet || manager.Split)
                throw new ToolFailure("This view has a non-rectangular or split crop; change it manually first.");
            var inverse = box.Transform.Inverse;
            var points = new List<XYZ>();
            foreach (var x in new[] { min.X, max.X })
                foreach (var y in new[] { min.Y, max.Y })
                    foreach (var z in new[] { min.Z, max.Z })
                        points.Add(inverse.OfPoint(new XYZ(x, y, z)));
            var x0 = points.Min(p => p.X); var x1 = points.Max(p => p.X);
            var y0 = points.Min(p => p.Y); var y1 = points.Max(p => p.Y);
            if (x1 - x0 < 1e-5 || y1 - y0 < 1e-5) throw new ToolFailure("The box must have non-zero width and height in the view plane.");
            box.Min = new XYZ(x0, y0, box.Min.Z);
            box.Max = new XYZ(x1, y1, box.Max.Z);
            return box;
        }

        private RevitWritePlan PrepareSetViewCrop(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("View not found.");
            var min = ToXyz(args["bboxMin"]); var max = ToXyz(args["bboxMax"]);
            RectangularCrop(view, min, max);
            var payload = new JObject { ["viewId"] = IdValue(view.Id), ["bboxMin"] = args["bboxMin"].DeepClone(), ["bboxMax"] = args["bboxMax"].DeepClone() };
            if (args["visible"] != null && args["visible"].Type != JTokenType.Null) payload["visible"] = (bool)args["visible"];
            return Plan("Set view crop", new[] { "View: «" + view.Name + "»", "Model bounding box, mm: " + PointJson(min).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(max).ToString(Newtonsoft.Json.Formatting.None), "Existing crop depth is preserved." }, payload);
        }

        private JObject ApplySetViewCrop(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            var target = RectangularCrop(view, ToXyz(payload["bboxMin"]), ToXyz(payload["bboxMax"]));
            var expectedMin = target.Min; var expectedMax = target.Max;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: set crop", () =>
            {
                view.CropBoxActive = true;
                view.CropBox = target;
                if (payload["visible"] != null) view.CropBoxVisible = (bool)payload["visible"];
                doc.Regenerate();
                var actual = view.CropBox;
                if (actual == null || Math.Abs(actual.Min.X - expectedMin.X) > 1e-5 || Math.Abs(actual.Min.Y - expectedMin.Y) > 1e-5 ||
                    Math.Abs(actual.Max.X - expectedMax.X) > 1e-5 || Math.Abs(actual.Max.Y - expectedMax.Y) > 1e-5)
                    throw new ToolFailure("Revit did not apply the requested crop, possibly because a view template controls it.");
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["viewId"] = IdValue(view.Id), ["cropActive"] = view.CropBoxActive, ["cropVisible"] = view.CropBoxVisible };
            AddWarnings(result, warnings);
            return result;
        }
    }
}

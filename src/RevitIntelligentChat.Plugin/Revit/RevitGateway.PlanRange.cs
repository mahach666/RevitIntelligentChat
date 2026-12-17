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
        private static readonly PlanViewPlane[] RangePlanes = { PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane, PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane };
        private static readonly string[] RangeKeys = { "topOffset", "cutOffset", "bottomOffset", "depthOffset" };

        private static ViewPlan PlanForRange(Document doc, JObject args)
        {
            var view = ResolveView(doc, args) as ViewPlan;
            if (view == null || view.IsTemplate || view.GenLevel == null)
                throw new ToolFailure("Select a non-template plan view associated with a level.");
            return view;
        }

        private RevitReadResult GetPlanViewRange(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = PlanForRange(doc, args);
            var range = view.GetViewRange();
            var planes = new JArray();
            foreach (var plane in RangePlanes)
            {
                var id = range.GetLevelId(plane);
                var level = doc.GetElement(id) as Level;
                planes.Add(new JObject { ["plane"] = plane.ToString(), ["levelId"] = IdValue(id), ["levelName"] = level?.Name, ["offsetMm"] = Round(ToMm(range.GetOffset(plane))) });
            }
            return RevitReadResult.FromJson(new JObject { ["viewId"] = IdValue(view.Id), ["viewName"] = view.Name, ["associatedLevelId"] = IdValue(view.GenLevel.Id), ["associatedLevelName"] = view.GenLevel.Name, ["templateId"] = IdValue(view.ViewTemplateId), ["planes"] = planes });
        }

        private RevitWritePlan PrepareSetPlanViewRange(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = PlanForRange(doc, args);
            var values = new double[4];
            for (var i = 0; i < values.Length; i++)
            {
                var number = OptNum(args, RangeKeys[i]);
                if (!number.HasValue || double.IsNaN(number.Value) || double.IsInfinity(number.Value)) throw new ToolFailure("Specify a finite " + RangeKeys[i] + " in mm.");
                values[i] = number.Value;
            }
            if (!(values[0] > values[1] && values[1] > values[2] && values[2] >= values[3]))
                throw new ToolFailure("Offsets must satisfy top > cut > bottom >= depth.");
            var payload = new JObject { ["viewId"] = IdValue(view.Id), ["levelId"] = IdValue(view.GenLevel.Id) };
            for (var i = 0; i < values.Length; i++) payload[RangeKeys[i]] = values[i];
            return Plan("Set plan view range", new[] { "View: «" + view.Name + "»", "All planes relative to level «" + view.GenLevel.Name + "»", "Offsets, mm: top " + values[0] + ", cut " + values[1] + ", bottom " + values[2] + ", depth " + values[3], "A controlling view template may prevent the change." }, payload);
        }

        private JObject ApplySetPlanViewRange(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as ViewPlan;
            var level = doc.GetElement(MakeId((long)payload["levelId"])) as Level;
            if (view == null || level == null || view.GenLevel == null || view.GenLevel.Id != level.Id)
                throw new ToolFailure("Plan or associated level has changed.");
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: plan view range", () =>
            {
                var range = view.GetViewRange();
                for (var i = 0; i < RangePlanes.Length; i++)
                {
                    range.SetLevelId(RangePlanes[i], level.Id);
                    range.SetOffset(RangePlanes[i], FromMm((double)payload[RangeKeys[i]]));
                }
                view.SetViewRange(range);
                doc.Regenerate();
                var actual = view.GetViewRange();
                for (var i = 0; i < RangePlanes.Length; i++)
                    if (actual.GetLevelId(RangePlanes[i]) != level.Id || Math.Abs(ToMm(actual.GetOffset(RangePlanes[i])) - (double)payload[RangeKeys[i]]) > 0.01)
                        throw new ToolFailure("Revit did not apply the range; a view template may control it.");
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["viewId"] = IdValue(view.Id), ["levelId"] = IdValue(level.Id) };
            for (var i = 0; i < RangeKeys.Length; i++) result[RangeKeys[i]] = payload[RangeKeys[i]].DeepClone();
            AddWarnings(result, warnings);
            return result;
        }
    }
}

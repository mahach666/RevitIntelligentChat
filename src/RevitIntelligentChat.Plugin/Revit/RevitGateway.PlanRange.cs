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
            using var range = view.GetViewRange();
            var planes = new JArray();
            foreach (var plane in RangePlanes)
            {
                var id = range.GetLevelId(plane);
                // Special level references are not model elements. In particular Unlimited
                // shares the invalid ElementId value, so handle it before looking up a level.
                var levelName = id == PlanViewRange.Unlimited ? "Unlimited"
                    : id == PlanViewRange.LevelBelow ? "Level Below"
                    : id == PlanViewRange.LevelAbove ? "Level Above"
                    : id == PlanViewRange.Current ? "Current Level"
                    : (doc.GetElement(id) as Level)?.Name;
                planes.Add(new JObject { ["plane"] = plane.ToString(), ["levelId"] = IdValue(id), ["levelName"] = levelName, ["offsetMm"] = Round(ToMm(range.GetOffset(plane))) });
            }
            return RevitReadResult.FromJson(new JObject { ["viewId"] = IdValue(view.Id), ["viewName"] = view.Name, ["associatedLevelId"] = IdValue(view.GenLevel.Id), ["associatedLevelName"] = view.GenLevel.Name, ["templateId"] = IdValue(view.ViewTemplateId), ["planes"] = planes });
        }
    }
}

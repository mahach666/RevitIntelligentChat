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
        private static Element PaintElement(Document doc, long id)
        {
            var element = doc.GetElement(MakeId(id));
            if (element == null || element is ElementType || element is RevitLinkInstance)
                throw new ToolFailure("Select a local element instance: " + id + ".");
            return element;
        }

        private RevitReadResult ListPaintableFaces(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var id = OptLong(args, "elementId");
            if (!id.HasValue) throw new ToolFailure("Specify elementId.");
            var element = PaintElement(doc, id.Value);
            var faces = new JArray();
            var skipped = 0;
            var truncated = false;
            var geometry = element.get_Geometry(new Options { ComputeReferences = true });
            if (geometry != null)
            {
                foreach (GeometryObject obj in geometry)
                {
                    if (!(obj is Solid solid)) { if (obj is GeometryInstance) skipped++; continue; }
                    foreach (Face face in solid.Faces)
                    {
                        if (faces.Count >= 200) { truncated = true; break; }
                        try
                        {
                            if (face.Reference == null || face.Reference.ElementId != element.Id)
                            { skipped++; continue; }
                            var reference = face.Reference.ConvertToStableRepresentation(doc);
                            var painted = doc.IsPainted(element.Id, face);
                            var material = painted ? doc.GetElement(doc.GetPaintedMaterial(element.Id, face)) as Material : null;
                            var entry = new JObject
                            {
                                ["reference"] = reference,
                                ["area_m2"] = Math.Round(face.Area * 0.09290304, 4),
                                ["painted"] = painted,
                                ["paintedMaterialId"] = material == null ? (JToken)JValue.CreateNull() : new JValue(IdValue(material.Id)),
                                ["paintedMaterialName"] = material?.Name,
                            };
                            if (face is PlanarFace plane)
                                entry["normal"] = PaintPointJson(plane.FaceNormal);
                            faces.Add(entry);
                        }
                        catch (Exception) { skipped++; }
                    }
                    if (truncated) break;
                }
            }
            return RevitReadResult.FromJson(new JObject
            {
                ["elementId"] = id.Value, ["faces"] = faces, ["skippedCount"] = skipped, ["truncated"] = truncated,
                ["note"] = "Only direct solid faces are listed; geometry instances are skipped. References may change when geometry changes."
            });
        }

        private static JArray PaintPointJson(XYZ p) => new JArray(p.X, p.Y, p.Z);

        // Resolve from direct solids, not arbitrary parsed references (which can address instance or linked geometry).
        private static Dictionary<string, Face> ResolveDirectPaintFaces(Document doc, Element element, IReadOnlyCollection<string> references)
        {
            var wanted = new HashSet<string>(references, StringComparer.Ordinal);
            var found = new Dictionary<string, Face>(StringComparer.Ordinal);
            var geometry = element.get_Geometry(new Options { ComputeReferences = true });
            if (geometry != null)
                foreach (GeometryObject obj in geometry)
                    if (obj is Solid solid)
                        foreach (Face face in solid.Faces)
                        {
                            var reference = face.Reference;
                            if (reference == null || reference.ElementId != element.Id) continue;
                            var stable = reference.ConvertToStableRepresentation(doc);
                            if (!wanted.Contains(stable)) continue;
                            if (found.ContainsKey(stable))
                                throw new ToolFailure("Ambiguous face reference: " + stable);
                            found.Add(stable, face);
                        }
            if (found.Count != wanted.Count)
                throw new ToolFailure("Face reference is stale or does not belong to a direct solid of the selected element.");
            return found;
        }

        private static long PaintedMaterialId(Document doc, Element element, Face face) =>
            doc.IsPainted(element.Id, face) ? IdValue(doc.GetPaintedMaterial(element.Id, face)) : IdValue(ElementId.InvalidElementId);

        // Capture geometry samples and area as a conservative stale-plan check, separately from the paint state.
        private static JObject FaceGeometry(Face face)
        {
            var uv = face.GetBoundingBox();
            var middle = new UV((uv.Min.U + uv.Max.U) * 0.5, (uv.Min.V + uv.Max.V) * 0.5);
            var boundaries = new JArray();
            var pointCount = 0;
            foreach (EdgeArray loop in face.EdgeLoops)
            {
                var edges = new JArray();
                foreach (Edge edge in loop)
                {
                    var points = edge.Tessellate();
                    pointCount += points.Count;
                    if (pointCount > 20000)
                        throw new ToolFailure("Face boundary is too complex to validate safely.");
                    edges.Add(new JArray(points.Select(PaintPointJson)));
                }
                boundaries.Add(edges);
            }
            return new JObject
            {
                ["kind"] = face.GetType().Name,
                ["area"] = face.Area,
                ["uv"] = new JArray(uv.Min.U, uv.Min.V, uv.Max.U, uv.Max.V),
                ["min"] = PaintPointJson(face.Evaluate(uv.Min)),
                ["max"] = PaintPointJson(face.Evaluate(uv.Max)),
                ["middle"] = PaintPointJson(face.Evaluate(middle)),
                ["boundaryHash"] = FacePaintSnapshot.BoundaryHash(boundaries)
            };
        }

        private RevitWritePlan PreparePaintFaces(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var id = OptLong(args, "elementId");
            if (!id.HasValue) throw new ToolFailure("Specify elementId.");
            var element = PaintElement(doc, id.Value);
            var action = RequiredStr(args, "action").ToLowerInvariant();
            if (action != "paint" && action != "remove") throw new ToolFailure("action must be paint or remove.");
            var input = args["faceReferences"] as JArray;
            if (input == null || input.Count == 0 || input.Count > 100 ||
                input.Any(x => x.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)x)))
                throw new ToolFailure("Specify between 1 and 100 nonempty faceReferences.");
            var references = input.Values<string>().ToList();
            if (references.Distinct(StringComparer.Ordinal).Count() != references.Count)
                throw new ToolFailure("Duplicate face reference.");
            var hasId = OptLong(args, "materialId").HasValue;
            var hasName = !string.IsNullOrWhiteSpace(Str(args, "materialName"));
            if (action == "paint" ? hasId == hasName : hasId || hasName)
                throw new ToolFailure("For paint specify exactly one materialId or materialName; for remove specify neither.");
            var material = action == "paint" ? ResolveMaterial(doc, args) : null;
            var faces = ResolveDirectPaintFaces(doc, element, references);
            var snapshots = new JArray(references.Select(stable => new JObject
            {
                ["reference"] = stable,
                ["geometry"] = FaceGeometry(faces[stable]),
                ["paintedMaterialId"] = PaintedMaterialId(doc, element, faces[stable])
            }));
            var lines = new List<string> { "Element: " + DescribeElement(doc, element), "Faces: " + references.Count,
                action == "paint" ? "Material: " + material.Name + " (id " + IdValue(material.Id) + ")" : "Remove paint from selected faces" };
            foreach (JObject snapshot in snapshots)
                lines.Add("Face: " + (string)snapshot["reference"] + "; current painted material id: " + (long)snapshot["paintedMaterialId"]);
            return Plan("Face paint: " + action, lines, new JObject
            {
                ["elementId"] = id.Value, ["elementUniqueId"] = element.UniqueId, ["faces"] = snapshots, ["action"] = action,
                ["materialId"] = material == null ? (JToken)JValue.CreateNull() : new JValue(IdValue(material.Id)),
                ["materialUniqueId"] = material?.UniqueId, ["materialName"] = material?.Name
            });
        }

        private JObject ApplyPaintFaces(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var element = PaintElement(doc, (long)payload["elementId"]);
            if (element.UniqueId != (string)payload["elementUniqueId"])
                throw new ToolFailure("The element changed after preview. Inspect it again.");
            var action = (string)payload["action"];
            var materialId = action == "paint" ? MakeId((long)payload["materialId"]) : ElementId.InvalidElementId;
            if (action == "paint" &&
                (!(doc.GetElement(materialId) is Material material) || material.UniqueId != (string)payload["materialUniqueId"] ||
                 material.Name != (string)payload["materialName"]))
                throw new ToolFailure("The material changed after preview. Inspect it again.");

            var snapshots = ((JArray)payload["faces"]).Cast<JObject>().ToList();
            var references = snapshots.Select(s => (string)s["reference"]).ToList();
            var expected = IdValue(materialId);
            var changed = new JArray();
            var unchanged = new JArray();

            void Validate(JObject snapshot, Face face)
            {
                if (!JToken.DeepEquals(snapshot["geometry"], FaceGeometry(face)) ||
                    (long)snapshot["paintedMaterialId"] != PaintedMaterialId(doc, element, face))
                    throw new ToolFailure("Face geometry or paint changed after preview. Inspect the faces again.");
            }

            var initial = ResolveDirectPaintFaces(doc, element, references);
            foreach (var snapshot in snapshots) Validate(snapshot, initial[(string)snapshot["reference"]]);
            List<string> warnings = new List<string>();
            if (snapshots.Any(s => (long)s["paintedMaterialId"] != expected))
                InTransaction(doc, "RevitIntelligentChat: paint faces", () =>
                {
                    foreach (var snapshot in snapshots)
                    {
                        var stable = (string)snapshot["reference"];
                        var face = ResolveDirectPaintFaces(doc, element, new[] { stable })[stable];
                        Validate(snapshot, face);
                        if ((long)snapshot["paintedMaterialId"] == expected) continue;
                        if (action == "paint") doc.Paint(element.Id, face, materialId);
                        else doc.RemovePaint(element.Id, face);
                        changed.Add(stable);
                    }
                    doc.Regenerate();
                    var updated = ResolveDirectPaintFaces(doc, element, references);
                    foreach (var stable in references)
                        if (PaintedMaterialId(doc, element, updated[stable]) != expected)
                            throw new ToolFailure("Could not verify paint on face: " + stable);
                    return 0;
                }, out warnings);
            foreach (var snapshot in snapshots)
                if ((long)snapshot["paintedMaterialId"] == expected) unchanged.Add((string)snapshot["reference"]);
            var result = new JObject
            {
                ["applied"] = true, ["action"] = action, ["elementId"] = IdValue(element.Id),
                ["facesProcessed"] = references.Count, ["facesChanged"] = changed.Count,
                ["faceReferences"] = changed, ["unchangedFaceReferences"] = unchanged
            };
            AddWarnings(result, warnings);
            return result;
        }
    }
}

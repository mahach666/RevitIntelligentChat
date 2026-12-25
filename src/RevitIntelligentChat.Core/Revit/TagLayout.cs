using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    // All coordinates are millimetres on paper in the view's right/up basis.
    internal sealed class TagLayout
    {
        internal readonly struct Box
        {
            internal readonly double Left, Bottom, Right, Top;

            internal Box(double left, double bottom, double right, double top)
            {
                Left = left;
                Bottom = bottom;
                Right = right;
                Top = top;
            }

            internal bool Contains(double x, double y) =>
                Left <= x && x <= Right && Bottom <= y && y <= Top;

            internal bool Contains(Box b) =>
                Left <= b.Left && Bottom <= b.Bottom && Right >= b.Right && Top >= b.Top;

            internal bool Overlaps(Box b) =>
                Left < b.Right && b.Left < Right && Bottom < b.Top && b.Bottom < Top;

            // Clip a finite segment against both coordinate intervals, including edge contact.
            internal bool Hits(double x, double y, double u, double v)
            {
                double start = 0, end = 1;
                bool Clip(double p, double delta, double low, double high)
                {
                    if (Math.Abs(delta) < 1e-9) return low <= p && p <= high;
                    double a = (low - p) / delta, b = (high - p) / delta;
                    start = Math.Max(start, Math.Min(a, b));
                    end = Math.Min(end, Math.Max(a, b));
                    return start <= end;
                }
                return Clip(x, u - x, Left, Right) && Clip(y, v - y, Bottom, Top);
            }
        }

        // A model obstacle can be a rectangle in a rotated basis, not its inflated
        // axis-aligned enclosing box. Test all four separating axes against a label.
        internal readonly struct Obstacle
        {
            private readonly Box _local;
            private readonly double _u, _v;

            internal Obstacle(Box local, double u = 1, double v = 0)
            {
                _local = local;
                _u = u;
                _v = v;
            }

            internal bool Overlaps(Box label)
            {
                double a = (_local.Left + _local.Right) / 2, b = (_local.Bottom + _local.Top) / 2;
                double hx = (_local.Right - _local.Left) / 2, hy = (_local.Top - _local.Bottom) / 2;
                double x = a * _u - b * _v, y = a * _v + b * _u;
                double dx = (label.Left + label.Right) / 2 - x;
                double dy = (label.Bottom + label.Top) / 2 - y;
                double lx = (label.Right - label.Left) / 2, ly = (label.Top - label.Bottom) / 2;
                double c = Math.Abs(_u), s = Math.Abs(_v);
                return Math.Abs(dx) < lx + hx * c + hy * s &&
                    Math.Abs(dy) < ly + hx * s + hy * c &&
                    Math.Abs(dx * _u + dy * _v) < hx + lx * c + ly * s &&
                    Math.Abs(-dx * _v + dy * _u) < hy + lx * s + ly * c;
            }
        }

        internal enum GeometryStatus { Complete, NoSolid, Unsupported }

        // Accumulate extrema of actual projected geometry in the element's own
        // axis basis, without first enclosing it in model or view axes.
        internal sealed class ModelObstacleBounds
        {
            internal readonly double U, V;
            private double _left = double.PositiveInfinity, _bottom = double.PositiveInfinity;
            private double _right = double.NegativeInfinity, _top = double.NegativeInfinity;

            internal ModelObstacleBounds(double u, double v)
            {
                U = u;
                V = v;
            }

            internal void Include(double x, double y, double alongRadius = 0, double acrossRadius = 0)
            {
                double along = x * U + y * V, across = -x * V + y * U;
                _left = Math.Min(_left, along - alongRadius);
                _right = Math.Max(_right, along + alongRadius);
                _bottom = Math.Min(_bottom, across - acrossRadius);
                _top = Math.Max(_top, across + acrossRadius);
            }

            internal Box? Bounds()
            {
                if (!(_left < _right && _bottom < _top) ||
                    double.IsInfinity(_left) || double.IsInfinity(_right) ||
                    double.IsInfinity(_bottom) || double.IsInfinity(_top)) return null;
                const double margin = 0.1;
                return new Box(_left - margin, _bottom - margin, _right + margin, _top + margin);
            }
        }

        // Curtain hosts may have no solids of their own. Read every panel and
        // mullion, not just those appearing in the view collector. A complete
        // model-space bounding box of each member is conservative even when its
        // solid is nested or unsupported. An empty sequence explicitly certifies
        // an empty member; null means unknown. Do not refine a partial assembly.
        internal static GeometryStatus MeasureCurtainMembers(ModelObstacleBounds bounds, bool plan,
            IEnumerable<long> panelIds, IEnumerable<long> mullionIds,
            Func<long, IEnumerable<(double X, double Y)>> readCorners, Action checkBudget = null)
        {
            checkBudget?.Invoke();
            if (!plan || panelIds == null || mullionIds == null) return GeometryStatus.Unsupported;
            var ids = panelIds.Concat(mullionIds).Distinct().Take(513).ToArray();
            if (ids.Length == 0 || ids.Length > 512 || ids.Any(id => id <= 0))
                return GeometryStatus.Unsupported;
            bool measured = false;
            foreach (long id in ids)
            {
                checkBudget?.Invoke();
                var points = readCorners(id)?.Take(9).ToArray();
                checkBudget?.Invoke();
                if (points != null && points.Length == 0) continue;
                if (points == null || points.Length != 8 ||
                    points.Any(p => double.IsNaN(p.X) || double.IsInfinity(p.X) ||
                                    double.IsNaN(p.Y) || double.IsInfinity(p.Y)))
                    return GeometryStatus.Unsupported;
                foreach (var p in points) bounds.Include(p.X, p.Y);
                measured = true;
            }
            return measured ? GeometryStatus.Complete : GeometryStatus.Unsupported;
        }

        // When a wall has no solid in view geometry (e.g. it is clipped or outside
        // the cut plane), its full model geometry can still provide a conservative
        // projected outline. Do not estimate width from the location curve or
        // shrink an unsupported geometry to the pieces that happened to be read.
        internal static Obstacle BuildModelObstacle(Box fallback, double dx, double dy,
            Func<ModelObstacleBounds, GeometryStatus> measureView,
            Func<ModelObstacleBounds, GeometryStatus> measureModel,
            out bool refined, out bool fromModel)
        {
            refined = false;
            fromModel = false;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0.01) || double.IsInfinity(length)) return new Obstacle(fallback);
            var bounds = new ModelObstacleBounds(dx / length, dy / length);
            var status = measureView(bounds);
            bool useModel = status == GeometryStatus.NoSolid && measureModel != null;
            // Keep any supported view curves when extending the bounds with the
            // full model solid, so view geometry is not lost during fallback.
            if (useModel) status = measureModel(bounds);
            var result = bounds.Bounds();
            if (status != GeometryStatus.Complete || !result.HasValue) return new Obstacle(fallback);
            refined = true;
            fromModel = useModel;
            return new Obstacle(result.Value, bounds.U, bounds.V);
        }

        internal readonly struct Label
        {
            internal readonly long Id;
            internal readonly double X, Y, Width, Height;

            internal Label(long id, double x, double y, double width, double height)
            {
                Id = id;
                X = x;
                Y = y;
                Width = width;
                Height = height;
            }
        }

        internal sealed class Placement
        {
            internal Label Label;
            internal Box Bounds;
            internal double ElbowX, ElbowY;
        }

        private static bool Crosses(double x, double y, double u, double v, Placement other)
        {
            double a = other.Label.X, b = other.Label.Y, c = other.ElbowX, d = other.ElbowY;
            double Side(double px, double py) => (u - x) * (py - y) - (v - y) * (px - x);
            double OtherSide(double px, double py) => (c - a) * (py - b) - (d - b) * (px - a);
            // Stacked hosts may share their starting point, but not a length of leader.
            if (x == a && y == b)
                return Math.Abs(Side(c, d)) < 1e-9 && (u - x) * (c - a) + (v - y) * (d - b) > 0;
            if (Math.Max(x, u) < Math.Min(a, c) || Math.Min(x, u) > Math.Max(a, c) ||
                Math.Max(y, v) < Math.Min(b, d) || Math.Min(y, v) > Math.Max(b, d)) return false;
            return Side(a, b) * Side(c, d) <= 0 && OtherSide(x, y) * OtherSide(u, v) <= 0;
        }

        // A horizontal, planar label contributes |right[i]| * width + |up[i]| * height
        // to each model-axis extent. Projecting the enclosing model box again inflates it.
        internal static Box LabelBounds(Box projected, double[] right, double[] up, double[] size,
            Func<(double Width, double Height)?> alignedProbe)
        {
            double dot = 0, rw = 0, uh = 0;
            for (int i = 0; i < 3; i++)
            {
                dot += Math.Abs(right[i] * up[i]);
                rw += Math.Abs(right[i]) * size[i];
                uh += Math.Abs(up[i]) * size[i];
            }
            double determinant = 1 - dot * dot;
            double width, height;
            if (determinant < 1e-4)
            {
                // At 45 degrees the extents only give width + height.
                var probe = alignedProbe();
                if (!probe.HasValue) return projected;
                (width, height) = probe.Value;
            }
            else
            {
                width = (rw - dot * uh) / determinant;
                height = (uh - dot * rw) / determinant;
            }
            if (!(width > 0 && height > 0)) return projected;
            for (int i = 0; i < 3; i++)
                if ((right[i] != 0 || up[i] != 0) &&
                    Math.Abs(Math.Abs(right[i]) * width + Math.Abs(up[i]) * height - size[i]) > 0.05)
                    return projected;

            double cx = (projected.Left + projected.Right) / 2, cy = (projected.Bottom + projected.Top) / 2;
            return new Box(cx - width / 2, cy - height / 2, cx + width / 2, cy + height / 2);
        }

        // The same for a label turned by angle in its view: its size is recovered along its own axes, then enclosed
        // along the axes of the view. Null when the extents do not determine the size.
        internal static Box? TurnedLabelBounds(Box projected, double[] right, double[] up, double[] size, double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            double x = (projected.Left + projected.Right) / 2, y = (projected.Bottom + projected.Top) / 2;
            var unknown = new Box(x, y, x, y);
            var label = LabelBounds(unknown, right.Select((r, i) => r * c + up[i] * s).ToArray(),
                up.Select((u, i) => u * c - right[i] * s).ToArray(), size, () => null);
            double width = label.Right - label.Left, height = label.Top - label.Bottom;
            if (width <= 0) return null;
            double halfX = (Math.Abs(c) * width + Math.Abs(s) * height) / 2, halfY = (Math.Abs(s) * width + Math.Abs(c) * height) / 2;
            return new Box(x - halfX, y - halfY, x + halfX, y + halfY);
        }

        // A retry may lose a tag to a local API failure. Never authorize new or moved tags.
        internal static bool StillApproved(JObject approved, JObject current, HashSet<long> failed)
        {
            if (failed.Count == 0) return JToken.DeepEquals(approved, current);
            JObject Remaining(JObject plan)
            {
                var copy = (JObject)plan.DeepClone();
                foreach (var key in new[] { "placements", "problems" })
                    foreach (var item in copy[key].Where(i => failed.Contains((long)i["elementId"])).ToList())
                        item.Remove();
                return copy;
            }
            return !current["placements"].Any(i => failed.Contains((long)i["elementId"])) &&
                JToken.DeepEquals(Remaining(approved), Remaining(current));
        }

        private static readonly int[] Radii = { 5, 9, 14, 20, 28, 38, 52, 72, 100 };
        private static readonly int[] Angles = { 55, -55, 35, -35, 70, -70, 15, -15, 0 };

        // Search shortest leaders first. Leave ambiguous cases for review instead of forcing a crossing.
        internal static List<Placement> Plan(IEnumerable<Label> labels, Box? crop,
            List<Box> geometry, List<Box> annotations, Action checkBudget) =>
            Plan(labels, crop, geometry.Select(b => new Obstacle(b)).ToList(), annotations, checkBudget);

        internal static List<Placement> Plan(IEnumerable<Label> labels, Box? crop,
            List<Obstacle> geometry, List<Box> annotations, Action checkBudget)
        {
            var placed = new List<Placement>();
            foreach (var label in labels.OrderByDescending(t => t.Width * t.Height).ThenBy(t => t.Id))
            {
                if (!(label.Width > 0 && label.Height > 0)) continue;
                var candidate = Find(label);
                if (candidate != null) placed.Add(candidate);
            }
            return placed;

            Placement Find(Label tag)
            {
                foreach (var radius in Radii)
                {
                    checkBudget();
                    foreach (var angle in Angles)
                    {
                        double radians = angle * Math.PI / 180;
                        for (int sign = -1; sign <= 1; sign += 2)
                        {
                            double u = tag.X + sign * radius * Math.Cos(radians);
                            double v = tag.Y + radius * Math.Sin(radians);
                            double left = sign < 0 ? u - tag.Width : u;
                            var box = new Box(left, v - tag.Height / 2, left + tag.Width, v + tag.Height / 2);
                            if (crop.HasValue && !crop.Value.Contains(box)) continue;
                            if (geometry.Any(b => b.Overlaps(box))) continue;
                            if (annotations.Any(b => b.Overlaps(box) ||
                                (!b.Contains(tag.X, tag.Y) && b.Hits(tag.X, tag.Y, u, v)))) continue;
                            if (placed.Any(p => p.Bounds.Overlaps(box) || p.Bounds.Hits(tag.X, tag.Y, u, v) ||
                                box.Hits(p.Label.X, p.Label.Y, p.ElbowX, p.ElbowY) ||
                                Crosses(tag.X, tag.Y, u, v, p))) continue;
                            return new Placement { Label = tag, Bounds = box, ElbowX = u, ElbowY = v };
                        }
                    }
                }
                return null;
            }
        }
    }
}

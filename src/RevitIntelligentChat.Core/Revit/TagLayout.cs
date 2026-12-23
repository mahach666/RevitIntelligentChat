using System;
using System.Collections.Generic;
using System.Linq;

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
            if (Math.Max(x, u) < Math.Min(a, c) || Math.Min(x, u) > Math.Max(a, c) ||
                Math.Max(y, v) < Math.Min(b, d) || Math.Min(y, v) > Math.Max(b, d)) return false;
            return Side(a, b) * Side(c, d) <= 0 && OtherSide(x, y) * OtherSide(u, v) <= 0;
        }

        private static readonly int[] Radii = { 5, 9, 14, 20, 28, 38, 52, 72, 100 };
        private static readonly int[] Angles = { 55, -55, 35, -35, 70, -70, 15, -15, 0 };

        // Search shortest leaders first. Leave ambiguous cases for review instead of forcing a crossing.
        internal static List<Placement> Plan(IEnumerable<Label> labels, Box? crop,
            List<Box> geometry, List<Box> annotations, Action checkBudget)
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
                            if (annotations.Any(b => b.Overlaps(box) || b.Hits(tag.X, tag.Y, u, v))) continue;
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

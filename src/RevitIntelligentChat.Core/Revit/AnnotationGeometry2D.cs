using System;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>View-plane geometry for annotation layout; coordinates use the caller's consistent units.</summary>
    public static class AnnotationGeometry2D
    {
        public readonly struct Point
        {
            public Point(double x, double y) { X = x; Y = y; }
            public double X { get; }
            public double Y { get; }
        }

        // Plan range is conservative: any unresolved/unlimited plane means no reliable finite bound.
        // The view-depth plane may be below the bottom or above the top (reflected ceiling plans).
        public static Tuple<double, double> PlanElevationRange(double? top, double? bottom, double? depth)
        {
            if (!top.HasValue || !bottom.HasValue || !depth.HasValue) return null;
            var min = Math.Min(top.Value, Math.Min(bottom.Value, depth.Value));
            var max = Math.Max(top.Value, Math.Max(bottom.Value, depth.Value));
            if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max)) return null;
            return Tuple.Create(min, max);
        }

        /// <summary>Find the first accepted offset with a fresh, deterministic limit for this annotation.</summary>
        public static Point? FindCandidate(double step, double max, int limit, Func<Point, bool> accept, out bool limitReached)
        {
            limitReached = false;
            var attempts = 0;
            for (var ring = 1; ring * step <= max + 1e-9; ring++)
            {
                for (var x = -ring; x <= ring; x++)
                for (var y = -ring; y <= ring; y++)
                {
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) != ring ||
                        Math.Sqrt(x * x + y * y) * step > max + 1e-9) continue;
                    if (attempts == limit) { limitReached = true; return null; }
                    attempts++;
                    var point = new Point(x * step, y * step);
                    if (accept(point)) return point;
                }
            }
            return null;
        }

        /// <summary>Reduce only the requested clearance by the readback rounding tolerance (0.001 paper mm).
        /// Coordinates are Revit internal feet. Never shrink geometry or allow a positive physical overlap.</summary>
        public static double ReadbackClearance(double clearance, int viewScale) =>
            Math.Max(0, clearance - 0.001 * Math.Max(1, viewScale) / 304.8);

        public static bool BoxesOverlap(double ax0, double ay0, double ax1, double ay1,
            double bx0, double by0, double bx1, double by1, double clearance) =>
            ax0 < bx1 + clearance && ax1 + clearance > bx0 &&
            ay0 < by1 + clearance && ay1 + clearance > by0;

        public static double DistanceSquared(Point a, Point b)
        {
            var x = a.X - b.X; var y = a.Y - b.Y; return x * x + y * y;
        }

        public static Point ClosestPoint(Point a, Point b, Point p)
        {
            var dx = b.X - a.X; var dy = b.Y - a.Y; var length2 = dx * dx + dy * dy;
            if (length2 < 1e-20) return a;
            var t = Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length2));
            return new Point(a.X + t * dx, a.Y + t * dy);
        }

        public static bool SegmentIntersectsRectangle(Point a, Point b, double x0, double y0, double x1, double y1, double padding)
        {
            x0 -= padding; y0 -= padding; x1 += padding; y1 += padding;
            var t0 = 0.0; var t1 = 1.0; var dx = b.X - a.X; var dy = b.Y - a.Y;
            return Clip(-dx, a.X - x0, ref t0, ref t1) && Clip(dx, x1 - a.X, ref t0, ref t1) &&
                   Clip(-dy, a.Y - y0, ref t0, ref t1) && Clip(dy, y1 - a.Y, ref t0, ref t1);
        }

        /// <summary>True when the part of a leader after its elbow goes back over the text of the same tag.
        /// The text rectangle is an estimate wider than short texts, so an elbow may lie inside it; then the leader must go away from the head.</summary>
        public static bool LeaderCrossesOwnText(Point head, Point elbow, Point end, double x0, double y0, double x1, double y1)
        {
            if (elbow.X < x0 || elbow.X > x1 || elbow.Y < y0 || elbow.Y > y1)
                return SegmentIntersectsRectangle(elbow, end, x0, y0, x1, y1, 0);
            return (end.X - elbow.X) * (head.X - elbow.X) + (end.Y - elbow.Y) * (head.Y - elbow.Y) > 1e-12;
        }

        private static bool Clip(double p, double q, ref double t0, ref double t1)
        {
            if (Math.Abs(p) < 1e-12) return q >= 0;
            var r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }

        private static double Cross(Point a, Point b, Point c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        private static bool OnSegment(Point a, Point b, Point p) => p.X >= Math.Min(a.X, b.X) - 1e-10 && p.X <= Math.Max(a.X, b.X) + 1e-10 &&
            p.Y >= Math.Min(a.Y, b.Y) - 1e-10 && p.Y <= Math.Max(a.Y, b.Y) + 1e-10;

        public static bool SegmentsIntersect(Point a, Point b, Point c, Point d)
        {
            var c1 = Cross(a, b, c); var c2 = Cross(a, b, d); var c3 = Cross(c, d, a); var c4 = Cross(c, d, b);
            if (((c1 > 0 && c2 < 0) || (c1 < 0 && c2 > 0)) && ((c3 > 0 && c4 < 0) || (c3 < 0 && c4 > 0))) return true;
            return (Math.Abs(c1) < 1e-10 && OnSegment(a, b, c)) || (Math.Abs(c2) < 1e-10 && OnSegment(a, b, d)) ||
                   (Math.Abs(c3) < 1e-10 && OnSegment(c, d, a)) || (Math.Abs(c4) < 1e-10 && OnSegment(c, d, b));
        }

        public static bool SegmentsWithinDistance(Point a, Point b, Point c, Point d, double distance)
        {
            if (SegmentsIntersect(a, b, c, d)) return true;
            var limit = distance * distance;
            return DistanceSquared(a, ClosestPoint(c, d, a)) <= limit || DistanceSquared(b, ClosestPoint(c, d, b)) <= limit ||
                   DistanceSquared(c, ClosestPoint(a, b, c)) <= limit || DistanceSquared(d, ClosestPoint(a, b, d)) <= limit;
        }
    }
}

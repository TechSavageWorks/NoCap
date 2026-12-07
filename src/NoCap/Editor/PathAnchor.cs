using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace NoCap.Editor
{
    internal sealed class PathAnchor
    {
        public Point At, In, Out;

        public PathAnchor(Point point) { At = In = Out = point; }
        public PathAnchor Clone() => (PathAnchor)MemberwiseClone();
        public void Map(Func<Point, Point> map) { At = map(At); In = map(In); Out = map(Out); }
        public void Move(Point point) { Vector change = point - At; Map(p => p + change); }

        private static Point Mix(Point a, Point b, double t) => a + (b - a) * t;

        public static Geometry GeometryOf(IList<PathAnchor> points, bool closed)
        {
            var geometry = new StreamGeometry();
            if (points.Count == 0) return geometry;
            using (var path = geometry.Open())
            {
                path.BeginFigure(points[0].At, closed, closed);
                for (int i = 0; i < (closed ? points.Count : points.Count - 1); i++)
                {
                    var a = points[i];
                    var b = points[(i + 1) % points.Count];
                    path.BezierTo(a.Out, b.In, b.At, true, true);
                }
            }
            geometry.Freeze();
            return geometry;
        }

        /// <summary>Find the nearest section, then split its cubic without changing the resulting curve.</summary>
        public static int Insert(IList<PathAnchor> points, bool closed, Point near)
        {
            int segment = 0;
            double time = 0.5, distance = double.PositiveInfinity;
            for (int i = 0; i < (closed ? points.Count : points.Count - 1); i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                for (int s = 1; s < 32; s++)
                {
                    double t = s / 32.0;
                    var q = Mix(Mix(a.At, a.Out, t), Mix(a.Out, b.In, t), t);
                    var r = Mix(Mix(a.Out, b.In, t), Mix(b.In, b.At, t), t);
                    double d = (Mix(q, r, t) - near).LengthSquared;
                    if (d < distance) { distance = d; segment = i; time = t; }
                }
            }
            var from = points[segment];
            var to = points[(segment + 1) % points.Count];
            Point x = Mix(from.At, from.Out, time), y = Mix(from.Out, to.In, time), z = Mix(to.In, to.At, time);
            Point left = Mix(x, y, time), right = Mix(y, z, time);
            from.Out = x;
            to.In = z;
            points.Insert(segment + 1, new PathAnchor(Mix(left, right, time)) { In = left, Out = right });
            return segment + 1;
        }

        public static List<PathAnchor> From(Annotation item)
        {
            var box = item.Box;
            switch (item.Kind)
            {
                case Tool.Line: case Tool.Arrow:
                    return new[] { item.A, item.B }.Select(p => new PathAnchor(p)).ToList();
                case Tool.Pen:
                    return (item.Points ?? new List<Point>()).Select(p => new PathAnchor(p)).ToList();
                case Tool.Rectangle:
                    return new[] { box.TopLeft, box.TopRight, box.BottomRight, box.BottomLeft }.Select(p => new PathAnchor(p)).ToList();
                case Tool.Ellipse:
                    double x = box.Width / 2, y = box.Height / 2, k = 0.5522847498307936;
                    var centre = new Point(box.X + x, box.Y + y);
                    var radii = new[] { new Vector(0, -y), new Vector(x, 0), new Vector(0, y), new Vector(-x, 0) };
                    var tangents = new[] { new Vector(x * k, 0), new Vector(0, y * k), new Vector(-x * k, 0), new Vector(0, -y * k) };
                    return radii.Select((r, i) => new PathAnchor(centre + r) { In = centre + r - tangents[i], Out = centre + r + tangents[i] }).ToList();
                default: return new List<PathAnchor>();
            }
        }
    }
}

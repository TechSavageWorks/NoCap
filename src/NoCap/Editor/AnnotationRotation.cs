using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NoCap.Editor
{
    /// <summary>
    /// Turning an item. Boxes, text, stamps, callouts and steps keep their upright geometry (A, B, Tail) and an
    /// <see cref="Angle"/> they are drawn at, round <see cref="Pivot"/>, so they can still be resized and set upright again.
    /// Lines, arrows, pen strokes and paths have no upright shape to keep: their points are turned and Angle stays 0.
    /// </summary>
    internal sealed partial class Annotation
    {
        /// <summary>Degrees clockwise the item is drawn at, 0 to 360 (KeepsAngle kinds only).</summary>
        public double Angle;

        private bool HasPoints => Anchors?.Count >= 2 || Kind == Tool.Line || Kind == Tool.Arrow || Kind == Tool.Pen;

        /// <summary>Magnifiers stay upright (they show the picture as it is); crop and cut out are never items.</summary>
        public bool CanRotate => Kind != Tool.Magnify && Kind != Tool.Crop && Kind != Tool.CutOut;

        /// <summary>Items that remember their angle.</summary>
        public bool KeepsAngle => CanRotate && !HasPoints;

        /// <summary>The point the item turns round: the middle of its box.</summary>
        public Point Pivot => Kind == Tool.Step ? A : HasPoints || Kind == Tool.Text ? Centre(LocalBounds) : Centre(Box);

        /// <summary>The visible extent (used for selection, rubber band and align).</summary>
        public Rect Bounds => Angle == 0 ? LocalBounds : TurnedBounds(LocalBounds);

        /// <summary>A point of the upright item, where it is drawn in the picture.</summary>
        public Point ToImage(Point p) => Angle == 0 ? p : Turn(p, Pivot, Angle);

        /// <summary>A point in the picture, on the upright item.</summary>
        public Point ToLocal(Point p) => Angle == 0 ? p : Turn(p, Pivot, -Angle);

        /// <summary>p turned clockwise (on screen) round a point.</summary>
        internal static Point Turn(Point p, Point round, double degrees)
        {
            // exact at right angles, so four quarter turns end where they began
            double quarter = NormalAngle(degrees) / 90, r = degrees * Math.PI / 180;
            double sin = Math.Sin(r), cos = Math.Cos(r);
            if (quarter == Math.Floor(quarter)) { sin = Math.Round(sin); cos = Math.Round(cos); }
            var v = p - round;
            return new Point(round.X + v.X * cos - v.Y * sin, round.Y + v.X * sin + v.Y * cos);
        }

        /// <summary>An angle as 0 (included) to 360 (not included), to a thousandth of a degree.</summary>
        internal static double NormalAngle(double degrees)
        {
            if (double.IsNaN(degrees) || double.IsInfinity(degrees)) return 0;
            double a = Math.Round(degrees % 360, 3);
            if (a < 0) a = Math.Round(a + 360, 3);
            return a >= 360 ? 0 : a;
        }

        private Rect TurnedBounds(Rect r)
        {
            var c = Pivot;
            var box = new Rect(Turn(r.TopLeft, c, Angle), Turn(r.BottomRight, c, Angle));
            box.Union(Turn(r.TopRight, c, Angle));
            box.Union(Turn(r.BottomLeft, c, Angle));
            return box;
        }

        /// <summary>Turns the item round a point in the picture: its own middle, or the middle of several selected items.
        /// Items that stay upright still travel round the point.</summary>
        public void Rotate(double degrees, Point round)
        {
            if (Anchors?.Count >= 2)
            {
                foreach (var a in Anchors) a.Map(p => Turn(p, round, degrees));
                A = Turn(A, round, degrees); B = Turn(B, round, degrees);
                return;
            }
            if (HasPoints)
            {
                if (Points != null) for (int i = 0; i < Points.Count; i++) Points[i] = Turn(Points[i], round, degrees);
                A = Turn(A, round, degrees); B = Turn(B, round, degrees);
                if (Kind == Tool.Pen && Points?.Count > 0) { var r = PointsBox(); A = r.TopLeft; B = r.BottomRight; }
                return;
            }
            var c = CanRotate ? Pivot : Centre(Box);
            MoveBy(Turn(c, round, degrees) - c);
            if (KeepsAngle) Angle = NormalAngle(Angle + degrees);
        }

        /// <summary>Puts the geometry of another copy of this item back (a rotate drag starts over from it on every move).</summary>
        public void CopyPlaceFrom(Annotation other)
        {
            var c = other.Clone();
            A = c.A; B = c.B; Tail = c.Tail; Source = c.Source; Points = c.Points; Anchors = c.Anchors; Angle = c.Angle;
        }

        /// <summary>Resizes a turned item to a box on its upright shape, measured from its box before the drag (start), so the
        /// opposite corner and a callout's tail tip stay where they are in the picture.</summary>
        public void SetTurnedBox(Rect r, Rect start)
        {
            var tail = ToImage(Tail);
            var c = Centre(r);
            r.Offset(Turn(c, Centre(start), Angle) - c);
            SetBox(r);
            Tail = ToLocal(tail);
        }

        /// <summary>Runs a change that can alter how large the text is, keeping turned text's first corner in place.</summary>
        public void KeepCorner(Action change)
        {
            var before = ToImage(A);
            change();
            if (Angle != 0 && Kind == Tool.Text) Offset(before - ToImage(A));
        }

        /// <summary>Transform for a turned item: the picture is rotated, flipped, resized or cut.</summary>
        private void TransformTurned(Func<Point, Point> f)
        {
            var c = Pivot;
            var to = f(c);
            Vector x = f(c + new Vector(1, 0)) - to, y = f(c + new Vector(0, 1)) - to;
            // the seam of a cut out runs through the middle: only the place changes
            if (x.Length < 0.001 || y.Length < 0.001) { x = new Vector(1, 0); y = new Vector(0, 1); }
            var source = f(Source);
            double angle = Vector.CrossProduct(x, y) < 0 ? -Angle : Angle;
            if (Kind == Tool.Text || Kind == Tool.Step) Offset(to - c);
            else if (Math.Abs(x.Length - y.Length) < 0.001 * x.Length)
            {
                // turned, flipped or scaled evenly: the upright shape goes through the same map
                Point Map(Point p) => to + x * (p.X - c.X) + y * (p.Y - c.Y);
                var outline = Outline?.Count > 2 ? MapOutline(Outline, Box).Select(Map).ToList() : null;
                var r = new Rect(Map(A), Map(B));
                Tail = Map(Tail);
                A = r.TopLeft; B = r.BottomRight;
                if (outline != null) Outline = NormaliseOutline(outline, out _);
            }
            else
            {
                // stretched unevenly: a turned box would lean over, so keep it square and follow its sides
                Vector Side(Vector v) { var t = Turn(new Point(v.X, v.Y), new Point(), Angle); return x * t.X + y * t.Y; }
                Vector across = Side(new Vector(1, 0)), down = Side(new Vector(0, 1));
                var tail = f(ToImage(Tail));
                double w = Box.Width * across.Length, h = Box.Height * down.Length;
                A = to - new Vector(w / 2, h / 2); B = to + new Vector(w / 2, h / 2);
                angle = Math.Atan2(across.Y, across.X) * 180 / Math.PI;
                Tail = Turn(tail, to, -angle);
            }
            Source = source;
            Angle = NormalAngle(angle);
        }

        /// <summary>The drawing at the item's angle.</summary>
        private UIElement Turned(UIElement drawing)
        {
            if (Angle == 0) return drawing;
            var c = Pivot;
            return new Canvas { Children = { drawing }, RenderTransform = new RotateTransform(Angle, c.X, c.Y) };
        }

        /// <summary>A shape round the upright item, at the item's angle.</summary>
        internal Geometry Turned(Geometry g)
        {
            if (Angle == 0) return g;
            var c = Pivot;
            g = g.Clone();
            g.Transform = new RotateTransform(Angle, c.X, c.Y);
            return g;
        }
    }
}

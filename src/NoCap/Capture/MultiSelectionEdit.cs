using System;
using System.Drawing;

namespace NoCap.Capture
{
    [Flags]
    internal enum SelectionGrip { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

    // All coordinates are physical picker pixels. Drawing and hit testing share the same handles.
    internal static class MultiSelectionEdit
    {
        internal const int HandleSize = 7;
        private const int HitPadding = 3;
        internal static readonly SelectionGrip[] Grips =
        {
            SelectionGrip.Left | SelectionGrip.Top, SelectionGrip.Right | SelectionGrip.Top,
            SelectionGrip.Left | SelectionGrip.Bottom, SelectionGrip.Right | SelectionGrip.Bottom,
            SelectionGrip.Left, SelectionGrip.Top, SelectionGrip.Right, SelectionGrip.Bottom,
        };

        internal static Rectangle Handle(Rectangle box, SelectionGrip grip)
        {
            bool left = (grip & SelectionGrip.Left) != 0, right = (grip & SelectionGrip.Right) != 0;
            bool top = (grip & SelectionGrip.Top) != 0, bottom = (grip & SelectionGrip.Bottom) != 0;
            // Separate the corner grips of tiny boxes so there is still room to grab the box itself.
            int spreadX = box.Width < 3 * HandleSize ? HandleSize : 0;
            int spreadY = box.Height < 3 * HandleSize ? HandleSize : 0;
            if ((spreadX != 0 || spreadY != 0) && (!(left || right) || !(top || bottom)))
                return Rectangle.Empty;
            int x = left ? box.Left - spreadX : right ? box.Right - 1 + spreadX : box.Left + box.Width / 2;
            int y = top ? box.Top - spreadY : bottom ? box.Bottom - 1 + spreadY : box.Top + box.Height / 2;
            return new Rectangle(x - HandleSize / 2, y - HandleSize / 2, HandleSize, HandleSize);
        }

        internal static SelectionGrip HitHandle(Rectangle box, Point at)
        {
            int nearest = int.MaxValue;
            var hit = SelectionGrip.None;
            foreach (var grip in Grips)
            {
                var handle = Handle(box, grip);
                if (handle.IsEmpty) continue;
                var center = new Point(handle.Left + HandleSize / 2, handle.Top + HandleSize / 2);
                handle.Inflate(HitPadding, HitPadding);
                if (!handle.Contains(at)) continue;
                int dx = at.X - center.X, dy = at.Y - center.Y, distance = dx * dx + dy * dy;
                if (distance < nearest) { nearest = distance; hit = grip; }
            }
            if (hit != SelectionGrip.None) return hit;
            // Keep edge dragging as well as the marked grips, without eating the interior of very small picks.
            var border = Rectangle.Inflate(box, 2, 2);
            if (!border.Contains(at)) return SelectionGrip.None;
            if (box.Width >= 3 * HandleSize)
            {
                if (Math.Abs(at.X - box.Left) <= 2) hit |= SelectionGrip.Left;
                else if (Math.Abs(at.X - (box.Right - 1)) <= 2) hit |= SelectionGrip.Right;
            }
            if (box.Height >= 3 * HandleSize)
            {
                if (Math.Abs(at.Y - box.Top) <= 2) hit |= SelectionGrip.Top;
                else if (Math.Abs(at.Y - (box.Bottom - 1)) <= 2) hit |= SelectionGrip.Bottom;
            }
            return hit;
        }

        internal static Rectangle Apply(Rectangle start, SelectionGrip grip, Point from, Point to, Size desktop)
        {
            int dx = to.X - from.X, dy = to.Y - from.Y;
            if (grip == SelectionGrip.Move)
                return new Rectangle(Clamp(start.Left + dx, 0, desktop.Width - start.Width),
                    Clamp(start.Top + dy, 0, desktop.Height - start.Height), start.Width, start.Height);

            int left = start.Left, right = start.Right, top = start.Top, bottom = start.Bottom;
            if ((grip & SelectionGrip.Left) != 0) left = Clamp(left + dx, 0, right - 1);
            if ((grip & SelectionGrip.Right) != 0) right = Clamp(right + dx, left + 1, desktop.Width);
            if ((grip & SelectionGrip.Top) != 0) top = Clamp(top + dy, 0, bottom - 1);
            if ((grip & SelectionGrip.Bottom) != 0) bottom = Clamp(bottom + dy, top + 1, desktop.Height);
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));
    }
}

using System;

namespace RevitGridScopeTrim
{
    internal static class GeometryChecks
    {
        private static void Main()
        {
            Point2 right = new Point2(1, 0);
            Point2 down = new Point2(0, -1);
            Point2 diagonal = Unit(2, 1);
            ScopeFootprint straight = Rectangle(point => point);

            ExpectClip(straight, new Point2(-100, 2), right, 100, 110, "Long horizontal axis");
            ExpectClip(straight, new Point2(3, 40), down, 35, 40, "Reversed vertical axis");
            ExpectClip(straight, new Point2(20, 2), right, -20, -10, "Axis extending back to reach the scope");
            ExpectClip(straight, new Point2(5, 2.5), diagonal, -Math.Sqrt(125) / 2, Math.Sqrt(125) / 2, "Opposite corners");
            ExpectClip(straight, new Point2(-5, 5), right, 5, 15, "Axis on an edge");
            ExpectMiss(straight, new Point2(-5, 6), right, 0.001, "Exterior parallel axis");
            ExpectMiss(straight, new Point2(0, 0), Unit(1, -1), 0.001, "Corner contact only");
            ExpectMiss(straight, new Point2(0, 0.0005), Unit(1, -1), 0.001, "Segment shorter than Revit tolerance");

            double angle = 33 * Math.PI / 180;
            Point2 Transform(Point2 point) => new Point2(
                432_100 + point.X * Math.Cos(angle) - point.Y * Math.Sin(angle),
                -521_200 + point.X * Math.Sin(angle) + point.Y * Math.Cos(angle));
            Point2 east = new Point2(Math.Cos(angle), Math.Sin(angle));
            Point2 south = new Point2(Math.Sin(angle), -Math.Cos(angle));
            ScopeFootprint rotated = Rectangle(Transform);
            ExpectClip(rotated, Transform(new Point2(-500, 2)), east, 500, 510, "Rotated model with large coordinates");
            ExpectClip(rotated, Transform(new Point2(4, 75)), south, 70, 75, "Rotated perpendicular axis");
            ExpectMiss(rotated, Transform(new Point2(1, 7)), east, 0.001, "Outside rotated footprint");
            ExpectInvalidFootprint();

            Console.WriteLine("12 grid clipping geometry checks passed.");
        }

        private static ScopeFootprint Rectangle(Func<Point2, Point2> transform)
        {
            Point2 a = transform(new Point2(0, 0));
            Point2 b = transform(new Point2(10, 0));
            Point2 c = transform(new Point2(10, 5));
            Point2 d = transform(new Point2(0, 5));
            return new ScopeFootprint(new[] { (c, b), (a, d), (a, b), (d, c), (b, c) });
        }

        private static Point2 Unit(double x, double y)
        {
            var vector = new Point2(x, y);
            return vector / vector.Length;
        }

        private static void ExpectClip(ScopeFootprint footprint, Point2 point, Point2 direction, double expectedStart,
            double expectedEnd, string label)
        {
            bool intersects = footprint.TryClip(point, direction, 0.001, out double start, out double end);
            if (!intersects || Math.Abs(start - expectedStart) > 1e-7 || Math.Abs(end - expectedEnd) > 1e-7)
                throw new InvalidOperationException($"'{label}' returned {intersects}, [{start}, {end}].");
        }

        private static void ExpectMiss(ScopeFootprint footprint, Point2 point, Point2 direction, double minimumLength, string label)
        {
            if (footprint.TryClip(point, direction, minimumLength, out _, out _))
                throw new InvalidOperationException($"'{label}' should not produce a segment.");
        }

        private static void ExpectInvalidFootprint()
        {
            var left = new Point2(0, 0);
            var right = new Point2(3, 0);
            var top = new Point2(1, 2);
            try
            {
                new ScopeFootprint(new[] { (left, right), (right, top), (top, left) });
            }
            catch (InvalidOperationException)
            {
                return;
            }

            throw new InvalidOperationException("A triangular footprint must be rejected.");
        }
    }
}

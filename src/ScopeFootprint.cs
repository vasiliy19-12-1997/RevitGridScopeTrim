using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitGridScopeTrim
{
    internal readonly struct Point2
    {
        public Point2(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double X { get; }
        public double Y { get; }
        public double Length => Math.Sqrt(X * X + Y * Y);

        public double Dot(Point2 other) => X * other.X + Y * other.Y;
        public static Point2 operator -(Point2 a, Point2 b) => new Point2(a.X - b.X, a.Y - b.Y);
        public static Point2 operator /(Point2 point, double divisor) => new Point2(point.X / divisor, point.Y / divisor);
    }

    internal sealed class ScopeFootprint
    {
        private const double PositionTolerance = 1e-7;
        private const double ParallelTolerance = 1e-12;
        private readonly Point2 origin;
        private readonly Point2 axisU;
        private readonly Point2 axisV;
        private readonly double minU, maxU, minV, maxV;

        public ScopeFootprint(IReadOnlyList<(Point2 Start, Point2 End)> edges)
        {
            foreach (var edge in edges)
            {
                Point2 direction = edge.End - edge.Start;
                if (direction.Length <= PositionTolerance)
                    continue;

                origin = edge.Start;
                axisU = direction / direction.Length;
                axisV = new Point2(-axisU.Y, axisU.X);
                break;
            }

            if (axisU.Length == 0)
                throw new InvalidOperationException("У области видимости не найдены горизонтальные рёбра.");

            var points = edges.SelectMany(edge => new[] { edge.Start, edge.End }).Select(ProjectPoint).ToList();
            minU = points.Min(point => point.X);
            maxU = points.Max(point => point.X);
            minV = points.Min(point => point.Y);
            maxV = points.Max(point => point.Y);

            var corners = new HashSet<int>();
            foreach (Point2 point in points)
            {
                int u = BoundaryIndex(point.X, minU, maxU);
                int v = BoundaryIndex(point.Y, minV, maxV);
                if (u < 0 || v < 0)
                    throw new InvalidOperationException("У области видимости не удалось определить прямоугольный контур.");

                corners.Add(u + 2 * v);
            }

            if (corners.Count != 4)
                throw new InvalidOperationException("У области видимости не удалось определить четыре угла на плане.");
        }

        // The direction is unit length, so the returned parameters are distances along the grid.
        public bool TryClip(Point2 lineOrigin, Point2 direction, double minimumLength, out double start, out double end)
        {
            Point2 localOrigin = ProjectPoint(lineOrigin);
            start = double.NegativeInfinity;
            end = double.PositiveInfinity;

            return ClipAxis(localOrigin.X, direction.Dot(axisU), minU, maxU, ref start, ref end)
                && ClipAxis(localOrigin.Y, direction.Dot(axisV), minV, maxV, ref start, ref end)
                && end - start > minimumLength;
        }

        private Point2 ProjectPoint(Point2 point)
        {
            Point2 relative = point - origin;
            return new Point2(relative.Dot(axisU), relative.Dot(axisV));
        }

        private static int BoundaryIndex(double coordinate, double min, double max)
        {
            if (Math.Abs(coordinate - min) <= PositionTolerance)
                return 0;
            return Math.Abs(coordinate - max) <= PositionTolerance ? 1 : -1;
        }

        private static bool ClipAxis(double coordinate, double direction, double min, double max, ref double start, ref double end)
        {
            if (Math.Abs(direction) < ParallelTolerance)
                return coordinate >= min - PositionTolerance && coordinate <= max + PositionTolerance;

            double first = (min - coordinate) / direction;
            double second = (max - coordinate) / direction;
            start = Math.Max(start, Math.Min(first, second));
            end = Math.Min(end, Math.Max(first, second));
            return start <= end;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitGridScopeTrim
{
    internal static class GridTrimmer
    {
        private const DatumExtentType ViewExtent = DatumExtentType.ViewSpecific;

        public static GridTrimResult Trim(Document document, ViewPlan view, ScopeFootprint footprint, IReadOnlyList<Element> selected)
        {
            var result = new GridTrimResult();
            double minimumLength = document.Application.ShortCurveTolerance;
            var edits = new List<(Grid Grid, Line Curve)>();

            foreach (Element element in selected)
            {
                if (!(element is Grid grid)
                    || !MultiSegmentGrid.GetMultiSegementGridId(grid).Equals(ElementId.InvalidElementId))
                {
                    result.Skip(element, "составная ось");
                    continue;
                }

                try
                {
                    Line curve = GetTargetCurve(document, view, grid, footprint, minimumLength, result);
                    if (curve == null)
                        continue;

                    bool alreadyAligned = HasSameViewExtents(grid, view, curve);
                    if (alreadyAligned && grid.Pinned)
                        result.AlreadyAligned++;
                    else
                        edits.Add((grid, alreadyAligned ? null : curve));
                }
                catch (Exception exception) when (IsGridEditError(exception))
                {
                    result.Skip(grid, exception.Message);
                }
            }

            if (edits.Count == 0)
                return result;

            using (var transaction = new Transaction(document, "Выравнивание и закрепление осей"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не открыл транзакцию.");

                foreach (var edit in edits)
                {
                    using (var axisEdit = new SubTransaction(document))
                    {
                        if (axisEdit.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Revit не открыл транзакцию для оси.");

                        bool needsPin;
                        try
                        {
                            if (edit.Curve != null)
                            {
                                edit.Grid.SetDatumExtentType(DatumEnds.End0, view, ViewExtent);
                                edit.Grid.SetDatumExtentType(DatumEnds.End1, view, ViewExtent);
                                if (!edit.Grid.IsCurveValidInView(ViewExtent, view, edit.Curve))
                                {
                                    axisEdit.RollBack();
                                    result.Skip(edit.Grid, "Revit отклонил новые границы оси");
                                    continue;
                                }

                                edit.Grid.SetCurveInView(ViewExtent, view, edit.Curve);
                            }

                            needsPin = !edit.Grid.Pinned;
                            if (needsPin)
                                edit.Grid.Pinned = true;
                        }
                        catch (Exception exception) when (IsGridEditError(exception))
                        {
                            axisEdit.RollBack();
                            result.Skip(edit.Grid, exception.Message);
                            continue;
                        }

                        if (axisEdit.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException($"Revit не подтвердил изменение оси «{edit.Grid.Name}».");

                        if (edit.Curve == null)
                            result.AlreadyAligned++;
                        else
                            result.Updated++;

                        if (needsPin)
                            result.NewlyPinned++;
                    }
                }

                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил транзакцию. Изменения осей не сохранены.");
            }

            return result;
        }

        public static ScopeFootprint ReadFootprint(Element scopeBox, Transform placement)
        {
            using (var options = new Options { IncludeNonVisibleObjects = true })
            {
                GeometryElement geometry = scopeBox.get_Geometry(options);
                if (geometry == null)
                    throw new InvalidOperationException($"Геометрия области «{scopeBox.Name}» недоступна.");

                var edges = geometry.OfType<Line>().Where(line => line.IsBound && Math.Abs(line.Direction.Z) < 1e-8)
                    .Select(line => (ToPoint2(placement.OfPoint(line.GetEndPoint(0))),
                        ToPoint2(placement.OfPoint(line.GetEndPoint(1))))).ToList();
                return new ScopeFootprint(edges);
            }
        }

        private static Line GetTargetCurve(Document document, ViewPlan view, Grid grid, ScopeFootprint footprint,
            double minimumLength, GridTrimResult result)
        {
            if (!(grid.Curve is Line))
            {
                result.Skip(grid, "криволинейная ось");
                return null;
            }

            if (!grid.GroupId.Equals(ElementId.InvalidElementId))
            {
                result.Skip(grid, "ось входит в группу");
                return null;
            }

            if (document.IsWorkshared && WorksharingUtils.GetCheckoutStatus(document, grid.Id) == CheckoutStatus.OwnedByOtherUser)
            {
                result.Skip(grid, "ось занята другим пользователем");
                return null;
            }

            if (!grid.CanBeVisibleInView(view) || grid.IsHidden(view))
            {
                result.Skip(grid, "ось недоступна на текущем плане");
                return null;
            }

            var modelCurves = grid.GetCurvesInView(DatumExtentType.Model, view);
            if (modelCurves.Count != 1 || !(modelCurves[0] is Line axis) || !axis.IsBound || Math.Abs(axis.Direction.Z) >= 1e-8)
            {
                result.Skip(grid, "у оси нет одной прямой для выравнивания на плане");
                return null;
            }

            XYZ origin = axis.GetEndPoint(0);
            XYZ direction = axis.Direction;
            if (!footprint.TryClip(ToPoint2(origin), ToPoint2(direction), minimumLength, out double start, out double end))
            {
                result.Skip(grid, "ось не пересекает область отрезком допустимой длины");
                return null;
            }

            return Line.CreateBound(origin + direction * start, origin + direction * end);
        }

        private static bool HasSameViewExtents(Grid grid, ViewPlan view, Line target)
        {
            if (grid.GetDatumExtentTypeInView(DatumEnds.End0, view) != ViewExtent
                || grid.GetDatumExtentTypeInView(DatumEnds.End1, view) != ViewExtent)
                return false;

            var curves = grid.GetCurvesInView(ViewExtent, view);
            return curves.Count == 1 && curves[0] is Line current && current.IsBound
                && (SameEnds(current, target, 0, 1) || SameEnds(current, target, 1, 0));
        }

        private static bool SameEnds(Line current, Line target, int start, int end)
        {
            const double endpointTolerance = 1e-6;
            return current.GetEndPoint(start).DistanceTo(target.GetEndPoint(0)) <= endpointTolerance
                && current.GetEndPoint(end).DistanceTo(target.GetEndPoint(1)) <= endpointTolerance;
        }

        private static Point2 ToPoint2(XYZ point) => new Point2(point.X, point.Y);

        private static bool IsGridEditError(Exception error) =>
            error is Autodesk.Revit.Exceptions.ArgumentException || error is Autodesk.Revit.Exceptions.InvalidOperationException;
    }

    internal sealed class GridTrimResult
    {
        public int Updated { get; set; }
        public int AlreadyAligned { get; set; }
        public int NewlyPinned { get; set; }
        public List<string> Skipped { get; } = new List<string>();

        public void Skip(Element axis, string reason) => Skipped.Add($"«{axis.Name}» (ID {axis.Id.IntegerValue}) — {reason}");
    }
}

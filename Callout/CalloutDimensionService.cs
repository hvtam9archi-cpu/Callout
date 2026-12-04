using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Callout.Logic
{
    // Dimensions use design features, never samples or intersections introduced by XCLIP.
    internal static class CalloutDimensionService
    {
        private const double Tolerance = 1e-6;

        private sealed class Edge
        {
            public Point3d Start, End;
        }

        private sealed class RoundFeature
        {
            public Point3d Center, Chord, Opposite;
            public double Radius;
            public bool IsCircle;
        }

        private sealed class Features
        {
            public readonly List<Edge> Edges = new List<Edge>();
            public readonly List<RoundFeature> Rounds = new List<RoundFeature>();
            public readonly List<Point3d> LinearAnchors = new List<Point3d>();
            public readonly PointPairIndex<RoundFeature> RoundIndex = new PointPairIndex<RoundFeature>();
        }

        // The cells only shortlist candidates. Check the original coordinates and tolerance
        // before treating two features as equal, including features on opposite sides of a cell.
        private sealed class PointCells<T> where T : new()
        {
            private readonly Dictionary<(double X, double Y, double Z), T> cells =
                new Dictionary<(double X, double Y, double Z), T>();

            public T GetOrAdd(Point3d point)
            {
                var key = CellKey(point);
                if (!cells.TryGetValue(key, out T value))
                {
                    value = new T();
                    cells.Add(key, value);
                }
                return value;
            }

            public IEnumerable<T> Neighbors(Point3d point)
            {
                if (cells.Count == 0) yield break;
                var key = CellKey(point);
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                            if (cells.TryGetValue((key.X + x, key.Y + y, key.Z + z), out T value)) yield return value;
            }

            private static (double X, double Y, double Z) CellKey(Point3d p) =>
                (Cell(p.X), Cell(p.Y), Cell(p.Z));
        }

        // Index both positions so many edges sharing one endpoint, or many concentric
        // round features, cannot force comparisons against all preceding features.
        private sealed class PointPairIndex<T>
        {
            private readonly PointCells<PointCells<List<T>>> firstCells = new PointCells<PointCells<List<T>>>();

            public void Add(Point3d first, Point3d second, T value) => firstCells.GetOrAdd(first).GetOrAdd(second).Add(value);

            public IEnumerable<T> Neighbors(Point3d first, Point3d second)
            {
                foreach (var secondCells in firstCells.Neighbors(first))
                    foreach (var values in secondCells.Neighbors(second))
                        foreach (T value in values) yield return value;
            }
        }

        public static double Create(BlockReference source, Curve boundary, IReadOnlyList<Point3d> boundaryPoints,
            Matrix3d transform, BlockTableRecord space, ObjectId style, double scale, double calloutScale,
            Point3d originalCenter, Point3d newCenter, ObjectId layer, Transaction tr)
        {
            var clip = new CalloutClipPolygon(boundaryPoints.Select(p => new ClipPoint(p.X, p.Y)));
            var features = new Features();
            ReadBlock(source.BlockTableRecord, source.BlockTransform, boundary, clip, transform, tr,
                new HashSet<ObjectId>(), features);
            var frame = boundaryPoints.Select(p => p.TransformBy(transform)).ToList();
            double left = frame.Min(p => p.X), right = frame.Max(p => p.X);
            double bottom = frame.Min(p => p.Y), top = frame.Max(p => p.Y);
            bool above = newCenter.Y >= originalCenter.Y, toRight = newCenter.X >= originalCenter.X;
            double lowest = bottom;
            Action<Dimension> append = dimension =>
            {
                using (dimension)
                {
                    dimension.SetDatabaseDefaults(space.Database);
                    dimension.LayerId = layer;
                    dimension.DimensionStyle = style;
                    dimension.Dimlfac = 1.0 / calloutScale;
                    space.AppendEntity(dimension);
                    tr.AddNewlyCreatedDBObject(dimension, true);
                    dimension.RecomputeDimensionBlock(true);
                    lowest = Math.Min(lowest, dimension.GeometricExtents.MinPoint.Y);
                }
            };

            // Same radius means the same actual size, independent of plotted text scale.
            var groups = GroupByRadius(features.Rounds);
            foreach (var group in groups)
            {
                RoundFeature item = group[0];
                Dimension dimension;
                if (item.IsCircle)
                    dimension = new DiametricDimension { ChordPoint = item.Chord,
                        FarChordPoint = item.Opposite, LeaderLength = 4 * scale };
                else
                    dimension = new RadialDimension { Center = item.Center,
                        ChordPoint = item.Chord, LeaderLength = 4 * scale };
                if (group.Count > 1)
                    dimension.DimensionText = group.Count + (item.IsCircle ? "x %%C<>" : "x R<>");
                append(dimension);
            }

            var anchors = new List<Point3d>(features.LinearAnchors);
            var usedEdges = new PointPairIndex<Edge>();
            foreach (Edge edge in features.Edges)
            {
                if (usedEdges.Neighbors(edge.Start, edge.End).Any(e => SameEdge(e, edge)) ||
                    usedEdges.Neighbors(edge.End, edge.Start).Any(e => SameEdge(e, edge))) continue;
                usedEdges.Add(edge.Start, edge.End, edge);
                Vector3d direction = edge.End - edge.Start;
                if (Math.Abs(direction.X) <= Tolerance || Math.Abs(direction.Y) <= Tolerance)
                {
                    anchors.Add(edge.Start);
                    anchors.Add(edge.End);
                    continue;
                }
                // DAL measures the sloping edge itself, rather than its X/Y projections.
                Vector3d normal = new Vector3d(-direction.Y, direction.X, 0).GetNormal();
                Point3d middle = edge.Start + direction * 0.5;
                Point3d frameCenter = new Point3d((left + right) / 2, (bottom + top) / 2, middle.Z);
                if (normal.DotProduct(middle - frameCenter) < 0) normal = -normal;
                append(new AlignedDimension { XLine1Point = edge.Start, XLine2Point = edge.End,
                    DimLinePoint = middle + normal * (8 * scale) });
            }
            // Hole centers express spacing; extrema of circles would duplicate the diameter dim.
            anchors.AddRange(features.Rounds.Where(r => r.IsCircle).Select(r => r.Center));
            CreateChain(anchors, true, above ? top : bottom, above ? 1 : -1, scale, append);
            CreateChain(anchors, false, toRight ? right : left, toRight ? 1 : -1, scale, append);
            return lowest < bottom ? bottom - lowest + 2 * scale : 0;
        }

        private static List<List<RoundFeature>> GroupByRadius(List<RoundFeature> rounds)
        {
            var groups = new List<List<RoundFeature>>();
            var cells = new Dictionary<(bool IsCircle, double Cell), List<int>>();
            foreach (RoundFeature item in rounds)
            {
                double cell = Cell(RadiusMetric(item.Radius));
                int firstMatch = groups.Count;
                for (int offset = -1; offset <= 1; offset++)
                {
                    if (!cells.TryGetValue((item.IsCircle, cell + offset), out List<int> neighbors)) continue;
                    foreach (int index in neighbors)
                        if (index < firstMatch && Near(groups[index][0].Radius, item.Radius)) firstMatch = index;
                }
                if (firstMatch < groups.Count)
                {
                    groups[firstMatch].Add(item);
                    continue;
                }
                if (!cells.TryGetValue((item.IsCircle, cell), out List<int> matches))
                {
                    matches = new List<int>();
                    cells.Add((item.IsCircle, cell), matches);
                }
                matches.Add(groups.Count);
                groups.Add(new List<RoundFeature> { item });
            }
            return groups;
        }

        private static void CreateChain(List<Point3d> anchors, bool horizontal, double reference,
            double sign, double scale, Action<Dimension> append)
        {
            Func<Point3d, double> coordinate = p => horizontal ? p.X : p.Y;
            // Keep a real point on the feature for each ordinate. Never project it onto the frame.
            var ordered = anchors.OrderBy(coordinate).ThenBy(p => horizontal ? -sign * p.Y : -sign * p.X).ToList();
            var points = new List<Point3d>();
            foreach (Point3d point in ordered)
                if (points.Count == 0 || Math.Abs(coordinate(points[points.Count - 1]) - coordinate(point)) > Tolerance) points.Add(point);
            if (points.Count < 2) return;
            // Suppress crowded intermediate stations, retaining overall size and real endpoints.
            var stations = new List<Point3d> { points[0] };
            for (int i = 1; i < points.Count - 1; i++)
                if (coordinate(points[i]) - coordinate(stations.Last()) >= 5 * scale &&
                    coordinate(points.Last()) - coordinate(points[i]) >= 5 * scale) stations.Add(points[i]);
            stations.Add(points.Last());
            for (int i = 1; i < stations.Count; i++) Emit(stations[i - 1], stations[i], 8 * scale, horizontal, reference, sign, append);
            if (stations.Count > 2) Emit(stations.First(), stations.Last(), 14 * scale, horizontal, reference, sign, append);
        }

        private static void Emit(Point3d a, Point3d b, double offset, bool horizontal,
            double reference, double sign, Action<Dimension> append)
        {
            append(new RotatedDimension { XLine1Point = a, XLine2Point = b,
                Rotation = horizontal ? 0 : Math.PI / 2,
                DimLinePoint = horizontal ? new Point3d(a.X, reference + sign * offset, a.Z)
                    : new Point3d(reference + sign * offset, a.Y, a.Z) });
        }

        private static void ReadBlock(ObjectId id, Matrix3d matrix, Curve boundary, CalloutClipPolygon clip,
            Matrix3d final, Transaction tr, HashSet<ObjectId> active, Features result)
        {
            if (!active.Add(id)) return;
            try
            {
                foreach (ObjectId child in (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead))
                {
                    if (child.IsErased) continue;
                    var entity = tr.GetObject(child, OpenMode.ForRead) as Entity;
                    if (!IsVisible(entity, tr)) continue;
                    if (entity is BlockReference block)
                        ReadBlock(block.BlockTableRecord, matrix * block.BlockTransform, boundary, clip, final, tr, active, result);
                    else if (entity is Curve curve)
                    {
                        try { ReadCurve(curve, matrix, boundary, clip, final, result); }
                        catch (Autodesk.AutoCAD.Runtime.Exception ex) when
                            (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.DegenerateGeometry) { }
                    }
                }
            }
            finally { active.Remove(id); }
        }

        internal static bool IsVisible(Entity entity, Transaction tr)
        {
            if (entity == null || !entity.Visible) return false;
            var layer = (LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead);
            return !layer.IsOff && !layer.IsFrozen;
        }

        private static void ReadCurve(Curve curve, Matrix3d matrix, Curve boundary, CalloutClipPolygon clip,
            Matrix3d final, Features result)
        {
            if (!(curve is Line || curve is Polyline || curve is Polyline2d || curve is Arc || curve is Circle || curve is Ellipse)) return;
            if (curve.ObjectId == boundary.ObjectId && !curve.ObjectId.IsNull) return;
            // Also exclude a boundary embedded in a source/nested block, regardless of its layer.
            if (curve.Closed && OnBoundary(curve, matrix, boundary)) return;
            if (curve is Polyline ring && ring.Closed && ring.NumberOfVertices == 2 &&
                Math.Abs(Math.Abs(ring.GetBulgeAt(0)) - 1) <= Tolerance &&
                Math.Abs(ring.GetBulgeAt(0) - ring.GetBulgeAt(1)) <= Tolerance)
            {
                using (CircularArc3d segment = ring.GetArcSegmentAt(0))
                using (var roundCurve = new Circle(segment.Center, segment.Normal, segment.Radius))
                    ReadCurve(roundCurve, matrix, boundary, clip, final, result);
                return;
            }
            if (curve is Polyline || curve is Polyline2d)
            {
                var pieces = new DBObjectCollection();
                try
                {
                    curve.Explode(pieces);
                    foreach (DBObject piece in pieces)
                        if (piece is Curve segment) ReadCurve(segment, matrix, boundary, clip, final, result);
                }
                finally { foreach (DBObject piece in pieces) piece.Dispose(); }
                return;
            }
            if (curve is Line line)
            {
                Point3d a = line.StartPoint.TransformBy(matrix), b = line.EndPoint.TransformBy(matrix);
                if (a.DistanceTo(b) <= Tolerance || !Inside(a, boundary, clip) || !Inside(b, boundary, clip)) return;
                // Endpoints inside a concave polygon do not imply the entire edge is visible.
                if (clip.GetBoundaryParameters(new ClipPoint(a.X, a.Y), new ClipPoint(b.X, b.Y)).Count > 0) return;
                result.Edges.Add(new Edge { Start = a.TransformBy(final), End = b.TransformBy(final) });
                return;
            }
            double startParameter = curve.StartParam;
            double endParameter = curve.EndParam;
            ClipPoint previous = default;
            for (int i = 0; i <= 144; i++)
            {
                Point3d p = curve.GetPointAtParameter(startParameter + (endParameter - startParameter) * i / 144).TransformBy(matrix);
                if (!Inside(p, boundary, clip)) return; // Never dimension a partly clipped arc/hole.
                var current = new ClipPoint(p.X, p.Y);
                if (i > 0 && clip.GetBoundaryParameters(previous, current).Count > 0) return;
                previous = current;
            }
            Matrix3d total = final * matrix;
            // Test circularity in the curve's own plane (including reflection and planar scaling).
            Vector3d normal = curve is Circle c ? c.Normal : curve is Arc arc ? arc.Normal : Vector3d.ZAxis;
            Matrix3d plane = Matrix3d.PlaneToWorld(normal);
            Vector3d x = Vector3d.XAxis.TransformBy(plane).TransformBy(total);
            Vector3d y = Vector3d.YAxis.TransformBy(plane).TransformBy(total);
            bool circular = Near(x.Length, y.Length) && Math.Abs(x.DotProduct(y)) <= Tolerance * x.Length * y.Length;
            if (!(curve is Circle || curve is Arc) || !circular)
            {
                // Elliptical features have meaningful width/height, but no circular radius.
                AddConicAnchors(curve, total, result.LinearAnchors);
                return;
            }
            Point3d center = (curve is Circle circle ? circle.Center : ((Arc)curve).Center).TransformBy(total);
            Point3d chord = curve.GetPointAtParameter((startParameter + endParameter) / 2).TransformBy(total);
            double radius = center.DistanceTo(chord);
            if (radius <= Tolerance) return;
            var round = new RoundFeature { Center = center, Chord = chord, Opposite = center - (chord - center),
                Radius = radius, IsCircle = curve is Circle };
            Point3d key = round.IsCircle ? new Point3d(RadiusMetric(radius), 0, 0) : chord;
            if (result.RoundIndex.Neighbors(center, key).Any(r => r.IsCircle == round.IsCircle && Near(r.Radius, radius) &&
                r.Center.DistanceTo(center) <= Tolerance && (round.IsCircle || r.Chord.DistanceTo(chord) <= Tolerance))) return;
            result.RoundIndex.Add(center, key, round);
            result.Rounds.Add(round);
        }

        private static void AddConicAnchors(Curve curve, Matrix3d total, List<Point3d> anchors)
        {
            Point3d center;
            Vector3d x, y;
            double start, end;
            if (curve is Ellipse ellipse)
            {
                center = ellipse.Center;
                x = ellipse.MajorAxis;
                y = ellipse.MinorAxis;
                start = ellipse.StartParam;
                end = ellipse.EndParam;
            }
            else
            {
                center = curve is Circle circle ? circle.Center : ((Arc)curve).Center;
                Vector3d normal = curve is Circle c ? c.Normal : ((Arc)curve).Normal;
                x = curve.StartPoint - center;
                y = normal.CrossProduct(x);
                start = 0;
                end = curve.EndParam - curve.StartParam;
            }
            center = center.TransformBy(total);
            x = x.TransformBy(total);
            y = y.TransformBy(total);
            // Exact tangent extrema, so a rotated ellipse's size does not depend on sample count.
            var parameters = new List<double> { start, end };
            foreach (double angle in new[] { Math.Atan2(y.X, x.X), Math.Atan2(y.Y, x.Y) })
                foreach (double candidate in new[] { angle, angle + Math.PI })
                {
                    double t = candidate;
                    while (t < start) t += 2 * Math.PI;
                    if (t <= end + Tolerance) parameters.Add(t);
                }
            anchors.AddRange(parameters.Select(t => center + x * Math.Cos(t) + y * Math.Sin(t)));
        }

        private static bool OnBoundary(Curve curve, Matrix3d matrix, Curve boundary)
        {
            // Sampling each polyline interval preserves short corners and bulged segments.
            int count = curve is Polyline p ? Math.Max(144, p.NumberOfVertices * 8) : 144;
            for (int i = 0; i < count; i++)
            {
                Point3d point = curve.GetPointAtParameter(curve.StartParam + (curve.EndParam - curve.StartParam) * i / count).TransformBy(matrix);
                if (boundary.GetClosestPointTo(point, false).DistanceTo(point) > Tolerance) return false;
            }
            return true;
        }

        private static bool Inside(Point3d p, Curve boundary, CalloutClipPolygon clip) =>
            clip.Contains(new ClipPoint(p.X, p.Y)) && boundary.GetClosestPointTo(p, false).DistanceTo(p) > Tolerance;
        private static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));
        // A logarithmic coordinate keeps the search radius bounded for relative tolerances.
        private static double RadiusMetric(double radius) => radius <= 1 ? radius : 1 + Math.Log(radius);
        private static double Cell(double value) => Math.Floor(value / (2 * Tolerance));
        private static bool SameEdge(Edge a, Edge b) =>
            (a.Start.DistanceTo(b.Start) <= Tolerance && a.End.DistanceTo(b.End) <= Tolerance) ||
            (a.Start.DistanceTo(b.End) <= Tolerance && a.End.DistanceTo(b.Start) <= Tolerance);
    }
}

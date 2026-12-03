using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Callout.Logic;
using Callout.Services;

namespace Callout.NativeTests
{
    internal static class AnnotationTests
    {
        private static readonly MethodInfo CreateDimensions = typeof(CalloutCoreLogic).GetMethod(
            "CreateAutoDimensionGeometry", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly MethodInfo PlaceBubble = typeof(CalloutCoreLogic).Assembly.GetType(
            "Callout.Logic.CalloutBubblePlacement", true).GetMethod("Place");

        public static void Run(string output)
        {
            CheckFrameExclusion();
            CheckDimensionTypes(Matrix3d.Identity, "ordinary");
            CheckDimensionTypes(Matrix3d.Displacement(new Vector3d(15, -20, 0)) *
                Matrix3d.Rotation(0.3, Vector3d.ZAxis, Point3d.Origin) *
                Matrix3d.Mirroring(new Plane(Point3d.Origin, Vector3d.XAxis)), "nested/mirrored");
            CheckClippedFeatures();
            CheckBulgesAndNonuniform();
            CheckBubblePlacement(output);
            File.WriteAllText(Path.Combine(output, "annotations.txt"),
                "PASS: frame/hidden/annotation exclusion; native DRA/DDI/DAL/linear dimensions; real feature anchors; " +
                "distinct close radii; scaling/mirror; clipped features; bulges/ellipse; crowded/repeated CT1 bubbles and exact leader ends; saved DWG.");
        }

        private static void CheckFrameExclusion()
        {
            WithFixture((db, tr, space, source, definition, boundary) =>
            {
                Append(definition, tr, Rectangle(-100, -100, 100, 100));
                var hidden = new Line(new Point3d(-20, 0, 0), new Point3d(20, 0, 0)) { Visible = false };
                Append(definition, tr, hidden);
                var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                var off = new LayerTableRecord { Name = "ANNOTATION_TEST_OFF", IsOff = true };
                layers.Add(off);
                tr.AddNewlyCreatedDBObject(off, true);
                Append(definition, tr, new Line(new Point3d(-40, 5, 0), new Point3d(40, 5, 0)) { LayerId = off.ObjectId });
                Append(definition, tr, new DBText { TextString = "not a feature", Height = 3, Position = Point3d.Origin });
                Append(definition, tr, new RotatedDimension(0, Point3d.Origin, new Point3d(30, 0, 0), new Point3d(0, 10, 0), "", db.Dimstyle));
                Create(source, boundary, space, tr, 1, 1);
                Check(Dimensions(space, tr).Count == 0, "Frame, hidden geometry or annotations generated dimensions.");
            });
        }

        private static void CheckDimensionTypes(Matrix3d nestedTransform, string name)
        {
            WithFixture((db, tr, space, source, definition, boundary) =>
            {
                var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var nested = new BlockTableRecord { Name = "DIM_FEATURES" };
                table.Add(nested);
                tr.AddNewlyCreatedDBObject(nested, true);
                Append(nested, tr, Rectangle(-30, -20, 30, 20));
                Append(nested, tr, new Line(new Point3d(-10, 0, 0), new Point3d(-7, 4, 0)));
                Append(nested, tr, new Arc(new Point3d(0, 20, 0), 7, 0, Math.PI));
                Append(nested, tr, new Circle(new Point3d(10, 0, 0), Vector3d.ZAxis, 4));
                Append(nested, tr, new Circle(new Point3d(25, 0, 0), Vector3d.ZAxis, 4.02));
                Append(definition, tr, new BlockReference(Point3d.Origin, nested.ObjectId) { BlockTransform = nestedTransform });
                Create(source, boundary, space, tr, 3, 3);
                var dims = Dimensions(space, tr);
                Check(dims.OfType<RadialDimension>().Count() == 1, name + ": arc did not produce DRA.");
                Check(dims.OfType<DiametricDimension>().Count() == 2, name + ": close but different holes were merged.");
                // AutoCAD's Measurement already includes DIMLFAC; coordinates remain enlarged.
                Check(dims.OfType<AlignedDimension>().Any(d => Math.Abs(d.Measurement - 5) < 1e-6), name + ": missing DAL for 3/4/5 edge.");
                Check(Math.Abs(dims.OfType<RadialDimension>().Single().Measurement - 7) < 1e-6, name + ": incorrect radius.");
                Check(dims.All(d => Math.Abs(d.Dimlfac - 1.0 / 3) < 1e-9), name + ": incorrect measurement scale.");
                Check(dims.All(d => d.LayerId == source.LayerId && !d.DimBlockId.IsNull), name + ": layer/display block lost.");
                Matrix3d inverse = (DetailTransform(3) * nestedTransform).Inverse();
                var realPoints = new[] { new Point3d(-30,-20,0), new Point3d(30,-20,0), new Point3d(30,20,0),
                    new Point3d(-30,20,0), new Point3d(10,0,0), new Point3d(25,0,0) };
                foreach (RotatedDimension dim in dims.OfType<RotatedDimension>())
                {
                    Check(realPoints.Any(p => p.DistanceTo(dim.XLine1Point.TransformBy(inverse)) < 1e-6), name + ": first anchor is not on a feature.");
                    Check(realPoints.Any(p => p.DistanceTo(dim.XLine2Point.TransformBy(inverse)) < 1e-6), name + ": second anchor is not on a feature.");
                }
            });
        }

        private static void CheckClippedFeatures()
        {
            WithFixture((db, tr, space, source, definition, boundary) =>
            {
                Append(definition, tr, new Line(new Point3d(-150, 0, 0), new Point3d(150, 0, 0)));
                Append(definition, tr, new Circle(new Point3d(99, 0, 0), Vector3d.ZAxis, 10));
                Append(definition, tr, new Arc(new Point3d(-99, 0, 0), 10, 0, Math.PI));
                Create(source, boundary, space, tr, 1, 1);
                Check(Dimensions(space, tr).Count == 0, "Clipping intersections/partial features generated false dimensions.");
            });
        }

        private static void CheckBulgesAndNonuniform()
        {
            WithFixture((db, tr, space, source, definition, boundary) =>
            {
                var ring = new Polyline(2);
                ring.AddVertexAt(0, new Point2d(-4, 0), 1, 0, 0);
                ring.AddVertexAt(1, new Point2d(4, 0), 1, 0, 0);
                ring.Closed = true;
                Append(definition, tr, ring);
                var bulge = new Polyline(3);
                bulge.AddVertexAt(0, new Point2d(10, 0), 1, 0, 0);
                bulge.AddVertexAt(1, new Point2d(20, 0), 0, 0, 0);
                bulge.AddVertexAt(2, new Point2d(20, 20), 0, 0, 0);
                Append(definition, tr, bulge);
                Create(source, boundary, space, tr, 1, 1);
                var dims = Dimensions(space, tr);
                Check(dims.OfType<DiametricDimension>().Count() == 1, "Circular polyline should use DDI.");
                Check(dims.OfType<RadialDimension>().Count() == 1, "Bulge should use DRA.");
            });
            WithFixture((db, tr, space, source, definition, boundary) =>
            {
                Append(definition, tr, new Circle(Point3d.Origin, Vector3d.ZAxis, 10));
                source.ScaleFactors = new Scale3d(2, 1, 1);
                source.Rotation = 0.37;
                Create(source, boundary, space, tr, 1, 1);
                var dims = Dimensions(space, tr);
                Check(!dims.Any(d => d is RadialDimension || d is DiametricDimension), "Elliptical circle got a false circular dimension.");
                double width = 20 * Math.Sqrt(4 * Math.Pow(Math.Cos(0.37), 2) + Math.Pow(Math.Sin(0.37), 2));
                Check(dims.OfType<RotatedDimension>().Any(d => Math.Abs(d.Measurement - width) < 1e-6), "Exact rotated ellipse width lost.");
            });
        }

        private static void CheckBubblePlacement(string output)
        {
            using (var db = new Database(true, true))
            using (new WorkingDatabaseScope(db))
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var boundary = (Polyline)Append(space, tr, Rectangle(0, 0, 20, 20));
                boundary.Elevation = 12;
                // Occupy the old fixed top-right position, including obstacles nested in blocks.
                var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var obstruction = new BlockTableRecord { Name = "BUBBLE_OBSTACLE" };
                table.Add(obstruction);
                tr.AddNewlyCreatedDBObject(obstruction, true);
                Append(obstruction, tr, Rectangle(24, 24, 45, 45));
                Append(space, tr, new BlockReference(Point3d.Origin, obstruction.ObjectId));
                Append(space, tr, new DBText { TextString = "Existing annotation", Height = 4, Position = new Point3d(24, 12, 0) });
                ObjectId bubbleDefinition = CalloutHelpers.EnsureDetailCalloutBlock(db, tr);
                var bubbles = new List<BlockReference>();
                for (int i = 0; i < 8; i++)
                {
                    var bubble = (BlockReference)Append(space, tr, new BlockReference(new Point3d(10, 10, 12), bubbleDefinition));
                    CalloutHelpers.ApplyDictionaryAttributes(tr, bubble, new Dictionary<string, string> {
                        { "VIEWNUMBER", "CT" + (i + 1).ToString("D2") }, { "SHEETNUMBER", i % 2 == 0 ? "" : "A-01" } });
                    var before = new HashSet<ObjectId>(space.Cast<ObjectId>());
                    PlaceBubble.Invoke(null, new object[] { bubble, boundary, 1.0, db.Clayer, space, tr });
                    var leader = space.Cast<ObjectId>().Where(id => !before.Contains(id)).Select(id => tr.GetObject(id, OpenMode.ForRead))
                        .OfType<Polyline>().Single(p => !p.Closed);
                    Check(boundary.GetClosestPointTo(leader.StartPoint, false).DistanceTo(leader.StartPoint) < 1e-6, "Leader misses source boundary.");
                    Check(Math.Abs(leader.EndPoint.DistanceTo(bubble.Position) - 6) < 1e-6, "Leader misses bubble circumference.");
                    Check(Math.Abs(bubble.Position.Z - 12) < 1e-6 && Math.Abs(leader.Elevation - 12) < 1e-6, "Bubble/leader elevation lost.");
                    Check(bubble.Position.DistanceTo(new Point3d(32, 32, 12)) > 12, "Bubble overlaps old occupied location.");
                    foreach (var earlier in bubbles)
                        Check(bubble.Position.DistanceTo(earlier.Position) > 12, "Repeated CT1 bubbles overlap.");
                    foreach (ObjectId id in bubble.AttributeCollection)
                    {
                        var attribute = (AttributeReference)tr.GetObject(id, OpenMode.ForRead);
                        Check(attribute.AlignmentPoint.DistanceTo(bubble.Position) < 5, "Bubble attributes did not move with bubble: " +
                            attribute.Tag + "=" + attribute.Position + " alignment=" + attribute.AlignmentPoint + " bubble=" + bubble.Position);
                    }
                    bubbles.Add(bubble);
                }
                tr.Commit();
                db.SaveAs(Path.Combine(output, "annotation-bubble-layout.dwg"), DwgVersion.Current);
            }
        }

        private static void WithFixture(Action<Database, Transaction, BlockTableRecord, BlockReference, BlockTableRecord, Polyline> action)
        {
            using (var db = new Database(true, true))
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var definition = new BlockTableRecord { Name = "ANNOTATION_SOURCE" };
                table.Add(definition);
                tr.AddNewlyCreatedDBObject(definition, true);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var source = (BlockReference)Append(space, tr, new BlockReference(Point3d.Origin, definition.ObjectId));
                var boundary = (Polyline)Append(space, tr, Rectangle(-100, -100, 100, 100));
                action(db, tr, space, source, definition, boundary);
                tr.Commit();
            }
        }

        private static Matrix3d DetailTransform(double factor) => Matrix3d.Displacement(new Vector3d(500, 500, 0)) * Matrix3d.Scaling(factor, Point3d.Origin);

        private static void Create(BlockReference source, Polyline boundary, BlockTableRecord space, Transaction tr, double scale, double factor)
        {
            CreateDimensions.Invoke(null, new object[] { source, boundary, DetailTransform(factor), space, source.Database.Dimstyle,
                scale, factor, Point3d.Origin, new Point3d(500, 500, 0), source.Database.Clayer, tr });
        }

        private static List<Dimension> Dimensions(BlockTableRecord space, Transaction tr) =>
            space.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead)).OfType<Dimension>().ToList();

        private static Entity Append(BlockTableRecord record, Transaction tr, Entity entity)
        {
            record.AppendEntity(entity);
            tr.AddNewlyCreatedDBObject(entity, true);
            return entity;
        }

        private static Polyline Rectangle(double left, double bottom, double right, double top)
        {
            var polyline = new Polyline(4);
            polyline.AddVertexAt(0, new Point2d(left, bottom), 0, 0, 0);
            polyline.AddVertexAt(1, new Point2d(right, bottom), 0, 0, 0);
            polyline.AddVertexAt(2, new Point2d(right, top), 0, 0, 0);
            polyline.AddVertexAt(3, new Point2d(left, top), 0, 0, 0);
            polyline.Closed = true;
            return polyline;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private sealed class WorkingDatabaseScope : IDisposable
        {
            private readonly Database previous = HostApplicationServices.WorkingDatabase;
            public WorkingDatabaseScope(Database database) { HostApplicationServices.WorkingDatabase = database; }
            public void Dispose() { HostApplicationServices.WorkingDatabase = previous; }
        }
    }
}

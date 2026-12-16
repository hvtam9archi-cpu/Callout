using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using ClipBoundary = Autodesk.AutoCAD.GraphicsInterface.ClipBoundary;
using Callout.Jigs;
using Callout.Logic;

namespace Callout.NativeTests
{
    internal static class JigPreviewTests
    {
        private const double Tolerance = 1.0e-7;
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Point2d[] Crop = {
            new Point2d(0, 0), new Point2d(16, 0), new Point2d(16, 6),
            new Point2d(6, 6), new Point2d(6, 16), new Point2d(0, 16)
        };
        private static readonly Point2d[] OldCrop = {
            new Point2d(22, 22), new Point2d(34, 22), new Point2d(34, 34), new Point2d(22, 34)
        };
        private static readonly MethodInfo CreateJig = typeof(CalloutCoreLogic).GetMethod("CreateCalloutJig",
            BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly MethodInfo CreateClip = typeof(CalloutJig).GetMethod("CreateClipBoundary", PrivateInstance,
            null, new[] { typeof(Matrix3d) }, null);

        public static void Run(string output)
        {
            Check(CreateJig != null && CreateClip != null, "The jig crop creation methods are missing.");
            RunCase(false, false);
            RunCase(true, true);
            File.WriteAllText(Path.Combine(output, "jig-preview.txt"),
                "PASS: CT/CT1 preview apertures follow 1x/4x/2x scaling and movement for elevated rotated source blocks; " +
                "concavity, detached block/attributes, old XClip isolation and source drawing after jig disposal.");
        }

        private static void RunCase(bool existingClip, bool isFarCallout)
        {
            using (var database = new Database(true, true))
            {
                Database previous = HostApplicationServices.WorkingDatabase;
                try
                {
                    HostApplicationServices.WorkingDatabase = database;
                    RunFixture(database, existingClip, isFarCallout);
                }
                finally { HostApplicationServices.WorkingDatabase = previous; }
            }
        }

        private static void RunFixture(Database database, bool existingClip, bool isFarCallout)
        {
            Matrix3d sourceTransform = Matrix3d.Displacement(new Vector3d(240, -85, 12)) *
                Matrix3d.Rotation(0.58, Vector3d.ZAxis, Point3d.Origin) * Matrix3d.Scaling(1.5, Point3d.Origin);
            Point3d basePoint = new Point3d(8, 8, 0).TransformBy(sourceTransform);
            Point3d[] cropInWorld = Crop.Select(p => new Point3d(p.X, p.Y, 0).TransformBy(sourceTransform)).ToArray();
            ObjectId sourceId, definitionId, boundaryId, attributeId, oldFilterId = ObjectId.Null;
            var expectedAttributePosition = new Point3d(2, 4, 0).TransformBy(sourceTransform);
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var table = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForWrite);
                var models = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                using (var definition = new BlockTableRecord { Name = "CT_JIG_SOURCE" })
                {
                    definitionId = table.Add(definition);
                    transaction.AddNewlyCreatedDBObject(definition, true);
                    AddLine(transaction, definition, 2, 2, 4, 2, 3); // Inside the new crop.
                    AddLine(transaction, definition, -5, 3, 25, 3, 4); // Crosses both crop edges.
                    AddLine(transaction, definition, 9, 11, 13, 11, 6); // In the concave notch.
                    AddLine(transaction, definition, 24, 24, 30, 24, 1); // Inside the old crop only.
                    using (var note = new AttributeDefinition())
                    {
                        note.SetDatabaseDefaults(database);
                        note.Tag = "PREVIEW_NOTE";
                        note.TextString = "Inside";
                        note.Position = new Point3d(2, 4, 0);
                        note.Height = 1;
                        definition.AppendEntity(note);
                        transaction.AddNewlyCreatedDBObject(note, true);
                    }
                }
                using (var source = new BlockReference(Point3d.Origin, definitionId))
                using (var attribute = new AttributeReference())
                using (var boundary = new Polyline(Crop.Length) { Elevation = cropInWorld[0].Z })
                {
                    sourceId = models.AppendEntity(source);
                    transaction.AddNewlyCreatedDBObject(source, true);
                    source.TransformBy(sourceTransform);
                    attribute.SetDatabaseDefaults(database);
                    attribute.Tag = "PREVIEW_NOTE";
                    attribute.TextString = "Inside";
                    attribute.Height = 1.5;
                    attribute.Position = expectedAttributePosition;
                    attributeId = source.AttributeCollection.AppendAttribute(attribute);
                    transaction.AddNewlyCreatedDBObject(attribute, true);
                    if (existingClip) oldFilterId = AddOldClip(transaction, source);

                    for (int i = 0; i < cropInWorld.Length; i++)
                        boundary.AddVertexAt(i, new Point2d(cropInWorld[i].X, cropInWorld[i].Y), 0, 0, 0);
                    boundary.Closed = true;
                    boundaryId = models.AppendEntity(boundary);
                    transaction.AddNewlyCreatedDBObject(boundary, true);
                }
                transaction.Commit();
            }

            CalloutJig jig;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var source = (BlockReference)transaction.GetObject(sourceId, OpenMode.ForRead);
                var boundary = (Polyline)transaction.GetObject(boundaryId, OpenMode.ForRead);
                jig = (CalloutJig)CreateJig.Invoke(null, new object[] { transaction, source, boundary, basePoint, isFarCallout });
                transaction.Commit();
            }

            using (jig)
            {
                var preview = (BlockReference)typeof(CalloutJig).GetField("_previewBlock", PrivateInstance).GetValue(jig);
                var attributes = (List<AttributeReference>)typeof(CalloutJig).GetField("_previewAttributes", PrivateInstance).GetValue(jig);
                Check(preview.ObjectId.IsNull && preview.ExtensionDictionary.IsNull && preview.BlockTableRecord == definitionId,
                    "The preview must use a fresh detached block reference without the source XClip.");
                CheckTransform(preview.BlockTransform, sourceTransform, "The preview block transform differs from the source.");
                Check(attributes.Count == 1 && attributes[0].ObjectId.IsNull && attributes[0].TextString == "Inside" &&
                    attributes[0].Position.DistanceTo(expectedAttributePosition) <= Tolerance,
                    "A detached source attribute is missing or was moved.");

                var stationaryCursor = new Point3d(981, 465, 31);
                AssertAperture(jig, cropInWorld, basePoint, stationaryCursor, 1);
                AssertAperture(jig, cropInWorld, basePoint, stationaryCursor, 4);
                AssertAperture(jig, cropInWorld, basePoint, stationaryCursor, 2);
                AssertAperture(jig, cropInWorld, basePoint, new Point3d(-409, 127, 4), 2);
                CheckTransform(preview.BlockTransform, sourceTransform, "Changing the aperture transformed the detached block in place.");
            }

            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var source = (BlockReference)transaction.GetObject(sourceId, OpenMode.ForRead);
                var models = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForRead);
                var boundary = (Polyline)transaction.GetObject(boundaryId, OpenMode.ForRead);
                var attribute = (AttributeReference)transaction.GetObject(attributeId, OpenMode.ForRead);
                Check(new HashSet<ObjectId>(models.Cast<ObjectId>()).SetEquals(new[] { sourceId, boundaryId }),
                    "The preview appended or removed an entity in model space.");
                CheckTransform(source.BlockTransform, sourceTransform, "The source block was transformed by the jig.");
                Check(attribute.Position.DistanceTo(expectedAttributePosition) <= Tolerance,
                    "The source attribute was transformed by the jig.");
                for (int i = 0; i < cropInWorld.Length; i++)
                    Check(boundary.GetPoint3dAt(i).DistanceTo(cropInWorld[i]) <= Tolerance, "The source boundary was changed.");
                if (existingClip)
                {
                    var extension = (DBDictionary)transaction.GetObject(source.ExtensionDictionary, OpenMode.ForRead);
                    var filters = (DBDictionary)transaction.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForRead);
                    Check(filters.GetAt("SPATIAL") == oldFilterId, "The jig replaced the source XClip.");
                    var filter = (SpatialFilter)transaction.GetObject(oldFilterId, OpenMode.ForRead);
                    Point2dCollection points = filter.Definition.GetPoints();
                    Check(filter.Definition.Enabled && points.Count == OldCrop.Length, "The jig changed the source XClip state.");
                    for (int i = 0; i < points.Count; i++)
                        Check(points[i].GetDistanceTo(OldCrop[i]) <= Tolerance, "The jig replaced the source XClip points.");
                }
                else Check(source.ExtensionDictionary.IsNull, "The jig added metadata to an unclipped source.");
            }
        }

        private static void AssertAperture(CalloutJig jig, Point3d[] original, Point3d basePoint, Point3d cursor, double scale)
        {
            Matrix3d placement = Matrix3d.Displacement(cursor - Point3d.Origin) * Matrix3d.Scaling(scale, Point3d.Origin) *
                Matrix3d.Displacement(Point3d.Origin - basePoint);
            using (var aperture = (ClipBoundary)CreateClip.Invoke(jig, new object[] { placement }))
            {
                Point2dCollection points = aperture.GetAptPoints();
                Check(points.Count == original.Length, "Concave aperture lost a vertex at scale " + scale + ".");
                Check(!aperture.ClippingFront && !aperture.ClippingBack && !aperture.DrawBoundary,
                    "The preview unexpectedly applies a depth plane or draws the clip aperture.");
                Check(aperture.NormalVector.IsParallelTo(Vector3d.ZAxis) &&
                    Math.Abs(aperture.Point.Z - (cursor.Z + (original[0].Z - basePoint.Z) * scale)) <= Tolerance,
                    "The aperture was not placed on the transformed source plane.");
                CheckTransform(aperture.TransformToClipSpace, Matrix3d.Identity, "Final WCS clip points were transformed twice.");
                CheckTransform(aperture.TransformInverseBlockRefXForm, Matrix3d.Identity, "The aperture inherited a nested model transform.");
                for (int i = 0; i < points.Count; i++)
                {
                    var expected = new Point2d(cursor.X + (original[i].X - basePoint.X) * scale,
                        cursor.Y + (original[i].Y - basePoint.Y) * scale);
                    Check(points[i].GetDistanceTo(expected) <= Tolerance, "The aperture did not match the moving detail at scale " + scale + ".");
                }
            }
        }

        private static ObjectId AddOldClip(Transaction transaction, BlockReference source)
        {
            source.CreateExtensionDictionary();
            var dictionary = (DBDictionary)transaction.GetObject(source.ExtensionDictionary, OpenMode.ForWrite);
            using (var filters = new DBDictionary())
            using (var clip = new SpatialFilter { Definition = new SpatialFilterDefinition(new Point2dCollection(OldCrop),
                Vector3d.ZAxis, 0, 1.0e300, 1.0e300, true) })
            {
                dictionary.SetAt("ACAD_FILTER", filters);
                transaction.AddNewlyCreatedDBObject(filters, true);
                ObjectId id = filters.SetAt("SPATIAL", clip);
                transaction.AddNewlyCreatedDBObject(clip, true);
                return id;
            }
        }

        private static void AddLine(Transaction transaction, BlockTableRecord definition,
            double x1, double y1, double x2, double y2, int color)
        {
            using (var entity = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0)) { ColorIndex = color })
            {
                definition.AppendEntity(entity);
                transaction.AddNewlyCreatedDBObject(entity, true);
            }
        }

        private static void CheckTransform(Matrix3d actual, Matrix3d expected, string message)
        {
            double[] a = actual.ToArray(), b = expected.ToArray();
            for (int i = 0; i < a.Length; i++) Check(Math.Abs(a[i] - b[i]) <= Tolerance, message);
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

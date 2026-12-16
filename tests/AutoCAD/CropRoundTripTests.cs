using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.Logic;

namespace Callout.NativeTests
{
    public class CropRoundTripTests
    {
        private static readonly Type CropStorage = typeof(CalloutCoreLogic).Assembly.GetType("Callout.Logic.CalloutCropStorage", true);
        private static readonly MethodInfo RepairClip = CropStorage.GetMethod("EnsureCloneable");
        private static readonly MethodInfo SynchronizeCrops = CropStorage.GetMethod("Synchronize");

        [CommandMethod("CTNATIVEREGRESSION", CommandFlags.Modal)]
        public void Run()
        {
            string output = Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT");
            if (string.IsNullOrEmpty(output)) return;
            Directory.CreateDirectory(output);
            string result = Path.Combine(output, "result.txt");
            try
            {
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(typeof(CalloutCoreLogic).Assembly.Location))).Replace("-", "");
                    Check(hash == Environment.GetEnvironmentVariable("CALLOUT_EXPECTED_HASH"), "The host loaded a different Callout.dll.");
                }
                RunCase(output, "translated", Matrix3d.Displacement(new Vector3d(1400, -750, 0)), false);
                RunCase(output, "rotated-scaled", Matrix3d.Displacement(new Vector3d(-850, 2000, 0)) *
                    Matrix3d.Rotation(0.45, Vector3d.ZAxis, Point3d.Origin) * Matrix3d.Scaling(2.5, Point3d.Origin), false);
                RunCase(output, "mirrored", Matrix3d.Displacement(new Vector3d(300, 400, 0)) *
                    Matrix3d.Mirroring(new Plane(Point3d.Origin, Vector3d.XAxis)), false);
                RunCase(output, "legacy-repaired", Matrix3d.Identity, true);
                RunCase(output, "elevated", Matrix3d.Displacement(new Vector3d(120, -300, 180)), false);
                RunSameDrawingCopyCase(output);
                RunReplacedFilterCase(output);
                ErasedReferenceTests.Run(output);
                JigPreviewTests.Run(output);
                AnnotationTests.Run(output);
                LeaderLinkTests.RunSideDatabaseTests(output);
                PortableDrawingFixture.Create(output);
                File.WriteAllText(result, "PASS: five crop roundtrips; same-drawing COPY before/after reopen; replaced-filter references; linked leaders and portability.");
            }
            catch (System.Exception ex)
            {
                File.WriteAllText(result, "FAIL: " + ex);
            }
        }

        private static void RunCase(string output, string name, Matrix3d transform, bool testRepair)
        {
            string sourcePath = Path.Combine(output, name + "-source.dwg");
            string clipboardPath = Path.Combine(output, name + "-clipboard.dwg");
            string destinationPath = Path.Combine(output, name + "-destination.dwg");
            Handle sourceHandle;
            using (Database source = new Database(true, true))
            {
                ObjectId sourceId = CreateClippedBlock(source, transform);
                AssertCrop(source, sourceId);
                AssertDisabledDepthPlanes(source, Path.Combine(output, name + "-depth.dxf"));
                sourceHandle = sourceId.Handle;
                source.SaveAs(sourcePath, DwgVersion.Current);
            }

            using (Database reopened = Open(sourcePath))
            {
                ObjectId sourceId = reopened.GetObjectId(false, sourceHandle, 0);
                AssertCrop(reopened, sourceId);
                if (testRepair)
                {
                    using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                    {
                        BlockReference block = (BlockReference)transaction.GetObject(sourceId, OpenMode.ForRead);
                        DBDictionary extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForWrite);
                        ObjectId anchorId = extension.GetAt("TH_CALLOUT_CROP_REFS_V1");
                        extension.Remove("TH_CALLOUT_CROP_REFS_V1");
                        transaction.GetObject(anchorId, OpenMode.ForWrite).Erase();
                        object[] arguments = { transaction, block, false };
                        Check((bool)RepairClip.Invoke(null, arguments) && (bool)arguments[2], "Legacy crop was not repaired.");
                        transaction.Commit();
                    }
                }
                using (Database clipboard = new Database(true, true))
                {
                    ObjectId clipboardId = Copy(reopened, sourceId, clipboard);
                    AssertCrop(clipboard, clipboardId);
                    Handle clipboardHandle = clipboardId.Handle;
                    clipboard.SaveAs(clipboardPath, DwgVersion.Current);
                    using (Database clipboardReopened = Open(clipboardPath))
                    {
                        clipboardId = clipboardReopened.GetObjectId(false, clipboardHandle, 0);
                        AssertCrop(clipboardReopened, clipboardId);
                        using (Database destination = new Database(true, true))
                        {
                            ObjectId destinationId = Copy(clipboardReopened, clipboardId, destination);
                            AssertCrop(destination, destinationId);
                            Handle destinationHandle = destinationId.Handle;
                            destination.SaveAs(destinationPath, DwgVersion.Current);
                            using (Database destinationReopened = Open(destinationPath))
                                AssertCrop(destinationReopened, destinationReopened.GetObjectId(false, destinationHandle, 0));
                        }
                    }
                }
            }
        }

        internal static ObjectId CreateClippedBlock(Database database, Matrix3d transform, bool applyCrop = true)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForWrite);
                var definition = new BlockTableRecord { Name = "CALLOUT_CROP_REGRESSION" };
                table.Add(definition);
                transaction.AddNewlyCreatedDBObject(definition, true);
                var shape = new Circle(new Point3d(50, 50, 0), Vector3d.ZAxis, 45);
                definition.AppendEntity(shape);
                transaction.AddNewlyCreatedDBObject(shape, true);
                var block = new BlockReference(Point3d.Origin, definition.ObjectId);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                space.AppendEntity(block);
                transaction.AddNewlyCreatedDBObject(block, true);
                block.TransformBy(transform);
                using (var boundary = new Polyline(4))
                {
                    boundary.AddVertexAt(0, new Point2d(20, 20), 0, 0, 0);
                    boundary.AddVertexAt(1, new Point2d(60, 20), 0, 0, 0);
                    boundary.AddVertexAt(2, new Point2d(60, 60), 0, 0, 0);
                    boundary.AddVertexAt(3, new Point2d(20, 60), 0, 0, 0);
                    boundary.Closed = true;
                    boundary.TransformBy(transform);
                    if (applyCrop)
                    {
                        ApplySideDatabaseClip(transaction, block, boundary);
                        ApplySideDatabaseClip(transaction, block, boundary);
                    }
                }
                transaction.Commit();
                return block.ObjectId;
            }
        }

        private static void RunSameDrawingCopyCase(string output)
        {
            string path = Path.Combine(output, "same-drawing-copy.dwg");
            Handle originalHandle;
            using (Database database = new Database(true, true))
            {
                ObjectId originalId = CreateClippedBlock(database, Matrix3d.Identity);
                originalHandle = originalId.Handle;
                AssertIndependentCopy(database, originalId);
                database.SaveAs(path, DwgVersion.Current);
            }
            using (Database reopened = Open(path))
            {
                ObjectId originalId = reopened.GetObjectId(false, originalHandle, 0);
                ObjectId copyId = AssertIndependentCopy(reopened, originalId);
                using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                {
                    transaction.GetObject(originalId, OpenMode.ForWrite).Erase();
                    transaction.Commit();
                }
                AssertCrop(reopened, copyId);
                using (Database destination = new Database(true, true))
                    AssertCrop(destination, Copy(reopened, copyId, destination));
            }
        }

        private static ObjectId AssertIndependentCopy(Database database, ObjectId originalId)
        {
            ObjectId copyId;
            using (IdMapping mapping = new IdMapping())
            {
                database.DeepCloneObjects(new ObjectIdCollection(new[] { originalId }), database.CurrentSpaceId, mapping, false);
                copyId = mapping.Lookup(originalId).Value;
            }
            AssertCrop(database, originalId);
            AssertCrop(database, copyId);
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var copy = (BlockReference)transaction.GetObject(copyId, OpenMode.ForWrite);
                copy.TransformBy(Matrix3d.Displacement(new Vector3d(300, 200, 0)));
                using (var boundary = new Polyline(4))
                {
                    boundary.AddVertexAt(0, new Point2d(320, 220), 0, 0, 0);
                    boundary.AddVertexAt(1, new Point2d(360, 220), 0, 0, 0);
                    boundary.AddVertexAt(2, new Point2d(360, 260), 0, 0, 0);
                    boundary.AddVertexAt(3, new Point2d(320, 260), 0, 0, 0);
                    boundary.Closed = true;
                    ApplySideDatabaseClip(transaction, copy, boundary);
                }
                transaction.Commit();
            }
            AssertCrop(database, originalId);
            AssertCrop(database, copyId);
            return copyId;
        }

        private static void RunReplacedFilterCase(string output)
        {
            string path = Path.Combine(output, "replaced-filter-source.dwg");
            Handle handle;
            using (Database database = new Database(true, true))
            {
                ObjectId blockId = CreateClippedBlock(database, Matrix3d.Identity);
                handle = blockId.Handle;
                database.SaveAs(path, DwgVersion.Current);
            }
            using (Database reopened = Open(path))
            {
                ObjectId blockId = reopened.GetObjectId(false, handle, 0);
                using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                {
                    var block = (BlockReference)transaction.GetObject(blockId, OpenMode.ForRead);
                    var extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
                    var filters = (DBDictionary)transaction.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForWrite);
                    var previous = (SpatialFilter)transaction.GetObject(filters.GetAt("SPATIAL"), OpenMode.ForWrite);
                    var replacement = new SpatialFilter { Definition = previous.Definition };
                    filters.Remove("SPATIAL");
                    previous.Erase();
                    filters.SetAt("SPATIAL", replacement);
                    transaction.AddNewlyCreatedDBObject(replacement, true);
                    transaction.Commit();
                }
                using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                {
                    var block = (BlockReference)transaction.GetObject(blockId, OpenMode.ForRead);
                    var extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
                    var filters = (DBDictionary)transaction.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForRead);
                    SynchronizeCrops.Invoke(null, new object[] { reopened, transaction,
                        new[] { filters.GetAt("SPATIAL") } });
                    transaction.Commit();
                }
                AssertCrop(reopened, blockId);
                using (Database destination = new Database(true, true))
                {
                    ObjectId copiedId = Copy(reopened, blockId, destination);
                    AssertCrop(destination, copiedId);
                    Handle copiedHandle = copiedId.Handle;
                    string copiedPath = Path.Combine(output, "replaced-filter-copy.dwg");
                    destination.SaveAs(copiedPath, DwgVersion.Current);
                    using (Database copiedReopened = Open(copiedPath))
                    using (Database secondDestination = new Database(true, true))
                        AssertCrop(secondDestination, Copy(copiedReopened,
                            copiedReopened.GetObjectId(false, copiedHandle, 0), secondDestination));
                }
            }
        }

        private static ObjectId Copy(Database source, ObjectId sourceId, Database destination)
        {
            using (IdMapping mapping = new IdMapping())
            {
                source.WblockCloneObjects(new ObjectIdCollection(new[] { sourceId }), destination.CurrentSpaceId,
                    mapping, DuplicateRecordCloning.Ignore, false);
                return mapping.Lookup(sourceId).Value;
            }
        }

        internal static ObjectId CreateBoundary(Database database, double offset = 0)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var boundary = new Polyline(4);
                boundary.AddVertexAt(0, new Point2d(20 + offset, 20 + offset), 0, 0, 0);
                boundary.AddVertexAt(1, new Point2d(60 + offset, 20 + offset), 0, 0, 0);
                boundary.AddVertexAt(2, new Point2d(60 + offset, 60 + offset), 0, 0, 0);
                boundary.AddVertexAt(3, new Point2d(20 + offset, 60 + offset), 0, 0, 0);
                boundary.Closed = true;
                var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                space.AppendEntity(boundary);
                transaction.AddNewlyCreatedDBObject(boundary, true);
                transaction.Commit();
                return boundary.ObjectId;
            }
        }

        private static void ApplySideDatabaseClip(Transaction transaction, BlockReference block, Polyline boundary)
        {
            if (block.Database == Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument?.Database)
                throw new InvalidOperationException("The side-database fixture must not create an editor boundary.");
            if (block.ExtensionDictionary.IsNull) block.CreateExtensionDictionary();
            var extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForWrite);
            DBDictionary filters;
            if (extension.Contains("ACAD_FILTER"))
                filters = (DBDictionary)transaction.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForWrite);
            else
            {
                filters = new DBDictionary();
                extension.SetAt("ACAD_FILTER", filters);
                transaction.AddNewlyCreatedDBObject(filters, true);
            }
            if (filters.Contains("SPATIAL"))
            {
                ObjectId oldId = filters.GetAt("SPATIAL");
                filters.Remove("SPATIAL");
                transaction.GetObject(oldId, OpenMode.ForWrite).Erase();
            }
            var points = new Point2dCollection();
            Matrix3d worldToBlock = block.BlockTransform.Inverse();
            double elevation = 0;
            for (int i = 0; i < boundary.NumberOfVertices; i++)
            {
                Point3d point = boundary.GetPoint3dAt(i).TransformBy(worldToBlock);
                points.Add(new Point2d(point.X, point.Y));
                elevation = point.Z;
            }
            var filter = new SpatialFilter { Definition = new SpatialFilterDefinition(points, Vector3d.ZAxis, elevation, 1.0e300, 1.0e300, true) };
            filters.SetAt("SPATIAL", filter);
            transaction.AddNewlyCreatedDBObject(filter, true);
            object[] arguments = { transaction, block, false };
            Check((bool)RepairClip.Invoke(null, arguments), "Could not register side-database crop references.");
        }

        private static Database Open(string path)
        {
            Database database = new Database(false, true);
            try
            {
                database.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                database.CloseInput(true);
                return database;
            }
            catch (System.Exception)
            {
                database.Dispose();
                throw;
            }
        }

        internal static void AssertCrop(Database database, ObjectId blockId, double offset = 0)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockReference block = (BlockReference)transaction.GetObject(blockId, OpenMode.ForRead);
                Check(!block.ExtensionDictionary.IsNull, "Missing extension dictionary.");
                DBDictionary extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
                Check(extension.Contains("ACAD_FILTER"), "ACAD_FILTER was lost.");
                ObjectId dictionaryId = extension.GetAt("ACAD_FILTER");
                DBDictionary filters = (DBDictionary)transaction.GetObject(dictionaryId, OpenMode.ForRead);
                Check(filters.Contains("SPATIAL"), "SPATIAL was lost.");
                ObjectId filterId = filters.GetAt("SPATIAL");
                SpatialFilter filter = (SpatialFilter)transaction.GetObject(filterId, OpenMode.ForRead);
                Check(extension.OwnerId == blockId && filters.OwnerId == extension.ObjectId && filter.OwnerId == dictionaryId,
                    "Copied crop is owned by a different block.");
                Check(filter.Definition.Enabled && (filter.Definition.GetPoints().Count == 4 || filter.Definition.GetPoints().Count == 2),
                    "Crop was disabled or lost its polygon.");
                Check(Math.Abs(filter.Definition.FrontClip) > 1.0e299 && Math.Abs(filter.Definition.BackClip) > 1.0e299,
                    "A 2D callout unexpectedly clips geometry by Z depth.");
                Check(!filter.Inverted, "A newly extracted detail retained inverted clipping.");
                foreach (Point2d point in filter.Definition.GetPoints())
                {
                    Point3d blockPoint = new Point3d(point.X, point.Y, 0)
                        .TransformBy(filter.ClipSpaceToWorldCoordinateSystemTransform)
                        .TransformBy(filter.OriginalInverseBlockTransform);
                    Check((Near(blockPoint.X, 20 + offset) || Near(blockPoint.X, 60 + offset)) &&
                        (Near(blockPoint.Y, 20 + offset) || Near(blockPoint.Y, 60 + offset)),
                        "Crop coordinates changed in block space.");
                }
                Check(extension.Contains("TH_CALLOUT_CROP_REFS_V1"), "Persistent crop references were lost.");
                Xrecord record = (Xrecord)transaction.GetObject(extension.GetAt("TH_CALLOUT_CROP_REFS_V1"), OpenMode.ForRead);
                using (ResultBuffer buffer = record.Data)
                {
                    TypedValue[] values = buffer.AsArray();
                    Check(record.XlateReferences && values.Length == 3 &&
                        values[1].TypeCode == (int)DxfCode.HardPointerId && Equals(values[1].Value, dictionaryId) &&
                        values[2].TypeCode == (int)DxfCode.HardPointerId && Equals(values[2].Value, filterId),
                        "Hard pointers did not translate to the destination database.");
                }
            }
        }

        private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;

        private static void AssertDisabledDepthPlanes(Database database, string path)
        {
            database.DxfOut(path, 16, DwgVersion.Current);
            string[] lines = File.ReadAllLines(path);
            bool inFilter = false;
            bool frontDisabled = false;
            bool backDisabled = false;
            for (int i = 0; i + 1 < lines.Length; i += 2)
            {
                string code = lines[i].Trim();
                string value = lines[i + 1].Trim();
                if (code == "0")
                {
                    if (inFilter) break;
                    inFilter = value == "SPATIAL_FILTER";
                }
                if (!inFilter) continue;
                if (code == "72") frontDisabled = value == "0";
                if (code == "73") backDisabled = value == "0";
            }
            Check(frontDisabled && backDisabled, "Native XClip still has a depth clipping plane enabled.");
        }
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace Callout.PortabilityTests
{
    // Deliberately has no reference to Callout.dll or Callout.NativeTests.dll.
    public class NoPluginTests
    {
        [CommandMethod("CTNOPLUGINTEST", CommandFlags.Modal)]
        public void Run()
        {
            string output = Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT");
            if (string.IsNullOrEmpty(output)) return;
            try
            {
                AssertNoPlugin();
                AssertDrawing(Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument.Database);
                var timer = Stopwatch.StartNew();
                string saved = Path.Combine(output, "portable-no-plugin-saved.dwg");
                using (Database database = Open(Path.Combine(output, "portable-callout.dwg")))
                {
                    AssertDrawing(database);
                    using (Transaction transaction = database.TransactionManager.StartTransaction())
                    {
                        BlockTableRecord space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForRead);
                        foreach (ObjectId id in space)
                        {
                            Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForWrite);
                            // Exercise ordinary edits without any Callout code.
                            entity.TransformBy(Matrix3d.Displacement(new Vector3d(100, 200, 0)));
                            entity.TransformBy(Matrix3d.Displacement(new Vector3d(-100, -200, 0)));
                            if (entity is Dimension dimension) dimension.RecomputeDimensionBlock(true);
                        }
                        transaction.Commit();
                    }
                    database.SaveAs(saved, DwgVersion.Current);
                }
                using (Database reopened = Open(saved))
                {
                    AssertDrawing(reopened);
                    using (Database destination = new Database(true, true))
                    using (IdMapping mapping = new IdMapping())
                    {
                        var ids = new ObjectIdCollection();
                        using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                        {
                            BlockTableRecord space = (BlockTableRecord)transaction.GetObject(reopened.CurrentSpaceId, OpenMode.ForRead);
                            foreach (ObjectId id in space) ids.Add(id);
                        }
                        reopened.WblockCloneObjects(ids, destination.CurrentSpaceId, mapping, DuplicateRecordCloning.Ignore, false);
                        AssertDrawing(destination);
                        string copied = Path.Combine(output, "portable-no-plugin-copy.dwg");
                        destination.SaveAs(copied, DwgVersion.Current);
                        using (Database copy = Open(copied)) AssertDrawing(copy);
                    }
                }
                AssertNoPlugin();
                File.WriteAllText(Path.Combine(output, "no-plugin-result.txt"),
                    "PASS: Callout.dll absent; native geometry, XClip, attributes, dimension, manual edit, save/reopen and WBLOCK; " +
                    timer.ElapsedMilliseconds + " ms.");
            }
            catch (System.Exception ex)
            {
                File.WriteAllText(Path.Combine(output, "no-plugin-result.txt"), "FAIL: " + ex);
            }
        }

        private static void AssertNoPlugin()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                Check(assembly.GetName().Name != "Callout" && assembly.GetName().Name != "Callout.NativeTests",
                    "A production Callout assembly was loaded in the no-plugin process.");
        }

        private static void AssertDrawing(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                int clips = 0, attributes = 0, dimensions = 0, polylines = 0, titles = 0;
                BlockTable table = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId spaceId in table)
                {
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForRead);
                    Check(!space.IsFromExternalReference, "Fixture unexpectedly depends on an external reference.");
                    foreach (ObjectId id in space)
                    {
                        Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForRead);
                        Check(!(entity is ProxyEntity), "A Callout entity requires a missing object enabler.");
                        if (!space.IsLayout) continue;
                        if (entity is Polyline leader) AssertLeader(transaction, leader);
                        if (entity is Polyline) polylines++;
                        if (entity is DBText title && title.TextString == "CHI TIET 1") titles++;
                        if (entity is Dimension dimension)
                        {
                            Check(Math.Abs(dimension.Measurement - 40) < 1e-6, "Dimension measurement changed.");
                            Check(!dimension.DimBlockId.IsNull, "Dimension has no native display block.");
                            dimensions++;
                        }
                        if (!(entity is BlockReference block)) continue;
                        foreach (ObjectId attributeId in block.AttributeCollection)
                        {
                            var attribute = (AttributeReference)transaction.GetObject(attributeId, OpenMode.ForRead);
                            Check(!attribute.HasFields, "Bubble attribute requires a field evaluator.");
                            Check(attribute.TextString == (attribute.Tag == "VIEWNUMBER" ? "1" : "A-01"), "Bubble text changed.");
                            attributes++;
                        }
                        if (block.ExtensionDictionary.IsNull) continue;
                        DBDictionary extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
                        if (!extension.Contains("ACAD_FILTER")) continue;
                        DBDictionary filters = (DBDictionary)transaction.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForRead);
                        Check(filters.Contains("SPATIAL"), "Native XClip was lost.");
                        SpatialFilter filter = (SpatialFilter)transaction.GetObject(filters.GetAt("SPATIAL"), OpenMode.ForRead);
                        Check(filter.Definition.Enabled && filter.Definition.GetPoints().Count == 4, "Native XClip is disabled or malformed.");
                        foreach (Point2d point in filter.Definition.GetPoints())
                            Check((Near(point.X, 20) || Near(point.X, 60)) && (Near(point.Y, 20) || Near(point.Y, 60)), "Native XClip coordinates changed.");
                        clips++;
                    }
                }
                Check(clips == 1 && attributes == 4 && dimensions == 1 && polylines == 4 && titles == 1,
                    "Callout content was lost or duplicated in " + database.Filename + ": clips=" + clips +
                    ", attributes=" + attributes + ", dimensions=" + dimensions + ", polylines=" + polylines + ", titles=" + titles);
            }
        }

        private static void AssertLeader(Transaction transaction, Polyline leader)
        {
            if (leader.ExtensionDictionary.IsNull) return;
            DBDictionary dictionary = (DBDictionary)transaction.GetObject(leader.ExtensionDictionary, OpenMode.ForRead);
            if (!dictionary.Contains("TH_CALLOUT_LEADER_V1")) return;
            Xrecord record = (Xrecord)transaction.GetObject(dictionary.GetAt("TH_CALLOUT_LEADER_V1"), OpenMode.ForRead);
            using (ResultBuffer buffer = record.Data)
            {
                TypedValue[] values = buffer.AsArray();
                for (int i = 0; i < 2; i++)
                {
                    Check(values[i + 1].TypeCode == (int)DxfCode.SoftPointerId, "Marker reference is not portable.");
                    ObjectId markerId = (ObjectId)values[i + 1].Value;
                    Check(!markerId.IsNull && markerId.IsValid && !markerId.IsErased, "A marker reference was lost.");
                    Polyline marker = (Polyline)transaction.GetObject(markerId, OpenMode.ForRead);
                    Check(marker.OwnerId == leader.OwnerId && marker.NumberOfVertices == 2 && marker.Closed,
                        "Marker has the wrong owner or geometry.");
                    Point3d center = marker.GetPoint3dAt(0) + (marker.GetPoint3dAt(1) - marker.GetPoint3dAt(0)) * 0.5;
                    Check(center.DistanceTo(leader.GetPoint3dAt(i == 0 ? 0 : leader.NumberOfVertices - 1)) < 1e-6,
                        "Marker moved away from its leader endpoint.");
                    DBDictionary markerDictionary = (DBDictionary)transaction.GetObject(marker.ExtensionDictionary, OpenMode.ForRead);
                    Xrecord owner = (Xrecord)transaction.GetObject(markerDictionary.GetAt("TH_CALLOUT_LEADER_OWNER_V1"), OpenMode.ForRead);
                    using (ResultBuffer ownerData = owner.Data)
                        Check(Equals(ownerData.AsArray()[1].Value, leader.ObjectId), "Marker back reference was not translated.");
                }
            }
        }

        private static Database Open(string path)
        {
            var database = new Database(false, true);
            try
            {
                database.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                database.CloseInput(true);
                return database;
            }
            catch { database.Dispose(); throw; }
        }

        private static bool Near(double first, double second) => Math.Abs(first - second) < 1e-6;
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

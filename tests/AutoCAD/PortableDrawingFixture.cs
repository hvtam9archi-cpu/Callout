using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Callout.Logic;
using Callout.Services;

namespace Callout.NativeTests
{
    internal static class PortableDrawingFixture
    {
        public static void Create(string output)
        {
            using (var database = new Database(true, true))
            {
                Database previous = HostApplicationServices.WorkingDatabase;
                try
                {
                    HostApplicationServices.WorkingDatabase = database;
                    Create(database, output);
                }
                finally { HostApplicationServices.WorkingDatabase = previous; }
            }
        }

        private static void Create(Database database, string output)
        {
            ObjectId detailId = CropRoundTripTests.CreateClippedBlock(database, Matrix3d.Identity);
            LeaderLinkTests.Create(database);
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                ObjectId definitionId = CalloutHelpers.EnsureDetailCalloutBlock(database, transaction);
                BlockReference sourceBubble = AddBubble(transaction, space, definitionId, new Point3d(-20, 0, 0));
                BlockReference titleBubble = AddBubble(transaction, space, definitionId, new Point3d(80, 0, 0));
                typeof(CalloutCoreLogic).Assembly.GetType("Callout.Logic.CalloutMappingRepository", true)
                    .GetMethod("Save", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { transaction, titleBubble, detailId, sourceBubble.ObjectId });
                var boundary = new Polyline(4);
                boundary.AddVertexAt(0, new Point2d(20, 20), 0, 0, 0);
                boundary.AddVertexAt(1, new Point2d(60, 20), 0, 0, 0);
                boundary.AddVertexAt(2, new Point2d(60, 60), 0, 0, 0);
                boundary.AddVertexAt(3, new Point2d(20, 60), 0, 0, 0);
                boundary.Closed = true;
                space.AppendEntity(boundary);
                transaction.AddNewlyCreatedDBObject(boundary, true);
                var dimension = new RotatedDimension(0, new Point3d(20, 20, 0), new Point3d(60, 20, 0),
                    new Point3d(40, 10, 0), "", database.Dimstyle);
                space.AppendEntity(dimension);
                transaction.AddNewlyCreatedDBObject(dimension, true);
                dimension.RecomputeDimensionBlock(true);
                var title = new DBText { TextString = "CHI TIET 1", Position = new Point3d(20, -10, 0), Height = 2.5 };
                space.AppendEntity(title);
                transaction.AddNewlyCreatedDBObject(title, true);
                transaction.Commit();
            }
            database.SaveAs(Path.Combine(output, "portable-callout.dwg"), DwgVersion.Current);
        }

        private static BlockReference AddBubble(Transaction transaction, BlockTableRecord space, ObjectId definitionId, Point3d position)
        {
            var bubble = new BlockReference(position, definitionId);
            space.AppendEntity(bubble);
            transaction.AddNewlyCreatedDBObject(bubble, true);
            CalloutHelpers.ApplyDictionaryAttributes(transaction, bubble, new Dictionary<string, string>
            {
                { "VIEWNUMBER", "1" }, { "SHEETNUMBER", "A-01" }
            });
            return bubble;
        }
    }
}

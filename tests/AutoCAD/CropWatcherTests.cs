using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.Services;
using Callout.Logic;

namespace Callout.NativeTests
{
    public class CropWatcherTests
    {
        private static ObjectId _blockId;
        private static ObjectId _boundaryId;
        private static bool _failed;
        private static ObjectId[] _extractedIds;
        private static ObjectId[] _beforeExtractIds;
        private static ObjectId _extractedBlockId;
        private static ObjectId _previousDetail, _secondBoundary;
        private static double _cropOffset;
        private static readonly MethodInfo ApplyEditorClip = typeof(CalloutCoreLogic).GetMethod("ApplyXClip", BindingFlags.NonPublic | BindingFlags.Static);

        [CommandMethod("CTCROPSETUP")]
        public void Setup() => Guard(() =>
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            _blockId = CropRoundTripTests.CreateClippedBlock(document.Database, Matrix3d.Identity, false);
            _boundaryId = CropRoundTripTests.CreateBoundary(document.Database);
            ApplyEditorClip.Invoke(null, new object[] { document, _blockId, _boundaryId });
            CalloutWatcher.Initialize();
        });

        [CommandMethod("CTCROPREPLACE")]
        public void Replace() => Guard(() =>
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            document.Editor.Command("_.XCLIP", _blockId, "", "_Delete");
            document.Editor.Command("_.XCLIP", _blockId, "", "_New", "_Rectangular",
                new Point3d(20, 20, 0), new Point3d(60, 60, 0));
        });

        [CommandMethod("CTCROPREAPPLY")]
        public void Reapply() => Guard(() =>
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            ApplyEditorClip.Invoke(null, new object[] { document, _blockId, _boundaryId });
        });

        [CommandMethod("CTCROPDEPTH")]
        public void SetDepth() => Guard(() =>
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            document.Editor.Command("_.XCLIP", _blockId, "", "_Clipdepth", "_Distance", 10.0, -10.0);
            using (Transaction transaction = document.Database.TransactionManager.StartTransaction())
            {
                GetFilter(transaction, _blockId, OpenMode.ForWrite).Inverted = true;
                transaction.Commit();
            }
        });

        [CommandMethod("CTCROPCHECKINVERTED", CommandFlags.NoUndoMarker)]
        public void CheckInverted() => Guard(() =>
        {
            using (Transaction transaction = Application.DocumentManager.MdiActiveDocument.Database.TransactionManager.StartTransaction())
                if (!GetFilter(transaction, _blockId, OpenMode.ForRead).Inverted)
                    throw new InvalidOperationException("Watcher changed deliberate inverted clipping.");
        });

        [LispFunction("CTTESTSOURCE")]
        public ResultBuffer SourceForScript(ResultBuffer arguments) => ScriptEntity(_blockId);

        [LispFunction("CTTESTBOUNDARY")]
        public ResultBuffer BoundaryForScript(ResultBuffer arguments) => ScriptEntity(_boundaryId);

        [LispFunction("CTTESTSECONDBOUNDARY")]
        public ResultBuffer SecondBoundaryForScript(ResultBuffer arguments) => ScriptEntity(_secondBoundary);

        [CommandMethod("CTCROPREPEATSETUP")]
        public void SetupRepeatedExtraction() => Guard(() =>
        {
            _previousDetail = _extractedBlockId;
            _cropOffset = 10.0;
            _secondBoundary = CropRoundTripTests.CreateBoundary(Application.DocumentManager.MdiActiveDocument.Database, _cropOffset);
        });

        private static ResultBuffer ScriptEntity(ObjectId id)
        {
            ResultBuffer result = null;
            Guard(() => result = new ResultBuffer(new TypedValue((int)LispDataType.ObjectId, id)));
            return result;
        }

        [CommandMethod("CTCROPBEFOREEXTRACT", CommandFlags.NoUndoMarker)]
        public void BeforeExtract() => Guard(() => _beforeExtractIds = GetEntityIds(Application.DocumentManager.MdiActiveDocument.Database));

        [CommandMethod("CTCROPCAPTUREEXTRACT", CommandFlags.NoUndoMarker)]
        public void CaptureExtract() => Guard(() =>
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            _extractedIds = GetEntityIds(document.Database).Except(_beforeExtractIds).ToArray();
            if (_extractedIds.Length <= 2) throw new InvalidOperationException("The command did not create a complete detail.");
            using (Transaction transaction = document.Database.TransactionManager.StartTransaction())
            {
                var source = (BlockReference)transaction.GetObject(_blockId, OpenMode.ForRead);
                _extractedBlockId = _extractedIds.Single(id => transaction.GetObject(id, OpenMode.ForRead) is BlockReference block &&
                    block.BlockTableRecord == source.BlockTableRecord);
            }
            CropRoundTripTests.AssertCrop(document.Database, _extractedBlockId, _cropOffset);
        });

        private static ObjectId[] GetEntityIds(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForRead);
                var ids = new List<ObjectId>();
                foreach (ObjectId id in space) if (!id.IsErased) ids.Add(id);
                return ids.ToArray();
            }
        }

        [CommandMethod("CTCROPCHECKEXTRACTUNDO", CommandFlags.NoUndoMarker)]
        public void CheckExtractUndo() => Guard(() =>
        {
            if (_extractedIds == null || _extractedIds.Any(id => !id.IsErased) || _blockId.IsErased || _boundaryId.IsErased)
                throw new InvalidOperationException("One Undo did not remove the complete extracted detail while retaining its source.");
        });

        [CommandMethod("CTCROPCHECKEXTRACT", CommandFlags.NoUndoMarker)]
        public void CheckExtract() => Guard(() =>
        {
            if (_extractedIds == null || _extractedIds.Any(id => id.IsErased))
                throw new InvalidOperationException("Redo did not restore the complete extracted detail.");
            Database database = Application.DocumentManager.MdiActiveDocument.Database;
            CropRoundTripTests.AssertCrop(database, _extractedBlockId, _cropOffset);
            CropRoundTripTests.AssertCrop(database, _blockId);
            if (!_previousDetail.IsNull) CropRoundTripTests.AssertCrop(database, _previousDetail);
            using (Database destination = new Database(true, true))
            using (IdMapping mapping = new IdMapping())
            {
                database.WblockCloneObjects(new ObjectIdCollection(_extractedIds), destination.CurrentSpaceId,
                    mapping, DuplicateRecordCloning.Ignore, false);
                CropRoundTripTests.AssertCrop(destination, mapping.Lookup(_extractedBlockId).Value, _cropOffset);
            }
        });

        private static SpatialFilter GetFilter(Transaction transaction, ObjectId blockId, OpenMode mode)
        {
            var block = (BlockReference)transaction.GetObject(blockId, OpenMode.ForRead);
            var extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
            var filters = (DBDictionary)transaction.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForRead);
            return (SpatialFilter)transaction.GetObject(filters.GetAt("SPATIAL"), mode);
        }

        [CommandMethod("CTCROPCHECK", CommandFlags.NoUndoMarker)]
        public void Check() => Guard(() => CropRoundTripTests.AssertCrop(
            Application.DocumentManager.MdiActiveDocument.Database, _blockId));

        [CommandMethod("CTCROPDELETE")]
        public void Delete() => Guard(() => Application.DocumentManager.MdiActiveDocument.Editor.Command(
            "_.XCLIP", _blockId, "", "_Delete"));

        [CommandMethod("CTCROPCHECKDELETED", CommandFlags.NoUndoMarker)]
        public void CheckDeleted() => Guard(() =>
        {
            Database database = Application.DocumentManager.MdiActiveDocument.Database;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)transaction.GetObject(_blockId, OpenMode.ForRead);
                if (block.ExtensionDictionary.IsNull) return;
                var extension = (DBDictionary)transaction.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
                if (!extension.Contains("ACAD_FILTER")) return;
                var filters = (DBDictionary)transaction.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForRead);
                if (!filters.Contains("SPATIAL")) return;
                var filter = (SpatialFilter)transaction.GetObject(filters.GetAt("SPATIAL"), OpenMode.ForRead);
                if (filter.Definition.Enabled && filter.Definition.GetPoints().Count >= 2)
                    throw new InvalidOperationException("Watcher recreated a deliberately deleted XClip.");
            }
        });

        [CommandMethod("CTCROPFINISH", CommandFlags.NoUndoMarker)]
        public void Finish() => Guard(() =>
        {
            if (!_failed) File.WriteAllText(ResultPath,
                "PASS: native polygon XCLIP; depth/inversion, explicit delete, CT and repeated CT1 with different source boundaries, one-step Undo/Redo and WBLOCK.");
            _blockId = ObjectId.Null;
            _boundaryId = ObjectId.Null;
        });

        private static string ResultPath => Path.Combine(Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT"), "crop-watcher.txt");

        private static void Guard(Action action)
        {
            try { action(); }
            catch (System.Exception ex)
            {
                _failed = true;
                File.AppendAllText(ResultPath, "FAIL: " + ex + Environment.NewLine);
            }
        }
    }
}

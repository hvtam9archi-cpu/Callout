using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.Logic;
using Callout.Services;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Callout.NativeTests
{
    public class PositionalWatcherTests
    {
        private const int OrdinaryCount = 25000;
        private const string FrameName = "CT_POSITIONAL_TEST_FRAME";
        private const string FrameSheetTag = "FRAME_SHEET";
        private const string FrameScaleTag = "FRAME_SCALE";
        private const string InitialSheet = "B-01";
        private const string EditedSheet = "B-02";
        private const string UnnotifiedSheet = "UNNOTIFIED-TEST";
        private static readonly MethodInfo SaveMapping = typeof(CalloutCoreLogic).Assembly
            .GetType("Callout.Logic.CalloutMappingRepository", true).GetMethod("Save");
        private static readonly MethodInfo AttachBubbleLeader = typeof(CalloutCoreLogic).Assembly
            .GetType("Callout.Logic.CalloutBubbleLeaderLinks", true).GetMethod("Attach");
        private static readonly FieldInfo Updating = typeof(CalloutWatcher)
            .GetField("_isUpdating", BindingFlags.Static | BindingFlags.NonPublic);
        private static ObjectId _targetFrame, _sourceFrame, _sourceBubble, _sourceLeader, _titleBubble, _ordinaryBlock;
        private static Stopwatch _unrelatedTimer;
        private static double _unrelatedMilliseconds;
        private static string _previousTitle, _previousSheetTag, _previousScaleTag;
        private static bool _failed;

        [CommandMethod("CTPOSSETUP")]
        public void Setup() => Guard(() =>
        {
            _previousTitle = CalloutConfig.TitleBlockName;
            _previousSheetTag = CalloutConfig.SheetNumberTag;
            _previousScaleTag = CalloutConfig.ScaleTag;
            Document document = Application.DocumentManager.MdiActiveDocument;
            Database database = document.Database;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                ObjectId bubbleDefinition = CalloutHelpers.EnsureDetailCalloutBlock(database, transaction);
                var table = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForWrite);
                var frame = CreateDefinition(transaction, table, FrameName);
                using (var outline = Outline(160, 90)) Append(transaction, frame, outline);
                AddAttributeDefinition(transaction, frame, FrameSheetTag, 5);
                AddAttributeDefinition(transaction, frame, FrameScaleTag, 10);

                var ordinary = CreateDefinition(transaction, table, "CT_POSITIONAL_TEST_ORDINARY");
                using (var line = new Line(Point3d.Origin, new Point3d(1, 1, 0))) Append(transaction, ordinary, line);
                AddAttributeDefinition(transaction, ordinary, FrameSheetTag, 0);
                var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                var sourceFrame = CreateReference(transaction, space, frame.ObjectId, new Point3d(1000, 1000, 0));
                SetFrameAttributes(transaction, sourceFrame, "A-01", "1:10");
                _sourceFrame = sourceFrame.ObjectId;
                var targetFrame = CreateReference(transaction, space, frame.ObjectId, new Point3d(1200, 1000, 0));
                SetFrameAttributes(transaction, targetFrame, InitialSheet, "1:50");
                _targetFrame = targetFrame.ObjectId;
                var source = CreateReference(transaction, space, ordinary.ObjectId, new Point3d(1040, 1030, 0));
                var sourceBubble = CreateReference(transaction, space, bubbleDefinition, new Point3d(1040, 1040, 0));
                var titleBubble = CreateReference(transaction, space, bubbleDefinition, new Point3d(1240, 1040, 0));
                var bubbleAttributes = new Dictionary<string, string> { { "VIEWNUMBER", "W" }, { "SHEETNUMBER", "" } };
                CalloutHelpers.ApplyDictionaryAttributes(transaction, sourceBubble, bubbleAttributes);
                CalloutHelpers.ApplyDictionaryAttributes(transaction, titleBubble, bubbleAttributes);
                _sourceBubble = sourceBubble.ObjectId;
                _titleBubble = titleBubble.ObjectId;
                SaveMapping.Invoke(null, new object[] { transaction, titleBubble, source.ObjectId, sourceBubble.ObjectId });
                using (var leader = new Polyline(2))
                using (var dot = (Polyline)CalloutHelpers.CreateLeaderDot(new Point3d(940, 1040, 0), 2, database))
                {
                    leader.AddVertexAt(0, new Point2d(940, 1040), 0, 0, 0);
                    leader.AddVertexAt(1, new Point2d(1034, 1040), 0, 0, 0);
                    Append(transaction, space, leader);
                    Append(transaction, space, dot);
                    _sourceLeader = leader.ObjectId;
                    AttachBubbleLeader.Invoke(null, new object[] { transaction, sourceBubble, leader, dot });
                }

                var ordinaryBlock = CreateReference(transaction, space, ordinary.ObjectId, new Point3d(2000, 2000, 0));
                CalloutHelpers.ApplyDictionaryAttributes(transaction, ordinaryBlock,
                    new Dictionary<string, string> { { FrameSheetTag, "ordinary" } });
                _ordinaryBlock = ordinaryBlock.ObjectId;
                for (int i = 0; i < OrdinaryCount; i++)
                {
                    using (var reference = new BlockReference(new Point3d(2000 + i * 2, 2010, 0), ordinary.ObjectId))
                        Append(transaction, space, reference);
                    using (var polyline = Outline(1, 1))
                    {
                        polyline.TransformBy(Matrix3d.Displacement(new Vector3d(2000 + i * 2, 2020, 0)));
                        Append(transaction, space, polyline);
                    }
                }
                transaction.Commit();
            }
            CalloutConfig.TitleBlockName = FrameName;
            CalloutConfig.SheetNumberTag = FrameSheetTag;
            CalloutConfig.ScaleTag = FrameScaleTag;
            CalloutWatcher.Initialize();
            CalloutWatcher.TriggerManualUpdate();
            document.CommandEnded += RecordUnrelatedTiming;
        });

        [CommandMethod("CTPOSCHECKINITIAL", CommandFlags.NoUndoMarker)]
        public void CheckInitial() => Guard(() => AssertBubbles(ActiveDatabase, _sourceBubble, _titleBubble, _sourceLeader, InitialSheet, 10, 50));

        [CommandMethod("CTPOSFRAMEEDIT")]
        public void EditFrame() => Guard(() =>
        {
            using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
            {
                var frame = (BlockReference)transaction.GetObject(_targetFrame, OpenMode.ForRead);
                SetText(transaction, frame, FrameSheetTag, EditedSheet);
                SetText(transaction, frame, FrameScaleTag, "1:25");
                var sourceFrame = (BlockReference)transaction.GetObject(_sourceFrame, OpenMode.ForRead);
                SetText(transaction, sourceFrame, FrameScaleTag, "1:8");
                transaction.Commit();
            }
        });

        [CommandMethod("CTPOSCHECKEDIT", CommandFlags.NoUndoMarker)]
        public void CheckEdit() => Guard(() => AssertBubbles(ActiveDatabase, _sourceBubble, _titleBubble, _sourceLeader, EditedSheet, 8, 25));

        [CommandMethod("CTPOSCHECKSAVED", CommandFlags.NoUndoMarker)]
        public void CheckSaved() => Guard(() =>
        {
            Database database = ActiveDatabase;
            using (var saved = new Database(false, true))
            {
                saved.ReadDwgFile(database.Filename, FileOpenMode.OpenForReadAndAllShare, true, "");
                saved.CloseInput(true);
                ObjectId source = saved.GetObjectId(false, _sourceBubble.Handle, 0);
                ObjectId title = saved.GetObjectId(false, _titleBubble.Handle, 0);
                ObjectId leader = saved.GetObjectId(false, _sourceLeader.Handle, 0);
                AssertBubbles(saved, source, title, leader, EditedSheet, 8, 25);
            }
        });

        [CommandMethod("CTPOSUNRELATED")]
        public void EditOrdinaryReference() => Guard(() =>
        {
            // Plant a stale value without queuing its bubble. A watcher that re-scans
            // every CT1 mapping on an ordinary edit will overwrite this test sentinel.
            Updating.SetValue(null, true);
            try
            {
                using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
                {
                    var title = (BlockReference)transaction.GetObject(_titleBubble, OpenMode.ForRead);
                    SetText(transaction, title, "SHEETNUMBER", UnnotifiedSheet);
                    transaction.Commit();
                }
            }
            finally { Updating.SetValue(null, false); }

            _unrelatedTimer = Stopwatch.StartNew();
            using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
            {
                var ordinary = (BlockReference)transaction.GetObject(_ordinaryBlock, OpenMode.ForWrite);
                ordinary.Position += new Vector3d(3, 0, 0);
                SetText(transaction, ordinary, FrameSheetTag, "ordinary edit");
                transaction.Commit();
            }
        });

        private static void RecordUnrelatedTiming(object sender, CommandEventArgs args)
        {
            if (_unrelatedTimer == null || !string.Equals(args.GlobalCommandName, "CTPOSUNRELATED", StringComparison.OrdinalIgnoreCase)) return;
            _unrelatedTimer.Stop();
            _unrelatedMilliseconds = _unrelatedTimer.Elapsed.TotalMilliseconds;
        }

        [CommandMethod("CTPOSFINISH", CommandFlags.NoUndoMarker)]
        public void Finish()
        {
            Guard(() =>
            {
                using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
                {
                    var title = (BlockReference)transaction.GetObject(_titleBubble, OpenMode.ForRead);
                    Check(CalloutHelpers.GetAttributeValue(transaction, title, "SHEETNUMBER") == UnnotifiedSheet,
                        "An ordinary edit refreshed an unrelated CT1 bubble.");
                }
                Check(_unrelatedTimer != null && !_unrelatedTimer.IsRunning, "The unrelated edit did not complete its native command callback.");
            });
            Document document = Application.DocumentManager.MdiActiveDocument;
            document.CommandEnded -= RecordUnrelatedTiming;
            CalloutWatcher.Terminate();
            CalloutConfig.TitleBlockName = _previousTitle;
            CalloutConfig.SheetNumberTag = _previousSheetTag;
            CalloutConfig.ScaleTag = _previousScaleTag;
            if (!_failed)
                File.WriteAllText(ResultPath, "PASS: CT2 frame updates both CT1 sheets and scales; Undo/Redo; " +
                    "ordinary block and same-tag attribute edit leaves unrelated bubble untouched with 25,000 ordinary blocks and " +
                    "25,000 ordinary polylines (command + callback " + _unrelatedMilliseconds.ToString("0.000", CultureInfo.InvariantCulture) + " ms).");
        }

        private static Database ActiveDatabase => Application.DocumentManager.MdiActiveDocument.Database;
        private static string ResultPath => Path.Combine(Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT"), "positional-watcher.txt");

        private static void AssertBubbles(Database database, ObjectId sourceId, ObjectId titleId, ObjectId leaderId,
            string sheet, double sourceScale, double targetScale)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var source = (BlockReference)transaction.GetObject(sourceId, OpenMode.ForRead);
                var title = (BlockReference)transaction.GetObject(titleId, OpenMode.ForRead);
                Check(CalloutHelpers.GetAttributeValue(transaction, source, "SHEETNUMBER") == sheet &&
                    CalloutHelpers.GetAttributeValue(transaction, title, "SHEETNUMBER") == sheet, "Both bubbles must use the target sheet " + sheet + ".");
                Check(Math.Abs(source.ScaleFactors.X - sourceScale) < 1e-6 && Math.Abs(title.ScaleFactors.X - targetScale) < 1e-6,
                    "Source and title bubble scale must follow their own frame.");
                var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForRead);
                Check(leader.EndPoint.DistanceTo(new Point3d(source.Position.X - 6 * sourceScale, source.Position.Y, 0)) < 1e-6,
                    "CT2 updated the bubble scale without fitting the source leader to its rim.");
            }
        }

        private static BlockTableRecord CreateDefinition(Transaction transaction, BlockTable table, string name)
        {
            var definition = new BlockTableRecord { Name = name };
            table.Add(definition);
            transaction.AddNewlyCreatedDBObject(definition, true);
            return definition;
        }

        private static void AddAttributeDefinition(Transaction transaction, BlockTableRecord owner, string tag, double y)
        {
            using (var definition = new AttributeDefinition(new Point3d(2, y, 0), "value", tag, tag, owner.Database.Textstyle))
            {
                definition.Height = 2;
                Append(transaction, owner, definition);
            }
        }

        private static BlockReference CreateReference(Transaction transaction, BlockTableRecord owner, ObjectId definition, Point3d position)
        {
            var reference = new BlockReference(position, definition);
            Append(transaction, owner, reference);
            return reference;
        }

        private static void Append(Transaction transaction, BlockTableRecord owner, Entity entity)
        {
            owner.AppendEntity(entity);
            transaction.AddNewlyCreatedDBObject(entity, true);
        }

        private static Polyline Outline(double width, double height)
        {
            var polyline = new Polyline(4);
            polyline.AddVertexAt(0, Point2d.Origin, 0, 0, 0);
            polyline.AddVertexAt(1, new Point2d(width, 0), 0, 0, 0);
            polyline.AddVertexAt(2, new Point2d(width, height), 0, 0, 0);
            polyline.AddVertexAt(3, new Point2d(0, height), 0, 0, 0);
            polyline.Closed = true;
            return polyline;
        }

        private static void SetFrameAttributes(Transaction transaction, BlockReference frame, string sheet, string scale) =>
            CalloutHelpers.ApplyDictionaryAttributes(transaction, frame,
                new Dictionary<string, string> { { FrameSheetTag, sheet }, { FrameScaleTag, scale } });

        private static void SetText(Transaction transaction, BlockReference block, string tag, string text)
        {
            foreach (ObjectId id in block.AttributeCollection)
            {
                var attribute = (AttributeReference)transaction.GetObject(id, OpenMode.ForRead);
                if (attribute.Tag != tag) continue;
                attribute.UpgradeOpen();
                attribute.TextString = text;
                return;
            }
            throw new InvalidOperationException("Missing fixture attribute " + tag + ".");
        }

        private static void Guard(Action action)
        {
            try { action(); }
            catch (System.Exception ex)
            {
                _failed = true;
                File.AppendAllText(ResultPath, "FAIL: " + ex + Environment.NewLine);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

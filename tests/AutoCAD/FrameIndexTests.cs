using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    public class FrameIndexTests
    {
        private const int FrameCount = 256, PairsPerFrame = 32;
        private const string FrameName = "CT_WATCHER_INDEX_FRAME", SheetTag = "INDEX_SHEET", ScaleTag = "INDEX_SCALE";
        private static readonly MethodInfo SaveMapping = typeof(CalloutCoreLogic).Assembly
            .GetType("Callout.Logic.CalloutMappingRepository", true).GetMethod("Save");
        private static readonly FieldInfo Updating = typeof(CalloutWatcher).GetField("_isUpdating", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly List<double> Samples = new List<double>();
        private static readonly ObjectId[] Frames = new ObjectId[FrameCount];
        private static readonly ObjectId[,] Titles = new ObjectId[FrameCount, PairsPerFrame];
        private static readonly ObjectId[,] Sources = new ObjectId[FrameCount, PairsPerFrame];
        private static Stopwatch _timer;
        private static int _edit;
        private static bool _failed;
        private static Database Db => Application.DocumentManager.MdiActiveDocument.Database;
        private static string Output => Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT");

        [CommandMethod("CTFRAMEINDEXSETUP")]
        public void Setup() => Guard(() =>
        {
            Database database = Db;
            using (Transaction tr = database.TransactionManager.StartTransaction())
            {
                ObjectId bubbleType = CalloutHelpers.EnsureDetailCalloutBlock(database, tr);
                var table = (BlockTable)tr.GetObject(database.BlockTableId, OpenMode.ForWrite);
                var frame = new BlockTableRecord { Name = FrameName };
                table.Add(frame);
                tr.AddNewlyCreatedDBObject(frame, true);
                using (var border = new Polyline(4) { Closed = true })
                {
                    border.AddVertexAt(0, Point2d.Origin, 0, 0, 0);
                    border.AddVertexAt(1, new Point2d(250, 0), 0, 0, 0);
                    border.AddVertexAt(2, new Point2d(250, 200), 0, 0, 0);
                    border.AddVertexAt(3, new Point2d(0, 200), 0, 0, 0);
                    Add(tr, frame, border);
                }
                foreach (string tag in new[] { SheetTag, ScaleTag })
                {
                    using (var definition = new AttributeDefinition(new Point3d(5, 5, 0), "value", tag, tag, database.Textstyle) { Height = 2 })
                        Add(tr, frame, definition);
                }
                var space = (BlockTableRecord)tr.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                var bubbleText = new Dictionary<string, string> { { "VIEWNUMBER", "CT01" }, { "SHEETNUMBER", "" } };
                for (int i = 0; i < FrameCount; i++)
                {
                    using (var frameRef = new BlockReference(Origin(i), frame.ObjectId))
                    {
                        Add(tr, space, frameRef);
                        Frames[i] = frameRef.ObjectId;
                        CalloutHelpers.ApplyDictionaryAttributes(tr, frameRef, new Dictionary<string, string>
                            { { SheetTag, Sheet(i) }, { ScaleTag, "1:2" } });
                    }
                    for (int j = 0; j < PairsPerFrame; j++)
                    {
                        double x = 30 + (j % 8) * 25;
                        double y = 35 + (j / 8) * 35;
                        using (var title = new BlockReference(Origin(i) + new Vector3d(x, y, 0), bubbleType))
                        using (var source = new BlockReference(Origin((i + 1) % FrameCount) + new Vector3d(x, y + 10, 0), bubbleType))
                        {
                            Add(tr, space, title);
                            Add(tr, space, source);
                            CalloutHelpers.ApplyDictionaryAttributes(tr, title, bubbleText);
                            CalloutHelpers.ApplyDictionaryAttributes(tr, source, bubbleText);
                            SaveMapping.Invoke(null, new object[] { tr, title, Frames[i], source.ObjectId });
                            Titles[i, j] = title.ObjectId;
                            Sources[i, j] = source.ObjectId;
                        }
                    }
                }
                tr.Commit();
            }
            CalloutConfig.TitleBlockName = FrameName;
            CalloutConfig.SheetNumberTag = SheetTag;
            CalloutConfig.ScaleTag = ScaleTag;
            CalloutWatcher.Initialize();
            CalloutWatcher.TriggerManualUpdate();
            Application.DocumentManager.MdiActiveDocument.CommandEnded += TimeEdit;
        });

        [CommandMethod("CTFRAMEINDEXEDIT")]
        public void Edit() => Guard(() =>
        {
            ++_edit;
            _timer = Stopwatch.StartNew();
            using (Transaction tr = Db.TransactionManager.StartTransaction())
            {
                var frame = (BlockReference)tr.GetObject(Frames[0], OpenMode.ForRead);
                CalloutHelpers.SetAttributeValue(tr, frame, SheetTag, "Edited-" + _edit);
                CalloutHelpers.SetAttributeValue(tr, frame, ScaleTag, "1:" + (3 + _edit % 2));
                tr.Commit();
            }
        });

        private static void TimeEdit(object sender, CommandEventArgs args)
        {
            if (_timer == null || args.GlobalCommandName != "CTFRAMEINDEXEDIT") return;
            _timer.Stop();
            Samples.Add(_timer.Elapsed.TotalMilliseconds);
            _timer = null;
        }

        [CommandMethod("CTFRAMEINDEXISOLATION")]
        public void SetSentinels() => Guard(() =>
        {
            // Preserve deliberately stale values until the edit of frame 0. A
            // full-list refresh, or updating the wrong role of a related pair,
            // would overwrite them.
            Updating.SetValue(null, true);
            try
            {
                using (Transaction tr = Db.TransactionManager.StartTransaction())
                {
                    SetSheet(tr, Titles[127, 0], "unrelated");
                    SetSheet(tr, Sources[127, 0], "unrelated");
                    SetSheet(tr, Titles[FrameCount - 1, 0], "source frame only");
                    SetSheet(tr, Sources[FrameCount - 1, 0], "source frame only");
                    tr.Commit();
                }
            }
            finally { Updating.SetValue(null, false); }
        });

        [CommandMethod("CTFRAMEINDEXCHECK", CommandFlags.NoUndoMarker)]
        public void CheckValues() => Guard(() =>
        {
            using (Transaction tr = Db.TransactionManager.StartTransaction())
            {
                int scale = 3 + _edit % 2;
                for (int j = 0; j < PairsPerFrame; j++)
                {
                    Assert(tr, Titles[0, j], "Edited-" + _edit, scale);
                    Assert(tr, Sources[0, j], "Edited-" + _edit, 2);
                    Assert(tr, Titles[FrameCount - 1, j], j == 0 ? "source frame only" : Sheet(FrameCount - 1), 2);
                    Assert(tr, Sources[FrameCount - 1, j], j == 0 ? "source frame only" : Sheet(FrameCount - 1), scale);
                }
                Assert(tr, Titles[127, 0], "unrelated", 2);
                Assert(tr, Sources[127, 0], "unrelated", 2);
            }
        });

        [CommandMethod("CTFRAMEINDEXMOVE")]
        public void MoveTitle() => Guard(() => Move(Titles[0, 0], Origin(1) - Origin(0)));

        [CommandMethod("CTFRAMEINDEXCHECKMOVE", CommandFlags.NoUndoMarker)]
        public void CheckMove() => Guard(() =>
        {
            using (Transaction tr = Db.TransactionManager.StartTransaction())
            {
                Assert(tr, Titles[0, 0], Sheet(1), 2);
                Assert(tr, Sources[0, 0], Sheet(1), 2);
            }
        });

        [CommandMethod("CTFRAMEINDEXCHECKOLD", CommandFlags.NoUndoMarker)]
        public void CheckOldFrameEdit() => Guard(() =>
        {
            using (Transaction tr = Db.TransactionManager.StartTransaction())
            {
                Assert(tr, Titles[0, 0], Sheet(1), 2);
                Assert(tr, Titles[0, 1], "Edited-" + _edit, 3 + _edit % 2);
            }
        });

        [CommandMethod("CTFRAMEINDEXCHECKRESTORED", CommandFlags.NoUndoMarker)]
        public void CheckRestoredMembership() => Guard(() =>
        {
            using (Transaction tr = Db.TransactionManager.StartTransaction())
            {
                Assert(tr, Titles[0, 0], "Edited-" + _edit, 3 + _edit % 2);
                Assert(tr, Sources[0, 0], "Edited-" + _edit, 2);
            }
        });

        [CommandMethod("CTFRAMEINDEXMOVEFRAME")]
        public void MoveFrame() => Guard(() => Move(Frames[0], Origin(1) - Origin(0)));

        [CommandMethod("CTFRAMEINDEXCHECKFRAME", CommandFlags.NoUndoMarker)]
        public void CheckMovedFrame() => Guard(() =>
        {
            using (Transaction tr = Db.TransactionManager.StartTransaction())
            {
                // Frame 0 has the earlier handle and now overlaps frame 1.
                Assert(tr, Titles[0, 0], "Edited-" + _edit, 3 + _edit % 2);
                Assert(tr, Titles[1, 4], "Edited-" + _edit, 3 + _edit % 2);
                Assert(tr, Sources[0, 0], "Edited-" + _edit, 3 + _edit % 2);
            }
        });

        [CommandMethod("CTFRAMEINDEXFINISH", CommandFlags.NoUndoMarker)]
        public void Finish()
        {
            Application.DocumentManager.MdiActiveDocument.CommandEnded -= TimeEdit;
            CalloutWatcher.Terminate();
            CalloutConfig.TitleBlockName = CalloutConfig.SheetNumberTag = CalloutConfig.ScaleTag = "";
            // The final edit after moving the title is a functional check, not part of the timing sample.
            var times = Samples.Take(10).Skip(1).OrderBy(ms => ms).ToArray();
            string summary = times.Length == 9
                ? string.Format(CultureInfo.InvariantCulture,
                    "256 frames, 8192 CT1 pairs, 50000 ordinary entities; 9 timed single-frame edits, median {0:F3} ms, range {1:F3}-{2:F3} ms.",
                    times[4], times.First(), times.Last())
                : "Incomplete performance samples: " + times.Length;
            File.WriteAllText(Path.Combine(Output, "frame-index-benchmark.txt"), summary);
            if (!_failed && times.Length == 9) File.WriteAllText(Path.Combine(Output, "frame-index.txt"),
                "PASS: only the 64 pairs dependent on frame 0 by role; unrelated sentinels remain; move title/frame, Undo/Redo. " + summary);
        }

        private static void Move(ObjectId id, Vector3d offset)
        {
            using (Transaction tr = Db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tr.GetObject(id, OpenMode.ForWrite);
                block.TransformBy(Matrix3d.Displacement(offset));
                tr.Commit();
            }
        }

        private static Point3d Origin(int i) => new Point3d(10000 + (i % 32) * 350, 10000 + (i / 32) * 300, 0);
        private static string Sheet(int i) => "T-" + i;
        private static void Add(Transaction tr, BlockTableRecord owner, Entity entity)
        {
            owner.AppendEntity(entity);
            tr.AddNewlyCreatedDBObject(entity, true);
        }

        private static void SetSheet(Transaction tr, ObjectId id, string sheet) =>
            CalloutHelpers.SetAttributeValue(tr, (BlockReference)tr.GetObject(id, OpenMode.ForRead), "SHEETNUMBER", sheet);

        private static void Assert(Transaction tr, ObjectId id, string sheet, double scale)
        {
            var bubble = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
            string actual = CalloutHelpers.GetAttributeValue(tr, bubble, "SHEETNUMBER");
            if (actual != sheet || Math.Abs(bubble.ScaleFactors.X - scale) > 1e-6)
                throw new InvalidOperationException($"Bubble {id.Handle} expected {sheet}/{scale}, got {actual}/{bubble.ScaleFactors.X}.");
        }

        private static void Guard(Action test)
        {
            try { test(); }
            catch (System.Exception ex)
            {
                _failed = true;
                File.AppendAllText(Path.Combine(Output, "frame-index.txt"), "FAIL: " + ex + Environment.NewLine);
            }
        }
    }
}

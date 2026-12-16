using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.Logic;
using Callout.Services;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Callout.NativeTests
{
    public class BubbleLeaderLinkTests
    {
        private const double Tolerance = 1e-6;
        private static readonly MethodInfo PlaceBubble = typeof(CalloutCoreLogic).Assembly.GetType(
            "Callout.Logic.CalloutBubblePlacement", true).GetMethod("Place");
        private static readonly Vector3d BubbleMove = new Vector3d(48, -23, 0);
        private static readonly Vector3d DotMove = new Vector3d(-9, 6, 0);
        private static readonly Vector3d CloneOffset = new Vector3d(180, 65, 0);
        private static readonly Vector3d CloneBubbleMove = new Vector3d(-31, 54, 0);
        private static readonly Vector3d NewAnchor = new Vector3d(7, 11, 0);
        private static ObjectId _bubble, _leader, _dot;
        private static ObjectId _copiedBubble, _copiedLeader, _copiedDot;
        private static Point3d _initialBubble, _initialAnchor, _initialElbow, _initialEnd;
        private static Point3d _beforeUnlinkEnd;
        private static bool _failed;

        [CommandMethod("CTBUBSETUP")]
        public void Setup() => Guard(() =>
        {
            Database database = ActiveDatabase;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                ObjectId definition = CalloutHelpers.EnsureDetailCalloutBlock(database, transaction);
                var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                var origin = new Point3d(-1000, -2000, 12);
                using (var frame = new Polyline(4) { Elevation = origin.Z })
                using (var bubble = new BlockReference(origin + new Vector3d(15, 15, 0), definition))
                {
                    frame.AddVertexAt(0, new Point2d(origin.X, origin.Y), 0, 0, 0);
                    frame.AddVertexAt(1, new Point2d(origin.X + 30, origin.Y), 0, 0, 0);
                    frame.AddVertexAt(2, new Point2d(origin.X + 30, origin.Y + 30), 0, 0, 0);
                    frame.AddVertexAt(3, new Point2d(origin.X, origin.Y + 30), 0, 0, 0);
                    frame.Closed = true;
                    Append(transaction, space, frame);
                    Append(transaction, space, bubble);
                    _bubble = bubble.ObjectId;
                    var before = new HashSet<ObjectId>(space.Cast<ObjectId>());
                    PlaceBubble.Invoke(null, new object[] { bubble, frame, 1.0, database.Clayer, space, transaction });
                    Polyline[] additions = space.Cast<ObjectId>().Where(id => !before.Contains(id))
                        .Select(id => transaction.GetObject(id, OpenMode.ForRead)).OfType<Polyline>().ToArray();
                    var leader = additions.Single(polyline => !polyline.Closed);
                    var dot = additions.Single(polyline => polyline.Closed);
                    _leader = leader.ObjectId;
                    _dot = dot.ObjectId;
                    _initialBubble = bubble.Position;
                    _initialAnchor = leader.StartPoint;
                    _initialEnd = leader.EndPoint;
                    _initialElbow = _initialAnchor + (_initialEnd - _initialAnchor) * 0.5;
                    if (!leader.IsWriteEnabled) leader.UpgradeOpen();
                    // Insert an elbow on the original segment so it remains valid in the original view.
                    // Moving the bubble afterward must change the end without rerouting that vertex.
                    leader.AddVertexAt(1, XY(_initialElbow), 0, 0, 0);
                }
                transaction.Commit();
            }
            CalloutWatcher.Initialize();
        });

        [CommandMethod("CTBUBCHECKBASE", CommandFlags.NoUndoMarker)]
        public void CheckBase() => Guard(() =>
        {
            AssertLink(_bubble, _leader, _dot, _initialBubble, _initialAnchor, _initialElbow, 1);
            using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
                Near(((Polyline)transaction.GetObject(_leader, OpenMode.ForRead)).EndPoint, _initialEnd, "Undo did not restore the end.");
        });

        [CommandMethod("CTBUBMOVE")]
        public void MoveBubble() => Guard(() => Translate(_bubble, BubbleMove));

        [CommandMethod("CTBUBCHECKMOVE", CommandFlags.NoUndoMarker)]
        public void CheckMove() => Guard(() =>
            AssertLink(_bubble, _leader, _dot, _initialBubble + BubbleMove, _initialAnchor, _initialElbow, 1));

        [CommandMethod("CTBUBDOT")]
        public void MoveDot() => Guard(() => Translate(_dot, DotMove));

        [CommandMethod("CTBUBCHECKDOT", CommandFlags.NoUndoMarker)]
        public void CheckDot() => Guard(() =>
            AssertLink(_bubble, _leader, _dot, _initialBubble + BubbleMove, _initialAnchor + DotMove, _initialElbow, 1));

        [CommandMethod("CTBUBHEAD")]
        public void MoveAnchorGrip() => Guard(() =>
        {
            using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
            {
                var leader = (Polyline)transaction.GetObject(_leader, OpenMode.ForWrite);
                leader.SetPointAt(0, XY(_initialAnchor + NewAnchor));
                transaction.Commit();
            }
        });

        [CommandMethod("CTBUBCHECKHEAD", CommandFlags.NoUndoMarker)]
        public void CheckAnchorGrip() => Guard(() =>
            AssertLink(_bubble, _leader, _dot, _initialBubble + BubbleMove, _initialAnchor + NewAnchor, _initialElbow, 1));

        [CommandMethod("CTBUBSCALE")]
        public void ScaleBubble() => Guard(() =>
        {
            using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
            {
                var bubble = (BlockReference)transaction.GetObject(_bubble, OpenMode.ForWrite);
                bubble.TransformBy(Matrix3d.Scaling(2, bubble.Position));
                transaction.Commit();
            }
        });

        [CommandMethod("CTBUBCHECKSCALE", CommandFlags.NoUndoMarker)]
        public void CheckScale() => Guard(AssertScaledOriginal);

        [CommandMethod("CTBUBCOPY")]
        public void CopyBubbleAndLink() => Guard(() =>
        {
            // A standalone copied bubble retains geometry but must never retarget the original line.
            using (var copy = new IdMapping())
            {
                Database database = ActiveDatabase;
                database.DeepCloneObjects(new ObjectIdCollection(new[] { _bubble }), database.CurrentSpaceId, copy, false);
                Translate(copy.Lookup(_bubble).Value, -CloneOffset);
            }
            using (var copy = new IdMapping())
            {
                Database database = ActiveDatabase;
                database.DeepCloneObjects(new ObjectIdCollection(new[] { _bubble, _leader, _dot }), database.CurrentSpaceId, copy, false);
                _copiedBubble = copy.Lookup(_bubble).Value;
                _copiedLeader = copy.Lookup(_leader).Value;
                _copiedDot = copy.Lookup(_dot).Value;
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    Matrix3d transform = Matrix3d.Displacement(CloneOffset);
                    foreach (ObjectId id in new[] { _copiedBubble, _copiedLeader, _copiedDot })
                        ((Entity)transaction.GetObject(id, OpenMode.ForWrite)).TransformBy(transform);
                    transaction.Commit();
                }
            }
        });

        [CommandMethod("CTBUBCOPYMOVE")]
        public void MoveCopiedBubble() => Guard(() => Translate(_copiedBubble, CloneBubbleMove));

        [CommandMethod("CTBUBCHECKCOPY", CommandFlags.NoUndoMarker)]
        public void CheckCopy() => Guard(() =>
        {
            AssertScaledOriginal();
            AssertLink(_copiedBubble, _copiedLeader, _copiedDot,
                _initialBubble + BubbleMove + CloneOffset + CloneBubbleMove,
                _initialAnchor + NewAnchor + CloneOffset, _initialElbow + CloneOffset, 2);
        });

        [CommandMethod("CTBUBCHECKROUNDTRIP", CommandFlags.NoUndoMarker)]
        public void CheckRoundTrip() => Guard(() =>
        {
            Type links = typeof(CalloutCoreLogic).Assembly.GetType("Callout.Logic.CalloutBubbleLeaderLinks", true);
            MethodInfo synchronize = links.GetMethod("SynchronizeChanged");
            MethodInfo attach = links.GetMethod("TryAttach");
            MethodInfo detach = links.GetMethod("TryDetach");
            using (var destination = new Database(true, true))
            using (var map = new IdMapping())
            {
                ActiveDatabase.WblockCloneObjects(new ObjectIdCollection(new[] { _bubble, _leader, _dot }),
                    destination.CurrentSpaceId, map, DuplicateRecordCloning.Ignore, false);
                Handle bubbleHandle = map.Lookup(_bubble).Value.Handle;
                Handle leaderHandle = map.Lookup(_leader).Value.Handle;
                Handle dotHandle = map.Lookup(_dot).Value.Handle;
                string path = Path.Combine(Path.GetDirectoryName(ResultPath), "ct1-bubble-link.dwg");
                destination.SaveAs(path, DwgVersion.Current);
                using (var reopened = new Database(false, true))
                {
                    reopened.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                    reopened.CloseInput(true);
                    ObjectId bubbleId = reopened.GetObjectId(false, bubbleHandle, 0);
                    ObjectId leaderId = reopened.GetObjectId(false, leaderHandle, 0);
                    ObjectId dotId = reopened.GetObjectId(false, dotHandle, 0);
                    Point3d movedPosition = _initialBubble + BubbleMove + CloneBubbleMove;
                    Point3d anchor = _initialAnchor + NewAnchor;
                    Translate(reopened, bubbleId, CloneBubbleMove);
                    Sync(reopened, synchronize, bubbleId);
                    AssertLink(reopened, bubbleId, leaderId, dotId, movedPosition, anchor, _initialElbow, 2);
                    Point3d unlinkedEnd;
                    using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                    {
                        var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForRead);
                        unlinkedEnd = leader.EndPoint;
                        object[] args = { transaction, leader, null };
                        Check((bool)detach.Invoke(null, args), "An explicit detach failed: " + args[2]);
                        transaction.Commit();
                    }
                    Translate(reopened, bubbleId, BubbleMove);
                    Sync(reopened, synchronize, bubbleId);
                    using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                    {
                        var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForRead);
                        Near(leader.EndPoint, unlinkedEnd, "The disconnected leader was still edited by the watcher.");
                        var bubble = (BlockReference)transaction.GetObject(bubbleId, OpenMode.ForRead);
                        var dot = (Polyline)transaction.GetObject(dotId, OpenMode.ForRead);
                        object[] args = { transaction, bubble, leader, dot, null };
                        Check((bool)attach.Invoke(null, args), "A manual link of existing native objects failed: " + args[4]);
                        transaction.Commit();
                    }
                    Sync(reopened, synchronize, bubbleId);
                    AssertLink(reopened, bubbleId, leaderId, dotId, movedPosition + BubbleMove, anchor, _initialElbow, 2);
                    using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                    {
                        transaction.GetObject(dotId, OpenMode.ForWrite).Erase();
                        transaction.Commit();
                    }
                    Translate(reopened, bubbleId, BubbleMove);
                    Sync(reopened, synchronize, bubbleId, dotId);
                    using (Transaction transaction = reopened.TransactionManager.StartTransaction())
                    {
                        var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForRead);
                        var space = (BlockTableRecord)transaction.GetObject(reopened.CurrentSpaceId, OpenMode.ForRead);
                        Check(dotId.IsErased && space.Cast<ObjectId>().Count(id => !id.IsErased) == 2,
                            "An explicitly erased CT1 dot was recreated.");
                        Near(leader.StartPoint, anchor, "Erasing a marker changed the leader's static anchor.");
                        Check(Math.Abs(leader.EndPoint.DistanceTo(movedPosition + BubbleMove * 2) - 12) <= Tolerance,
                            "A deleted anchor marker stopped the bubble from updating its end.");
                    }
                }
            }
            AssertScaledOriginal();
        });

        [CommandMethod("CTCHECKSMARTDOTS", CommandFlags.NoUndoMarker)]
        public void CheckSmartDots() => Guard(() =>
        {
            Type links = typeof(CalloutCoreLogic).Assembly.GetType("Callout.Logic.CalloutLeaderLinks", true);
            MethodInfo synchronize = links.GetMethod("SynchronizeChanged");
            using (var database = new Database(true, true))
            {
                ObjectId leaderId = LeaderLinkTests.Create(database);
                ObjectId startId;
                Point3d firstAnchor, firstEnd, elbow;
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForWrite);
                    var dictionary = (DBDictionary)transaction.GetObject(leader.ExtensionDictionary, OpenMode.ForRead);
                    var record = (Xrecord)transaction.GetObject(dictionary.GetAt("TH_CALLOUT_LEADER_V1"), OpenMode.ForRead);
                    using (ResultBuffer data = record.Data) startId = (ObjectId)data.AsArray()[1].Value;
                    firstAnchor = leader.StartPoint;
                    firstEnd = leader.EndPoint;
                    elbow = leader.GetPoint3dAt(0) + new Vector3d(13, -7, 0);
                    leader.AddVertexAt(1, XY(elbow), 0, 0, 0);
                    transaction.Commit();
                }
                Translate(database, startId, DotMove);
                Sync(database, synchronize, startId);
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForRead);
                    Near(leader.StartPoint, firstAnchor + DotMove, "CT does not support moving the endpoint by its dot.");
                    Near(leader.EndPoint, firstEnd, "CT moved the other endpoint when moving one dot.");
                    Near(leader.GetPoint3dAt(1), elbow, "CT dot editing rerouted an interior vertex.");
                }
                using (var mapping = new IdMapping())
                {
                    database.DeepCloneObjects(new ObjectIdCollection(new[] { startId }), database.CurrentSpaceId, mapping, false);
                    ObjectId dotCopy = mapping.Lookup(startId).Value;
                    Translate(database, dotCopy, CloneOffset);
                    Sync(database, synchronize, dotCopy);
                    using (Transaction transaction = database.TransactionManager.StartTransaction())
                    {
                        var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForRead);
                        Near(leader.StartPoint, firstAnchor + DotMove, "A standalone CT marker copy hijacked the original leader.");
                    }
                }
            }
        });

        [CommandMethod("CTBUBFINISH", CommandFlags.NoUndoMarker)]
        public void Finish()
        {
            CalloutWatcher.Terminate();
            if (!_failed)
                File.WriteAllText(ResultPath, "PASS: CT1 bubble moves/scales preserve the user elbow and anchor; " +
                    "dot and leader-head editing work in both directions; Undo/Redo, partial/full COPY, WBLOCK/reopen, " +
                    "manual detach/relink, CT1LINK/CT1UNLINK and erased CT1 marker; CT endpoint edits and copied marker isolation.");
        }

        [LispFunction("CTTESTBUBBLE")]
        public ResultBuffer BubbleForScript(ResultBuffer arguments) => ScriptEntity(_bubble);

        [LispFunction("CTTESTBUBBLELEADER")]
        public ResultBuffer LeaderForScript(ResultBuffer arguments) => ScriptEntity(_leader);

        [LispFunction("CTTESTBUBBLEDOT")]
        public ResultBuffer DotForScript(ResultBuffer arguments) => ScriptEntity(_dot);

        [CommandMethod("CTBUBCAPTUREUNLINK", CommandFlags.NoUndoMarker)]
        public void CaptureBeforeUnlink() => Guard(() =>
        {
            AssertScaledOriginal();
            using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
                _beforeUnlinkEnd = ((Polyline)transaction.GetObject(_leader, OpenMode.ForRead)).EndPoint;
        });

        [CommandMethod("CTBUBCHECKUNLINK", CommandFlags.NoUndoMarker)]
        public void CheckUnlinkCommand() => Guard(() =>
        {
            using (Transaction transaction = ActiveDatabase.TransactionManager.StartTransaction())
            {
                var leader = (Polyline)transaction.GetObject(_leader, OpenMode.ForRead);
                var bubble = (BlockReference)transaction.GetObject(_bubble, OpenMode.ForRead);
                Near(bubble.Position, _initialBubble + BubbleMove * 2, "The detached bubble did not move.");
                Near(leader.EndPoint, _beforeUnlinkEnd, "CT1UNLINK did not stop the leader from following the bubble.");
                Near(leader.GetPoint3dAt(1), _initialElbow, "CT1UNLINK modified the manual elbow.");
            }
        });

        [CommandMethod("CTBUBCHECKRELINK", CommandFlags.NoUndoMarker)]
        public void CheckRelinkCommand() => Guard(() =>
            AssertLink(_bubble, _leader, _dot, _initialBubble + BubbleMove * 3, _initialAnchor + NewAnchor, _initialElbow, 2));

        private static ResultBuffer ScriptEntity(ObjectId id)
        {
            ResultBuffer result = null;
            Guard(() => result = new ResultBuffer(new TypedValue((int)LispDataType.ObjectId, id)));
            return result;
        }

        private static void AssertScaledOriginal() =>
            AssertLink(_bubble, _leader, _dot, _initialBubble + BubbleMove, _initialAnchor + NewAnchor, _initialElbow, 2);

        private static void AssertLink(ObjectId bubbleId, ObjectId leaderId, ObjectId dotId,
            Point3d position, Point3d anchor, Point3d elbow, double scale) =>
            AssertLink(ActiveDatabase, bubbleId, leaderId, dotId, position, anchor, elbow, scale);

        private static void AssertLink(Database database, ObjectId bubbleId, ObjectId leaderId, ObjectId dotId,
            Point3d position, Point3d anchor, Point3d elbow, double scale)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var bubble = (BlockReference)transaction.GetObject(bubbleId, OpenMode.ForRead);
                var leader = (Polyline)transaction.GetObject(leaderId, OpenMode.ForRead);
                var dot = (Polyline)transaction.GetObject(dotId, OpenMode.ForRead);
                Near(bubble.Position, position, "Unexpected bubble position.");
                Check(Math.Abs(bubble.ScaleFactors.X - scale) <= Tolerance, "Unexpected bubble scale.");
                Check(leader.NumberOfVertices == 3, "The user elbow was removed.");
                Near(leader.GetPoint3dAt(1), elbow, "The user elbow was moved.");
                Near(leader.StartPoint, anchor, "Leader anchor did not follow the requested edit.");
                Check(dot.Closed && dot.NumberOfVertices == 2, "Anchor marker shape was changed.");
                Point3d dotCenter = dot.GetPoint3dAt(0) + (dot.GetPoint3dAt(1) - dot.GetPoint3dAt(0)) * 0.5;
                Near(dotCenter, anchor, "Anchor marker is no longer centered at the leader head.");
                Check(Math.Abs(leader.EndPoint.DistanceTo(position) - 6 * scale) <= Tolerance,
                    "The terminal leader vertex no longer touches the bubble circumference.");
            }
        }

        private static void Translate(ObjectId id, Vector3d displacement) => Translate(ActiveDatabase, id, displacement);

        private static void Translate(Database database, ObjectId id, Vector3d displacement)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                ((Entity)transaction.GetObject(id, OpenMode.ForWrite)).TransformBy(Matrix3d.Displacement(displacement));
                transaction.Commit();
            }
        }

        private static void Sync(Database database, MethodInfo synchronize, params ObjectId[] changed)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                synchronize.Invoke(null, new object[] { database, transaction, changed });
                transaction.Commit();
            }
        }

        private static void Append(Transaction transaction, BlockTableRecord owner, Entity entity)
        {
            owner.AppendEntity(entity);
            transaction.AddNewlyCreatedDBObject(entity, true);
        }

        private static Database ActiveDatabase => Application.DocumentManager.MdiActiveDocument.Database;
        private static string ResultPath => Path.Combine(Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT"), "bubble-leader-links.txt");
        private static Point2d XY(Point3d point) => new Point2d(point.X, point.Y);

        private static void Guard(Action action)
        {
            try { action(); }
            catch (System.Exception exception)
            {
                _failed = true;
                File.AppendAllText(ResultPath, "FAIL: " + exception + Environment.NewLine);
            }
        }

        private static void Near(Point3d actual, Point3d expected, string message) =>
            Check(actual.DistanceTo(expected) <= Tolerance, message + " Expected " + expected + ", got " + actual + ".");

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

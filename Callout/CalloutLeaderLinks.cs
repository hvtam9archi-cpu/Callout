using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Callout.Services;

namespace Callout.Logic
{
    internal static class CalloutLeaderLinks
    {
        private const string LeaderKey = "TH_CALLOUT_LEADER_V1";
        private const string OwnerKey = "TH_CALLOUT_LEADER_OWNER_V1";
        private const double PositionTolerance = 1.0e-6;

        public static bool HasLinkMetadata(Transaction transaction, Polyline entity) =>
            Read(transaction, entity, LeaderKey) != null || Read(transaction, entity, OwnerKey) != null;

        public static void Attach(Transaction transaction, Polyline leader, Polyline startDot, Polyline endDot, double diameter)
        {
            Write(transaction, leader, LeaderKey,
                new TypedValue((int)DxfCode.Int16, (short)1),
                // Markers are independent space entities, not owned children.
                // Hard pointers can clone them as secondary objects before the
                // primary selection, leaving them out of the destination space.
                new TypedValue((int)DxfCode.SoftPointerId, startDot.ObjectId),
                new TypedValue((int)DxfCode.SoftPointerId, endDot.ObjectId),
                new TypedValue((int)DxfCode.Real, diameter));
            SetOwner(transaction, startDot, leader.ObjectId);
            SetOwner(transaction, endDot, leader.ObjectId);
        }

        public static void Synchronize(Database database, Transaction transaction)
        {
            // Snapshot IDs before appending replacement markers to the spaces.
            var leaders = new List<ObjectId>();
            BlockTable table = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
            foreach (ObjectId spaceId in table)
            {
                BlockTableRecord space = CalloutObjectAccess.Read<BlockTableRecord>(transaction, spaceId, database);
                if (space == null || !space.IsLayout) continue;
                foreach (ObjectId id in space)
                {
                    if (!CalloutObjectAccess.IsClass(id, database, CalloutObjectAccess.PolylineClass)) continue;
                    Polyline polyline = CalloutObjectAccess.Read<Polyline>(transaction, id, database);
                    if (polyline != null && Read(transaction, polyline, LeaderKey) != null) leaders.Add(id);
                }
            }

            SynchronizeLeaders(database, transaction, leaders);
        }

        public static int SynchronizeChanged(Database database, Transaction transaction, IEnumerable<ObjectId> changedIds)
        {
            var leaders = new HashSet<ObjectId>();
            var changed = changedIds as ISet<ObjectId> ?? new HashSet<ObjectId>(changedIds);
            foreach (ObjectId id in changed)
            {
                if (!CalloutObjectAccess.IsClass(id, database, CalloutObjectAccess.PolylineClass)) continue;
                Polyline polyline = CalloutObjectAccess.Read<Polyline>(transaction, id, database);
                if (polyline == null || polyline.ExtensionDictionary.IsNull) continue;
                BlockTableRecord space = CalloutObjectAccess.Read<BlockTableRecord>(transaction, polyline.OwnerId, database);
                if (space == null || !space.IsLayout) continue;
                if (Read(transaction, polyline, LeaderKey) != null)
                {
                    leaders.Add(id);
                    continue;
                }

                TypedValue[] owner = Read(transaction, polyline, OwnerKey);
                if (owner != null && owner.Length == 2 && VersionMatches(owner) &&
                    owner[1].TypeCode == (int)DxfCode.SoftPointerId && owner[1].Value is ObjectId leaderId &&
                    IsUsable(leaderId, database)) leaders.Add(leaderId);
            }
            return SynchronizeLeaders(database, transaction, leaders, changed);
        }

        private static int SynchronizeLeaders(Database database, Transaction transaction, IEnumerable<ObjectId> leaders,
            ISet<ObjectId> changed = null)
        {
            int processed = 0;
            foreach (ObjectId id in leaders)
            {
                if (!IsUsable(id, database)) continue;
                Polyline leader = CalloutObjectAccess.Read<Polyline>(transaction, id, database);
                if (leader == null) continue;
                TypedValue[] data = Read(transaction, leader, LeaderKey);
                if (leader.Closed || leader.NumberOfVertices < 2 || data == null || data.Length != 4 ||
                    !VersionMatches(data) || !IsMarkerPointer(data[1]) ||
                    !IsMarkerPointer(data[2]) || data[3].TypeCode != (int)DxfCode.Real ||
                    !(data[1].Value is ObjectId startId) || !(data[2].Value is ObjectId endId) ||
                    !(data[3].Value is double diameter) || diameter <= 0 || double.IsNaN(diameter) || double.IsInfinity(diameter)) continue;
                if (CalloutObjectAccess.IsLayerLocked(transaction, leader)) continue;

                bool leaderChanged = changed == null || changed.Contains(id);
                bool moveStart = !leaderChanged && changed.Contains(startId);
                bool moveEnd = !leaderChanged && changed.Contains(endId);
                // A dot copied on its own may still point back at the original leader.
                // Only the endpoints named by that leader may drive its geometry.
                if (!leaderChanged && !moveStart && !moveEnd) continue;

                Polyline startDot = ReadOwnedDot(transaction, leader, startId);
                Polyline endDot = ReadOwnedDot(transaction, leader, endId);
                if (!leaderChanged && !(moveStart && startDot != null) && !(moveEnd && endDot != null)) continue;

                // Editing the leader or moving the whole set makes the leader authoritative.
                // A standalone marker edit changes only its endpoint, keeping hand-shaped bends.
                int last = leader.NumberOfVertices - 1;
                if (moveStart && startDot != null) MoveEndpointToDot(leader, 0, startDot);
                if (moveEnd && endDot != null) MoveEndpointToDot(leader, last, endDot);

                startDot = UpdateDot(transaction, leader, startDot, leader.GetPoint3dAt(0), diameter);
                endDot = UpdateDot(transaction, leader, endDot, leader.GetPoint3dAt(last), diameter);
                if (startDot.ObjectId != startId || endDot.ObjectId != endId ||
                    data[1].TypeCode != (int)DxfCode.SoftPointerId || data[2].TypeCode != (int)DxfCode.SoftPointerId)
                    Attach(transaction, leader, startDot, endDot, diameter);
                processed++;
            }
            return processed;
        }

        private static Polyline ReadOwnedDot(Transaction transaction, Polyline leader, ObjectId markerId)
        {
            Polyline dot = CalloutObjectAccess.Read<Polyline>(transaction, markerId, leader.Database);
            if (dot == null || dot.OwnerId != leader.OwnerId || dot.NumberOfVertices != 2 || !dot.Closed) return null;
            TypedValue[] owner = Read(transaction, dot, OwnerKey);
            return owner != null && owner.Length == 2 && VersionMatches(owner) &&
                owner[1].TypeCode == (int)DxfCode.SoftPointerId && Equals(owner[1].Value, leader.ObjectId) ? dot : null;
        }

        private static Point3d DotCenter(Polyline dot)
        {
            Point3d first = dot.GetPoint3dAt(0);
            return first + (dot.GetPoint3dAt(1) - first) * 0.5;
        }

        private static void MoveEndpointToDot(Polyline leader, int vertex, Polyline dot)
        {
            // SetPointAt expects the leader's plane coordinates. A single endpoint
            // cannot leave that plane, so a marker moved in Z is projected onto it.
            Point3d center = DotCenter(dot).TransformBy(Matrix3d.WorldToPlane(leader.Normal));
            var point = new Point2d(center.X, center.Y);
            if (leader.GetPoint2dAt(vertex).GetDistanceTo(point) <= PositionTolerance) return;
            if (!leader.IsWriteEnabled) leader.UpgradeOpen();
            leader.SetPointAt(vertex, point);
        }

        private static Polyline UpdateDot(Transaction transaction, Polyline leader, Polyline dot, Point3d endpoint, double diameter)
        {
            if (dot == null)
            {
                // COPY of only the leader can retain references to the original
                // markers. Never move those; create a pair owned by the copy.
                Polyline created = (Polyline)CalloutHelpers.CreateLeaderDot(endpoint, diameter, leader.Database);
                try
                {
                    created.SetPropertiesFrom(leader);
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(leader.OwnerId, OpenMode.ForWrite);
                    space.AppendEntity(created);
                    transaction.AddNewlyCreatedDBObject(created, true);
                    dot = created;
                    created = null;
                    SetOwner(transaction, dot, leader.ObjectId);
                }
                finally { created?.Dispose(); }
            }
            else if (!CalloutObjectAccess.IsLayerLocked(transaction, dot))
            {
                Point3d center = DotCenter(dot);
                if (center.DistanceTo(endpoint) > PositionTolerance)
                {
                    if (!dot.IsWriteEnabled) dot.UpgradeOpen();
                    dot.TransformBy(Matrix3d.Displacement(center.GetVectorTo(endpoint)));
                }
            }
            return dot;
        }

        private static void SetOwner(Transaction transaction, Polyline marker, ObjectId leaderId)
        {
            Write(transaction, marker, OwnerKey,
                new TypedValue((int)DxfCode.Int16, (short)1), new TypedValue((int)DxfCode.SoftPointerId, leaderId));
        }

        private static TypedValue[] Read(Transaction transaction, Entity owner, string key)
        {
            DBDictionary dictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, owner.ExtensionDictionary, owner.Database);
            if (dictionary == null || !dictionary.Contains(key)) return null;
            Xrecord record = CalloutObjectAccess.Read<Xrecord>(transaction, dictionary.GetAt(key), owner.Database);
            if (record == null) return null;
            using (ResultBuffer buffer = record.Data) return buffer?.AsArray();
        }

        private static void Write(Transaction transaction, Entity owner, string key, params TypedValue[] values)
        {
            if (owner.ExtensionDictionary.IsNull)
            {
                if (!owner.IsWriteEnabled) owner.UpgradeOpen();
                owner.CreateExtensionDictionary();
            }
            DBDictionary dictionary = (DBDictionary)transaction.GetObject(owner.ExtensionDictionary, OpenMode.ForWrite);
            using (ResultBuffer buffer = new ResultBuffer(values))
            {
                if (dictionary.Contains(key))
                {
                    Xrecord record = transaction.GetObject(dictionary.GetAt(key), OpenMode.ForWrite) as Xrecord;
                    if (record == null) throw new InvalidOperationException("Dữ liệu liên kết đầu nối không hợp lệ.");
                    record.Data = buffer;
                    record.XlateReferences = true;
                }
                else
                {
                    Xrecord record = new Xrecord { XlateReferences = true };
                    try
                    {
                        record.Data = buffer;
                        dictionary.SetAt(key, record);
                        transaction.AddNewlyCreatedDBObject(record, true);
                        record = null;
                    }
                    finally { record?.Dispose(); }
                }
            }
        }

        private static bool VersionMatches(TypedValue[] values) => values.Length > 0 &&
            values[0].TypeCode == (int)DxfCode.Int16 && Equals(values[0].Value, (short)1);
        private static bool IsMarkerPointer(TypedValue value) => value.TypeCode == (int)DxfCode.SoftPointerId ||
            value.TypeCode == (int)DxfCode.HardPointerId;
        private static bool IsUsable(ObjectId id, Database database) => CalloutObjectAccess.IsLive(id, database);
    }
}

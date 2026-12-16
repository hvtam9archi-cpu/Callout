using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Callout.Logic
{
    internal static class CalloutBubbleLeaderLinks
    {
        private const string Key = "TH_CALLOUT_BUBBLE_LEADER_V1";
        private const double Tolerance = 1.0e-6;
        private enum Role : short { Bubble, Leader, Dot }

        private sealed class Link
        {
            public ObjectId Bubble, Leader, Dot;

            public ObjectId EntityId(Role role) => role == Role.Bubble ? Bubble : role == Role.Leader ? Leader : Dot;
            public bool Matches(Link other) => other != null && Bubble == other.Bubble && Leader == other.Leader && Dot == other.Dot;
        }

        public static void Attach(Transaction transaction, BlockReference bubble, Polyline leader, Polyline dot)
        {
            var link = new Link { Bubble = bubble.ObjectId, Leader = leader.ObjectId, Dot = dot.ObjectId };
            Write(transaction, bubble, Role.Bubble, link);
            Write(transaction, leader, Role.Leader, link);
            Write(transaction, dot, Role.Dot, link);
        }

        public static bool TryAttach(Transaction transaction, BlockReference bubble, Polyline leader, Polyline dot, out string error)
        {
            error = null;
            if (bubble == null || !IsLeader(leader) || !IsDot(dot) || bubble.OwnerId != leader.OwnerId ||
                bubble.OwnerId != dot.OwnerId || !IsLayout(transaction, bubble))
                error = "Cần chọn bubble nguồn, polyline nối hở và chấm tròn hai đỉnh trong cùng không gian bản vẽ.";
            else if (CalloutObjectAccess.IsLayerLocked(transaction, bubble) || CalloutObjectAccess.IsLayerLocked(transaction, leader) ||
                CalloutObjectAccess.IsLayerLocked(transaction, dot))
                error = "Hãy mở khóa layer của bubble, đường nối và chấm tròn.";
            else if (HasActiveLink(transaction, bubble) || HasActiveLink(transaction, leader) || HasActiveLink(transaction, dot) ||
                CalloutLeaderLinks.HasLinkMetadata(transaction, leader) || CalloutLeaderLinks.HasLinkMetadata(transaction, dot))
                error = "Đối tượng đã có liên kết. Hãy tháo liên kết CT1 cũ hoặc chọn bộ đối tượng khác.";
            else if (DotCenter(dot).DistanceTo(leader.EndPoint) < DotCenter(dot).DistanceTo(leader.StartPoint))
                error = "Đường nối phải đi từ chấm tròn đến bubble. Dùng REVERSE nếu polyline đang ngược chiều.";
            else if (!TryReadRim(transaction, bubble, out Rim rim) || !rim.IsInPlane(leader.StartPoint, leader.Normal))
                error = "Bubble phải có vòng tròn ngoài đồng phẳng với đường nối.";
            else
            {
                Attach(transaction, bubble, leader, dot);
                UpdateGeometry(transaction, bubble, leader, dot, false);
                return true;
            }
            return false;
        }

        public static bool TryDetach(Transaction transaction, Entity selected, out string error)
        {
            error = null;
            Link link = Read(transaction, selected, out _);
            if (link == null)
            {
                error = "Đối tượng chưa có liên kết đường nối CT1.";
                return false;
            }
            var members = new List<Entity>();
            foreach (Role role in new[] { Role.Bubble, Role.Leader, Role.Dot })
            {
                var member = CalloutObjectAccess.Read<Entity>(transaction, link.EntityId(role), selected.Database);
                if (member == null || member.OwnerId != selected.OwnerId || !link.Matches(Read(transaction, member, out Role actual)) ||
                    role != actual) continue;
                if (CalloutObjectAccess.IsLayerLocked(transaction, member))
                {
                    error = "Hãy mở khóa layer của các đối tượng liên kết trước khi tháo.";
                    return false;
                }
                members.Add(member);
            }
            foreach (Entity member in members)
            {
                var dictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, member.ExtensionDictionary, member.Database);
                var record = FindRecord(transaction, dictionary, member.Database);
                if (!dictionary.IsWriteEnabled) dictionary.UpgradeOpen();
                if (!record.IsWriteEnabled) record.UpgradeOpen();
                dictionary.Remove(Key);
                record.Erase();
            }
            return true;
        }

        public static void SynchronizeChanged(Database database, Transaction transaction, IEnumerable<ObjectId> changedIds)
        {
            var changed = changedIds as HashSet<ObjectId> ?? new HashSet<ObjectId>(changedIds);
            var processed = new HashSet<ObjectId>();
            foreach (ObjectId id in changed)
            {
                var entity = CalloutObjectAccess.Read<Entity>(transaction, id, database);
                Link link = Read(transaction, entity, out Role role);
                if (link == null || processed.Contains(link.Leader) ||
                    !TryGetMembers(transaction, database, link, out BlockReference bubble, out Polyline leader, out Polyline dot) ||
                    (role == Role.Dot && dot == null)) continue;
                processed.Add(leader.ObjectId);
                // A grip edit or MOVE of the leader takes precedence when both objects changed together.
                bool dotMoved = dot != null && changed.Contains(dot.ObjectId) && !changed.Contains(leader.ObjectId);
                UpdateGeometry(transaction, bubble, leader, dot, dotMoved);
            }
        }

        public static void SynchronizeBubble(Transaction transaction, BlockReference bubble)
        {
            Link link = Read(transaction, bubble, out Role role);
            if (link != null && role == Role.Bubble &&
                TryGetMembers(transaction, bubble.Database, link, out _, out Polyline leader, out Polyline dot))
                UpdateGeometry(transaction, bubble, leader, dot, false);
        }

        private static bool HasActiveLink(Transaction transaction, Entity entity)
        {
            Link link = Read(transaction, entity, out Role role);
            return link != null && TryGetMembers(transaction, entity.Database, link, out _, out _, out Polyline dot) &&
                (role != Role.Dot || dot != null);
        }

        private static bool TryGetMembers(Transaction transaction, Database database, Link link,
            out BlockReference bubble, out Polyline leader, out Polyline dot)
        {
            bubble = CalloutObjectAccess.Read<BlockReference>(transaction, link.Bubble, database);
            leader = CalloutObjectAccess.Read<Polyline>(transaction, link.Leader, database);
            dot = null;
            if (bubble == null || !IsLeader(leader) || bubble.OwnerId != leader.OwnerId || !IsLayout(transaction, bubble) ||
                !link.Matches(Read(transaction, bubble, out Role bubbleRole)) || bubbleRole != Role.Bubble ||
                !link.Matches(Read(transaction, leader, out Role leaderRole)) || leaderRole != Role.Leader) return false;

            var candidate = CalloutObjectAccess.Read<Polyline>(transaction, link.Dot, database);
            if (IsDot(candidate) && candidate.OwnerId == leader.OwnerId &&
                link.Matches(Read(transaction, candidate, out Role dotRole)) && dotRole == Role.Dot) dot = candidate;
            // An erased dot stays erased. The remaining reciprocal bubble and leader still work.
            return true;
        }

        private static void UpdateGeometry(Transaction transaction, BlockReference bubble, Polyline leader, Polyline dot, bool dotMoved)
        {
            if (CalloutObjectAccess.IsLayerLocked(transaction, leader)) return;
            Matrix3d worldToPlane = Matrix3d.WorldToPlane(leader.Normal);
            Point3d anchor = leader.StartPoint;
            Point3d dotCenter = dot == null ? anchor : DotCenter(dot);
            if (dotMoved)
            {
                Point3d inPlane = dotCenter.TransformBy(worldToPlane);
                SetVertex(leader, 0, new Point2d(inPlane.X, inPlane.Y));
                anchor = leader.StartPoint;
            }
            if (dot != null && dotCenter.DistanceTo(anchor) > Tolerance && !CalloutObjectAccess.IsLayerLocked(transaction, dot))
            {
                if (!dot.IsWriteEnabled) dot.UpgradeOpen();
                dot.TransformBy(Matrix3d.Displacement(anchor - dotCenter));
            }
            int last = leader.NumberOfVertices - 1;
            Point3d approach = leader.GetPoint3dAt(last - 1);
            if (TryGetEndpoint(transaction, bubble, approach, leader.EndPoint, leader.Normal, out Point3d end))
            {
                Point3d local = end.TransformBy(worldToPlane);
                SetVertex(leader, last, new Point2d(local.X, local.Y));
            }
        }

        private static void SetVertex(Polyline leader, int index, Point2d point)
        {
            if (leader.GetPoint2dAt(index).GetDistanceTo(point) <= Tolerance) return;
            if (!leader.IsWriteEnabled) leader.UpgradeOpen();
            leader.SetPointAt(index, point);
        }

        // Intersect the direction from the bubble center to the preceding vertex
        // with the actual circular rim transformed by this block reference.
        public static bool TryGetEndpoint(Transaction transaction, BlockReference bubble, Point3d approach,
            Point3d previousEnd, Vector3d planeNormal, out Point3d end)
        {
            end = default;
            if (!TryReadRim(transaction, bubble, out Rim rim) || !rim.IsInPlane(approach, planeNormal)) return false;
            Vector3d ray = approach - rim.Center;
            if (ray.Length <= Tolerance) ray = previousEnd - rim.Center;
            if (ray.Length <= Tolerance) ray = rim.XAxis;
            double xx = rim.XAxis.DotProduct(rim.XAxis), xy = rim.XAxis.DotProduct(rim.YAxis), yy = rim.YAxis.DotProduct(rim.YAxis);
            double determinant = xx * yy - xy * xy;
            if (!(determinant > 0)) return false;
            double rx = ray.DotProduct(rim.XAxis), ry = ray.DotProduct(rim.YAxis);
            double x = (rx * yy - ry * xy) / determinant, y = (ry * xx - rx * xy) / determinant;
            double length = Math.Sqrt(x * x + y * y);
            if (!(length > 0) || double.IsInfinity(length)) return false;
            end = rim.Center + rim.XAxis * (x / length) + rim.YAxis * (y / length);
            return true;
        }

        private struct Rim
        {
            public Point3d Center;
            public Vector3d XAxis, YAxis;

            public bool IsInPlane(Point3d point, Vector3d normal) =>
                Math.Abs(normal.DotProduct(Center - point)) <= Tolerance &&
                Math.Abs(normal.DotProduct(XAxis)) <= Tolerance && Math.Abs(normal.DotProduct(YAxis)) <= Tolerance;
        }

        private static bool TryReadRim(Transaction transaction, BlockReference bubble, out Rim rim)
        {
            rim = default;
            var definition = CalloutObjectAccess.Read<BlockTableRecord>(transaction, bubble.BlockTableRecord, bubble.Database);
            if (definition == null) return false;
            Circle outer = null;
            foreach (ObjectId id in definition)
            {
                if (!CalloutObjectAccess.IsClass(id, bubble.Database, CalloutObjectAccess.CircleClass)) continue;
                var circle = CalloutObjectAccess.Read<Circle>(transaction, id, bubble.Database);
                if (circle == null || !circle.Visible || Math.Abs(circle.Normal.DotProduct(Vector3d.ZAxis)) < 1 - Tolerance ||
                    circle.Center.DistanceTo(definition.Origin) > Tolerance || (outer != null && circle.Radius <= outer.Radius)) continue;
                outer = circle;
            }
            if (outer == null) return false;
            Matrix3d transform = bubble.BlockTransform;
            rim = new Rim { Center = outer.Center.TransformBy(transform),
                XAxis = (Vector3d.XAxis * outer.Radius).TransformBy(transform),
                YAxis = (Vector3d.YAxis * outer.Radius).TransformBy(transform) };
            return true;
        }

        private static bool IsLayout(Transaction transaction, Entity entity) =>
            CalloutObjectAccess.Read<BlockTableRecord>(transaction, entity.OwnerId, entity.Database)?.IsLayout == true;
        private static bool IsLeader(Polyline polyline) => polyline != null && !polyline.Closed && polyline.NumberOfVertices >= 2;
        private static bool IsDot(Polyline polyline) => polyline != null && polyline.Closed && polyline.NumberOfVertices == 2;
        private static Point3d DotCenter(Polyline dot)
        {
            Point3d first = dot.GetPoint3dAt(0);
            return first + (dot.GetPoint3dAt(1) - first) * 0.5;
        }

        private static Link Read(Transaction transaction, Entity owner, out Role role)
        {
            role = default;
            if (owner == null || owner.ExtensionDictionary.IsNull) return null;
            var dictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, owner.ExtensionDictionary, owner.Database);
            Xrecord record = FindRecord(transaction, dictionary, owner.Database);
            if (record == null) return null;
            using (ResultBuffer data = record.Data)
            {
                TypedValue[] values = data?.AsArray();
                if (values == null || values.Length != 5 || values[0].TypeCode != (int)DxfCode.Int16 ||
                    !Equals(values[0].Value, (short)1) || values[1].TypeCode != (int)DxfCode.Int16 ||
                    !(values[1].Value is short kind) || kind < (short)Role.Bubble || kind > (short)Role.Dot ||
                    !TryReadId(values[2], out ObjectId bubble) || !TryReadId(values[3], out ObjectId leader) ||
                    !TryReadId(values[4], out ObjectId dot)) return null;
                role = (Role)kind;
                var link = new Link { Bubble = bubble, Leader = leader, Dot = dot };
                // Deep-cloning only one member can leave pointers back to the source group.
                return link.EntityId(role) == owner.ObjectId ? link : null;
            }
        }

        private static bool TryReadId(TypedValue value, out ObjectId id)
        {
            id = ObjectId.Null;
            if (value.TypeCode != (int)DxfCode.SoftPointerId || !(value.Value is ObjectId pointer)) return false;
            id = pointer;
            return true;
        }

        private static Xrecord FindRecord(Transaction transaction, DBDictionary dictionary, Database database) =>
            dictionary != null && dictionary.Contains(Key) ? CalloutObjectAccess.Read<Xrecord>(transaction, dictionary.GetAt(Key), database) : null;

        private static void Write(Transaction transaction, Entity owner, Role role, Link link)
        {
            if (owner.ExtensionDictionary.IsNull)
            {
                if (!owner.IsWriteEnabled) owner.UpgradeOpen();
                owner.CreateExtensionDictionary();
            }
            var dictionary = (DBDictionary)transaction.GetObject(owner.ExtensionDictionary, OpenMode.ForRead);
            Xrecord record = FindRecord(transaction, dictionary, owner.Database);
            using (var data = new ResultBuffer(new TypedValue((int)DxfCode.Int16, (short)1),
                new TypedValue((int)DxfCode.Int16, (short)role), new TypedValue((int)DxfCode.SoftPointerId, link.Bubble),
                new TypedValue((int)DxfCode.SoftPointerId, link.Leader), new TypedValue((int)DxfCode.SoftPointerId, link.Dot)))
            {
                if (record != null)
                {
                    if (!record.IsWriteEnabled) record.UpgradeOpen();
                    record.Data = data;
                    record.XlateReferences = true;
                    return;
                }
                using (var created = new Xrecord { XlateReferences = true, Data = data })
                {
                    if (!dictionary.IsWriteEnabled) dictionary.UpgradeOpen();
                    dictionary.SetAt(Key, created);
                    transaction.AddNewlyCreatedDBObject(created, true);
                }
            }
        }
    }
}

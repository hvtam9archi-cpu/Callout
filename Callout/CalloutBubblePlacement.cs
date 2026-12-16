using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Callout.Services;

namespace Callout.Logic
{
    internal static class CalloutBubblePlacement
    {
        private sealed class Box
        {
            public double Left, Right, Bottom, Top;
        }

        public static void Place(BlockReference bubble, Curve boundary, double scale, ObjectId layer,
            BlockTableRecord space, Transaction tr)
        {
            var boxes = new List<Box>();
            var active = new HashSet<ObjectId>();
            foreach (ObjectId id in space)
            {
                if (id == bubble.ObjectId || id.IsErased) continue;
                ReadEntity(tr.GetObject(id, OpenMode.ForRead) as Entity, Matrix3d.Identity, tr, active, boxes);
            }
            // Include the actual attributes, including a long detail number or a customized bubble block.
            double halfX = 6 * scale, halfY = 6 * scale;
            try
            {
                Extents3d ext = bubble.GeometricExtents;
                halfX = Math.Max(halfX, Math.Max(Math.Abs(ext.MinPoint.X - bubble.Position.X), Math.Abs(ext.MaxPoint.X - bubble.Position.X)));
                halfY = Math.Max(halfY, Math.Max(Math.Abs(ext.MinPoint.Y - bubble.Position.Y), Math.Abs(ext.MaxPoint.Y - bubble.Position.Y)));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NullExtents) { }
            foreach (ObjectId id in bubble.AttributeCollection)
            {
                var attribute = (AttributeReference)tr.GetObject(id, OpenMode.ForWrite);
                if (attribute.Invisible || string.IsNullOrWhiteSpace(attribute.TextString)) continue;
                attribute.AdjustAlignment(space.Database);
                Extents3d bounds = attribute.GeometricExtents;
                halfX = Math.Max(halfX, Math.Max(Math.Abs(bounds.MinPoint.X - bubble.Position.X), Math.Abs(bounds.MaxPoint.X - bubble.Position.X)));
                halfY = Math.Max(halfY, Math.Max(Math.Abs(bounds.MinPoint.Y - bubble.Position.Y), Math.Abs(bounds.MaxPoint.Y - bubble.Position.Y)));
            }
            Point3d center = FindPosition(boundary.GeometricExtents, boxes, halfX + 2 * scale, halfY + 2 * scale, scale);
            Matrix3d move = Matrix3d.Displacement(bubble.Position.GetVectorTo(center));
            // TransformBy moves the attached attributes with this resident block reference.
            bubble.TransformBy(move);
            foreach (ObjectId id in bubble.AttributeCollection)
                ((AttributeReference)tr.GetObject(id, OpenMode.ForWrite)).AdjustAlignment(space.Database);

            Point3d anchor = boundary.GetClosestPointTo(center, false);
            Vector3d direction = center - anchor;
            if (direction.Length <= 6 * scale) throw new InvalidOperationException("Không đủ chỗ nối bubble với khung trích.");
            bool hasRim = CalloutBubbleLeaderLinks.TryGetEndpoint(tr, bubble, anchor, anchor, Vector3d.ZAxis, out Point3d end);
            if (!hasRim) end = center - direction.GetNormal() * (6 * scale);
            using (var leader = new Polyline(2))
            using (var dot = (Polyline)CalloutHelpers.CreateLeaderDot(anchor, 2 * scale, space.Database))
            {
                leader.SetDatabaseDefaults(space.Database);
                leader.Elevation = center.Z;
                leader.LayerId = layer;
                leader.AddVertexAt(0, new Point2d(anchor.X, anchor.Y), 0, 0, 0);
                leader.AddVertexAt(1, new Point2d(end.X, end.Y), 0, 0, 0);
                space.AppendEntity(leader);
                tr.AddNewlyCreatedDBObject(leader, true);
                dot.LayerId = layer;
                space.AppendEntity(dot);
                tr.AddNewlyCreatedDBObject(dot, true);
                if (hasRim) CalloutBubbleLeaderLinks.Attach(tr, bubble, leader, dot);
            }
        }

        private static Point3d FindPosition(Extents3d frame, List<Box> boxes, double halfX, double halfY, double scale)
        {
            double left = frame.MinPoint.X, right = frame.MaxPoint.X, bottom = frame.MinPoint.Y, top = frame.MaxPoint.Y;
            double midX = (left + right) / 2, midY = (bottom + top) / 2;
            double z = frame.MinPoint.Z;
            // Try the nearest ring first; all choices clear the extraction boundary itself.
            for (int ring = 0; ring < 80; ring++)
            {
                double gap = (4 + ring * 6) * scale;
                double x1 = left - halfX - gap, x2 = right + halfX + gap;
                double y1 = bottom - halfY - gap, y2 = top + halfY + gap;
                var candidates = new[] {
                    new Point3d(x2, y2, z), new Point3d(x2, midY, z), new Point3d(midX, y2, z),
                    new Point3d(x1, y2, z), new Point3d(x1, midY, z), new Point3d(x1, y1, z),
                    new Point3d(midX, y1, z), new Point3d(x2, y1, z)
                };
                foreach (Point3d candidate in candidates)
                    if (Clear(candidate, halfX, halfY, boxes)) return candidate;
            }
            // A crowded sheet still has a guaranteed free position outside the finite occupied extents.
            double outsideX = Math.Max(right, boxes.Count == 0 ? right : boxes.Max(b => b.Right)) + halfX + 4 * scale;
            return new Point3d(outsideX, top + halfY + 4 * scale, z);
        }

        private static bool Clear(Point3d p, double halfX, double halfY, List<Box> boxes) => !boxes.Any(b =>
            p.X + halfX >= b.Left && p.X - halfX <= b.Right && p.Y + halfY >= b.Bottom && p.Y - halfY <= b.Top);

        private static void ReadEntity(Entity entity, Matrix3d matrix, Transaction tr, HashSet<ObjectId> active, List<Box> boxes)
        {
            if (!CalloutDimensionService.IsVisible(entity, tr)) return;
            if (entity is AttributeDefinition definition && (!definition.Constant || definition.Invisible)) return;
            if (entity is BlockReference block && active.Add(block.BlockTableRecord))
            {
                try
                {
                    foreach (ObjectId child in (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead))
                        if (!child.IsErased) ReadEntity(tr.GetObject(child, OpenMode.ForRead) as Entity,
                            matrix * block.BlockTransform, tr, active, boxes);
                    foreach (ObjectId child in block.AttributeCollection)
                    {
                        var attribute = (AttributeReference)tr.GetObject(child, OpenMode.ForRead);
                        if (!attribute.Invisible) AddBounds(attribute, matrix, boxes);
                    }
                }
                finally { active.Remove(block.BlockTableRecord); }
                return;
            }
            if (entity is Polyline || entity is Polyline2d)
            {
                // Avoid treating the empty interior of a large closed outline as occupied.
                var pieces = new DBObjectCollection();
                try
                {
                    entity.Explode(pieces);
                    foreach (DBObject piece in pieces) if (piece is Entity segment) AddBounds(segment, matrix, boxes);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { AddBounds(entity, matrix, boxes); }
                finally { foreach (DBObject piece in pieces) piece.Dispose(); }
                return;
            }
            AddBounds(entity, matrix, boxes);
        }

        private static void AddBounds(Entity entity, Matrix3d matrix, List<Box> boxes)
        {
            try
            {
                Extents3d ext = entity.GeometricExtents;
                ext.TransformBy(matrix);
                boxes.Add(new Box { Left = ext.MinPoint.X, Right = ext.MaxPoint.X, Bottom = ext.MinPoint.Y, Top = ext.MaxPoint.Y });
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) when
                (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NullExtents ||
                 ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.InvalidExtents) { }
        }
    }
}

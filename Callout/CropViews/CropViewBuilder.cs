using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using Callout.Logic;

namespace Callout.CropViews
{
    // Prepare an entirely new pair of definitions in the caller's transaction. Only Publish
    // changes an existing insert. Cancelling a jig or failing any step rolls back both definitions.
    internal sealed class CropViewBuilder
    {
        internal const string BoundaryLayer = "TH-CROPVIEW-NOPLOT";
        private readonly Database db;
        private readonly Transaction tr;
        private readonly CropViewSettings settings;
        private readonly CropViewScan scan;
        private readonly List<KeyValuePair<Extents3d, string>> labels = new List<KeyValuePair<Extents3d, string>>();
        public BlockTableRecord Definition { get; private set; }

        public CropViewBuilder(Database db, Transaction tr, CropViewSettings settings, CropViewScan scan)
        {
            this.db = db;
            this.tr = tr;
            this.settings = settings;
            this.scan = scan;
        }

        public void Prepare()
        {
            settings.Validate(db);
            if (scan.Empty) throw new InvalidOperationException("Không có đối tượng phù hợp. Kiểm tra vùng nguồn và CROPVIEWSETUP.");
            // Source coordinates are retained in both definitions, including the hatch origin.
            // Only the origin of the outer block moves the result to the requested lower left.
            Definition = NewDefinition(settings.Box.Origin);
            if (scan.Geometry.Count != 0) BuildGeometry();
            foreach (var axis in scan.Axes)
            {
                var copy = (Curve)axis.Source.Clone();
                Append(Definition, copy);
                if (copy is Line line)
                {
                    line.StartPoint = axis.Start;
                    line.EndPoint = axis.End;
                }
                else
                {
                    var polyline = (Polyline)copy;
                    polyline.SetPointAt(0, new Point2d(axis.Start.X, axis.Start.Y));
                    polyline.SetPointAt(1, new Point2d(axis.End.X, axis.End.Y));
                }
                if (axis.First != null) AddSymbol(axis.First, axis.FirstCenter);
                if (axis.Last != null) AddSymbol(axis.Last, axis.LastCenter);
            }
            foreach (var note in scan.Notes)
            {
                var copy = (Entity)note.Clone();
                Append(Definition, copy);
                MakeStatic(copy);
                Point3d anchor = CropViewScan.Anchor(note);
                var transform = Matrix3d.Scaling(settings.Factor, anchor);
                if (settings.NoteOffsets.TryGetValue(note.Handle.ToString(), out double[] offset))
                    transform = Matrix3d.Displacement(new Vector3d(offset[0], offset[1], 0) * settings.TargetScale) * transform;
                copy.TransformBy(transform);
                if (copy is DBText text) text.AdjustAlignment(db);
                if (copy.Bounds is Extents3d bounds)
                {
                    string label = "Chữ #" + note.Handle;
                    if (!settings.Box.Contains(bounds.MinPoint) || !settings.Box.Contains(bounds.MaxPoint))
                        scan.Warnings.Add($"{label} vượt biên tại ({anchor.X:0.##}, {anchor.Y:0.##}).");
                    labels.Add(new KeyValuePair<Extents3d, string>(bounds, label));
                }
            }
            CheckOverlaps();
            if (settings.Boundary)
            {
                var outline = settings.Box.Outline();
                Append(Definition, outline);
                outline.LayerId = GetBoundaryLayer();
            }
        }

        private void BuildGeometry()
        {
            var geometry = NewDefinition(Point3d.Origin);
            var nested = new BlockReference(Point3d.Origin, geometry.ObjectId);
            Append(Definition, nested);
            nested.LayerId = db.LayerZero;
            // Clone the selection together so AutoCAD translates persistent reactors on
            // associative hatch loops and their boundaries before we detach the copies.
            using (var mapping = new IdMapping())
            {
                var ids = new ObjectIdCollection(scan.Geometry.Select(e => e.ObjectId).ToArray());
                db.DeepCloneObjects(ids, geometry.ObjectId, mapping, false);
                var behind = new ObjectIdCollection();
                foreach (var e in scan.Geometry)
                {
                    var pair = mapping.Lookup(e.ObjectId);
                    if (!pair.IsCloned || pair.Value.IsNull || pair.Value == e.ObjectId)
                        throw new InvalidOperationException($"Không sao chép được hình học #{e.Handle}.");
                    if (!(e is Hatch)) continue;
                    var hatch = (Hatch)tr.GetObject(pair.Value, OpenMode.ForWrite, false, true);
                    if (hatch.Associative) hatch.Associative = false;
                    behind.Add(pair.Value);
                }
                if (behind.Count != 0)
                    ((DrawOrderTable)tr.GetObject(geometry.DrawOrderTableId, OpenMode.ForWrite)).MoveToBottom(behind);
            }
            nested.CreateExtensionDictionary();
            var extension = (DBDictionary)tr.GetObject(nested.ExtensionDictionary, OpenMode.ForWrite);
            var filters = new DBDictionary();
            extension.SetAt("ACAD_FILTER", filters);
            tr.AddNewlyCreatedDBObject(filters, true);
            // The nested insert is identity. Give AutoCAD a complete filter before attaching it
            // to ACAD_FILTER so it never evaluates an empty clipping volume.
            var box = settings.Box;
            var points = new Point2dCollection {
                new Point2d(box.Left, box.Bottom), new Point2d(box.Right, box.Bottom),
                new Point2d(box.Right, box.Top), new Point2d(box.Left, box.Top)
            };
            var filter = new SpatialFilter
            {
                Definition = new SpatialFilterDefinition(points, Vector3d.ZAxis, 0, 1e300, 1e300, true)
            };
            filters.SetAt("SPATIAL", filter);
            tr.AddNewlyCreatedDBObject(filter, true);
            if (!filter.Definition.Enabled || filter.Inverted || filter.Definition.GetPoints().Count < 2 ||
                !CalloutCropStorage.EnsureCloneable(tr, nested, out _))
                throw new InvalidOperationException("Không thể cắt khối hình học.");
        }

        private BlockTableRecord NewDefinition(Point3d origin)
        {
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
            var definition = new BlockTableRecord { Name = "*U", Origin = origin };
            table.Add(definition);
            tr.AddNewlyCreatedDBObject(definition, true);
            return definition;
        }

        private void Append(BlockTableRecord owner, Entity entity)
        {
            try
            {
                owner.AppendEntity(entity);
                tr.AddNewlyCreatedDBObject(entity, true);
            }
            catch { entity.Dispose(); throw; }
        }

        private BlockReference CloneBlock(BlockReference source, BlockTableRecord owner)
        {
            using (var mapping = new IdMapping())
            {
                db.DeepCloneObjects(new ObjectIdCollection { source.ObjectId }, owner.ObjectId, mapping, false);
                var pair = mapping.Lookup(source.ObjectId);
                if (!pair.IsCloned || pair.Value.IsNull || pair.Value == source.ObjectId)
                    throw new InvalidOperationException($"Không sao chép được block #{source.Handle}.");
                return (BlockReference)tr.GetObject(pair.Value, OpenMode.ForWrite, false, true);
            }
        }

        private void MakeStatic(Entity copy)
        {
            if (copy.Annotative != AnnotativeStates.True) return;
            copy.Annotative = AnnotativeStates.False;
            const string warning = "Có đối tượng Annotative. Kiểm tra cỡ của bản sao tĩnh theo biểu diễn đang hiển thị ở nguồn.";
            if (!scan.Warnings.Contains(warning)) scan.Warnings.Add(warning);
        }

        private void AddSymbol(GridSymbol head, Point3d center)
        {
            var block = CloneBlock(head.Block, Definition);
            MakeStatic(block);
            block.TransformBy(Matrix3d.Displacement(center - head.Center) * Matrix3d.Scaling(settings.Factor, head.Center));
            Vector3d size = new Vector3d(1, 1, 0) * (head.Radius * settings.Factor);
            var bounds = new Extents3d(center - size, center + size);
            if (block.Bounds is Extents3d actual) bounds.AddExtents(actual);
            labels.Add(new KeyValuePair<Extents3d, string>(bounds, $"Trục {head.Code ?? "?"} #{head.Block.Handle}"));
        }

        private void CheckOverlaps()
        {
            labels.Sort((a, b) => a.Key.MinPoint.X.CompareTo(b.Key.MinPoint.X));
            for (int i = 0; i < labels.Count; i++)
            {
                var a = labels[i];
                for (int j = i + 1; j < labels.Count && labels[j].Key.MinPoint.X < a.Key.MaxPoint.X; j++)
                {
                    var b = labels[j];
                    if (a.Key.MinPoint.Y < b.Key.MaxPoint.Y && b.Key.MinPoint.Y < a.Key.MaxPoint.Y)
                        scan.Warnings.Add($"{a.Value} có thể chồng lên {b.Value}.");
                }
            }
        }

        private ObjectId GetBoundaryLayer()
        {
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (layers.Has(BoundaryLayer))
            {
                var layer = (LayerTableRecord)tr.GetObject(layers[BoundaryLayer], OpenMode.ForRead);
                if (layer.IsPlottable) throw new InvalidOperationException($"Layer {BoundaryLayer} đã có và đang bật in.");
                return layer.ObjectId;
            }
            layers.UpgradeOpen();
            var created = new LayerTableRecord { Name = BoundaryLayer, IsPlottable = false };
            layers.Add(created);
            tr.AddNewlyCreatedDBObject(created, true);
            return created.ObjectId;
        }

        public BlockReference Publish(Point3d position, BlockReference existing = null)
        {
            if (Definition == null) throw new InvalidOperationException("Thiếu định nghĩa Crop View.");
            if (existing == null)
            {
                existing = new BlockReference(position, Definition.ObjectId);
                var model = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                Append(model, existing);
                existing.LayerId = db.Clayer;
            }
            else
            {
                if (!CropViewStorage.IsView(tr, existing) || CalloutObjectAccess.IsLayerLocked(tr, existing))
                    throw new InvalidOperationException("Crop View không hợp lệ hoặc nằm trên layer khóa.");
                if (!existing.ScaleFactors.IsEqualTo(new Scale3d(1)))
                    throw new InvalidOperationException("Hệ số chèn của Crop View phải bằng 1. Dùng CROPVIEWEDIT để đổi tỷ lệ.");
                ObjectId previous = existing.BlockTableRecord;
                if (!existing.IsWriteEnabled) existing.UpgradeOpen();
                existing.BlockTableRecord = Definition.ObjectId;
                existing.Position = position;
                existing.RecordGraphicsModified(true);
                Retire(previous);
            }
            CropViewStorage.WriteView(tr, existing, settings);
            return existing;
        }

        private void Retire(ObjectId previous)
        {
            // A native COPY can still use the old pair. Only retire unreferenced anonymous definitions.
            var old = (BlockTableRecord)tr.GetObject(previous, OpenMode.ForRead);
            if (!old.IsAnonymous || !Unused(previous)) return;
            var children = new List<ObjectId>();
            foreach (ObjectId id in old)
            {
                if (tr.GetObject(id, OpenMode.ForRead) is BlockReference block &&
                    !CalloutCropStorage.GetSpatialFilterId(tr, block).IsNull) children.Add(block.BlockTableRecord);
            }
            old.UpgradeOpen();
            old.Erase();
            foreach (ObjectId id in children.Distinct())
            {
                var child = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (!child.IsAnonymous || !Unused(id)) continue;
                child.UpgradeOpen();
                child.Erase();
            }
        }

        private bool Unused(ObjectId id)
        {
            var ids = new ObjectIdCollection { id };
            db.Purge(ids);
            return ids.Count == 1;
        }
    }
}

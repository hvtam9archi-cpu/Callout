using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.Logic;

namespace Callout.Services
{
    // Each document discovers its layout entities once per CT2 configuration.
    // Later commands collect only candidate IDs and revisit those records.
    internal sealed class CalloutPositionalUpdates
    {
        private readonly HashSet<ObjectId> _changed = new HashSet<ObjectId>();
        private readonly HashSet<ObjectId> _undoChanges = new HashSet<ObjectId>();
        private readonly HashSet<ObjectId> _frames = new HashSet<ObjectId>();
        private readonly Dictionary<ObjectId, (ObjectId Source, CalloutBubblePair Pair)> _titles =
            new Dictionary<ObjectId, (ObjectId Source, CalloutBubblePair Pair)>();
        private readonly HashSet<ObjectId> _sourceBubbles = new HashSet<ObjectId>();
        private string _name, _sheetTag, _scaleTag;
        private bool _discover = true;

        public static bool IsConfigured => !string.IsNullOrEmpty(CalloutConfig.TitleBlockName) &&
            !string.IsNullOrEmpty(CalloutConfig.SheetNumberTag);

        public bool HasWork => IsConfigured && (_discover || _changed.Count != 0 ||
            _name != CalloutConfig.TitleBlockName || _sheetTag != CalloutConfig.SheetNumberTag || _scaleTag != CalloutConfig.ScaleTag);

        public void Refresh() => _discover = true;

        public void DeferUndoChanges()
        {
            _undoChanges.UnionWith(_changed);
            _changed.Clear();
        }

        public void Queue(DBObject obj, bool erased = false)
        {
            if (!IsConfigured || obj.ObjectId.IsNull) return;
            if (obj is BlockReference block)
            {
                if (_frames.Contains(block.ObjectId) || _titles.ContainsKey(block.ObjectId) || _sourceBubbles.Contains(block.ObjectId) ||
                    (!erased && (!block.ExtensionDictionary.IsNull || block.IsDynamicBlock || Matches(block.Name, CalloutConfig.TitleBlockName))))
                    _changed.Add(block.ObjectId);
            }
            else if (obj is AttributeReference attribute &&
                (_frames.Contains(attribute.OwnerId) || _titles.ContainsKey(attribute.OwnerId) || _sourceBubbles.Contains(attribute.OwnerId)))
                _changed.Add(attribute.OwnerId);
            else if (obj is DBDictionary && _titles.ContainsKey(obj.OwnerId))
                _changed.Add(obj.OwnerId);
            else if (obj is Xrecord)
                _changed.Add(obj.OwnerId); // A mapping can be attached after its block append notification.
        }

        public void Process(Database database, Transaction transaction)
        {
            bool discover = _discover || _name != CalloutConfig.TitleBlockName ||
                _sheetTag != CalloutConfig.SheetNumberTag || _scaleTag != CalloutConfig.ScaleTag;
            bool relevant = discover;
            if (discover)
            {
                _name = CalloutConfig.TitleBlockName;
                _sheetTag = CalloutConfig.SheetNumberTag;
                _scaleTag = CalloutConfig.ScaleTag;
                _frames.Clear();
                _titles.Clear();
                _sourceBubbles.Clear();
                var table = CalloutObjectAccess.Read<BlockTable>(transaction, database.BlockTableId, database);
                foreach (ObjectId spaceId in table)
                {
                    var space = CalloutObjectAccess.Read<BlockTableRecord>(transaction, spaceId, database);
                    if (space == null || !space.IsLayout) continue;
                    foreach (ObjectId id in space)
                        if (CalloutObjectAccess.IsClass(id, database, CalloutObjectAccess.BlockReferenceClass))
                            RefreshBlock(database, transaction, id, true);
                }
                _discover = false;
            }
            else
            {
                // Undo/Redo restores native values without writing. Reconcile any
                // changed index entries the next time there is real work to do.
                foreach (ObjectId candidate in _undoChanges)
                    RefreshBlock(database, transaction, ResolveCandidate(database, transaction, candidate), false);
                foreach (ObjectId candidate in _changed)
                    relevant |= RefreshBlock(database, transaction, ResolveCandidate(database, transaction, candidate), false);
            }
            _undoChanges.Clear();
            _changed.Clear();
            if (!relevant) return;
            _sourceBubbles.Clear();
            foreach (var entry in _titles.Values)
                if (!entry.Pair.SourceBubbleId.IsNull) _sourceBubbles.Add(entry.Pair.SourceBubbleId);
            if (_titles.Count == 0 || _frames.Count == 0) return;

            var framesBySpace = ReadFrames(database, transaction);
            foreach (var entry in _titles.Values)
            {
                if (!CalloutObjectAccess.IsLive(entry.Source, database)) continue;
                CalloutBubblePair pair = entry.Pair;
                var title = CalloutObjectAccess.Read<BlockReference>(transaction, pair.TitleBubbleId, database);
                var source = CalloutObjectAccess.Read<BlockReference>(transaction, pair.SourceBubbleId, database);
                var targetFrame = FindFrame(title, framesBySpace);
                if (targetFrame != null)
                {
                    UpdateSheet(transaction, title, targetFrame.Item2);
                    UpdateSheet(transaction, source, targetFrame.Item2);
                    UpdateScale(transaction, title, targetFrame.Item3);
                }
                var sourceFrame = FindFrame(source, framesBySpace);
                if (sourceFrame != null) UpdateScale(transaction, source, sourceFrame.Item3);
            }
        }

        private static ObjectId ResolveCandidate(Database database, Transaction transaction, ObjectId id)
        {
            var dictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, id, database);
            return dictionary == null ? id : dictionary.OwnerId;
        }

        private bool RefreshBlock(Database database, Transaction transaction, ObjectId id, bool ownerIsLayout)
        {
            bool changed = _frames.Remove(id);
            changed |= _titles.Remove(id) || _sourceBubbles.Contains(id);
            var block = CalloutObjectAccess.Read<BlockReference>(transaction, id, database);
            if (block == null || (!ownerIsLayout &&
                CalloutObjectAccess.Read<BlockTableRecord>(transaction, block.OwnerId, database)?.IsLayout != true)) return changed;
            if (Matches(CalloutHelpers.GetEffectiveBlockName(transaction, block), _name))
            {
                _frames.Add(id);
                changed = true;
            }
            if (CalloutMappingRepository.TryRead(transaction, block, out ObjectId source, out CalloutBubblePair pair))
            {
                _titles[id] = (source, pair);
                changed = true;
            }
            return changed;
        }

        private Dictionary<ObjectId, List<Tuple<Extents3d, string, double?>>> ReadFrames(Database database, Transaction transaction)
        {
            var framesBySpace = new Dictionary<ObjectId, List<Tuple<Extents3d, string, double?>>>();
            // Object handles preserve a stable result when frames overlap.
            foreach (ObjectId id in _frames.OrderBy(id => id.Handle.Value))
            {
                var frame = CalloutObjectAccess.Read<BlockReference>(transaction, id, database);
                if (frame == null) continue;
                try
                {
                    Extents3d extents = frame.GeometricExtents;
                    string sheet = CalloutHelpers.GetAttributeValue(transaction, frame, _sheetTag);
                    double? scale = CalloutHelpers.TryParseScale(CalloutHelpers.GetAttributeValue(transaction, frame, _scaleTag),
                        out double value) ? value : (double?)null;
                    if (!framesBySpace.TryGetValue(frame.OwnerId, out var list))
                        framesBySpace[frame.OwnerId] = list = new List<Tuple<Extents3d, string, double?>>();
                    list.Add(Tuple.Create(extents, sheet, scale));
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus == ErrorStatus.NullExtents || ex.ErrorStatus == ErrorStatus.InvalidExtents) { }
            }
            return framesBySpace;
        }

        private static Tuple<Extents3d, string, double?> FindFrame(BlockReference block,
            Dictionary<ObjectId, List<Tuple<Extents3d, string, double?>>> framesBySpace)
        {
            if (block == null || !framesBySpace.TryGetValue(block.OwnerId, out var frames)) return null;
            Point3d point = block.Position;
            foreach (var frame in frames)
                if (point.X >= frame.Item1.MinPoint.X && point.X <= frame.Item1.MaxPoint.X &&
                    point.Y >= frame.Item1.MinPoint.Y && point.Y <= frame.Item1.MaxPoint.Y) return frame;
            return null;
        }

        private static void UpdateSheet(Transaction transaction, BlockReference bubble, string sheet)
        {
            if (bubble == null || sheet == null || CalloutObjectAccess.IsLayerLocked(transaction, bubble)) return;
            CalloutHelpers.SetAttributeValue(transaction, bubble, "SHEETNUMBER", sheet);
        }

        private static void UpdateScale(Transaction transaction, BlockReference bubble, double? targetScale)
        {
            if (!targetScale.HasValue) return;
            double currentScale = Math.Abs(bubble.ScaleFactors.X);
            if (currentScale <= 0.0 || Math.Abs(currentScale - targetScale.Value) <= 0.001 ||
                CalloutObjectAccess.IsLayerLocked(transaction, bubble)) return;
            if (!bubble.IsWriteEnabled) bubble.UpgradeOpen();
            bubble.TransformBy(Matrix3d.Scaling(targetScale.Value / currentScale, bubble.Position));
        }

        private static bool Matches(string a, string b) => !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}

using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.Logic;

namespace Callout.Services
{
    internal sealed class CalloutPositionalUpdates
    {
        [Flags]
        private enum Changes { None = 0, Sheet = 1, TitleScale = 2, SourceScale = 4, All = Sheet | TitleScale | SourceScale }

        private sealed class Frame
        {
            public ObjectId Id;
            public long Handle;
            public ObjectId Space;
            public Extents3d Bounds;
            public readonly HashSet<BubblePosition> Bubbles = new HashSet<BubblePosition>();
        }

        private sealed class Pair
        {
            public ObjectId SourceId;
            public CalloutBubblePair Link;
            public BubblePosition Title, Source;
        }

        private sealed class BubblePosition : IComparable<BubblePosition>
        {
            public Pair Pair;
            public bool IsSource;
            public long TitleHandle;
            public ObjectId Space;
            public Point3d Point;
            public Frame Frame;

            public int CompareTo(BubblePosition other)
            {
                int x = Point.X.CompareTo(other.Point.X);
                if (x != 0) return x;
                int title = TitleHandle.CompareTo(other.TitleHandle);
                return title != 0 ? title : IsSource.CompareTo(other.IsSource);
            }
        }

        private readonly HashSet<ObjectId> _changed = new HashSet<ObjectId>();
        private readonly HashSet<ObjectId> _undoChanges = new HashSet<ObjectId>();
        private readonly Dictionary<ObjectId, Changes> _frameAttributeEdits = new Dictionary<ObjectId, Changes>();
        private readonly Dictionary<ObjectId, Frame> _frames = new Dictionary<ObjectId, Frame>();
        private readonly Dictionary<ObjectId, HashSet<Frame>> _framesBySpace = new Dictionary<ObjectId, HashSet<Frame>>();
        private readonly Dictionary<ObjectId, Pair> _titles = new Dictionary<ObjectId, Pair>();
        private readonly Dictionary<ObjectId, HashSet<ObjectId>> _titlesBySourceBubble = new Dictionary<ObjectId, HashSet<ObjectId>>();
        private readonly Dictionary<ObjectId, SortedSet<BubblePosition>> _positionsBySpace =
            new Dictionary<ObjectId, SortedSet<BubblePosition>>();
        private string _name, _sheetTag, _scaleTag;
        private bool _discover = true;

        public static bool IsConfigured => !string.IsNullOrEmpty(CalloutConfig.TitleBlockName) &&
            !string.IsNullOrEmpty(CalloutConfig.SheetNumberTag);

        public bool HasWork => IsConfigured && (NeedsDiscovery || _changed.Count != 0);

        private bool NeedsDiscovery => _discover || _name != CalloutConfig.TitleBlockName ||
            _sheetTag != CalloutConfig.SheetNumberTag || _scaleTag != CalloutConfig.ScaleTag;

        public void Refresh() => _discover = true;

        public void DeferUndoChanges()
        {
            _undoChanges.UnionWith(_changed);
            _changed.Clear();
            _frameAttributeEdits.Clear();
        }

        public void Queue(DBObject obj, bool erased = false)
        {
            if (!IsConfigured || obj.ObjectId.IsNull) return;
            if (obj is BlockReference block)
            {
                if (IsTracked(block.ObjectId) || (!erased && (!block.ExtensionDictionary.IsNull || block.IsDynamicBlock ||
                    Matches(block.Name, CalloutConfig.TitleBlockName)))) _changed.Add(block.ObjectId);
            }
            else if (obj is AttributeReference attribute && IsTracked(attribute.OwnerId))
            {
                ObjectId ownerId = attribute.OwnerId;
                _changed.Add(ownerId);
                if (_frames.ContainsKey(ownerId))
                {
                    Changes edits = Changes.None;
                    if (Matches(attribute.Tag, _sheetTag)) edits |= Changes.Sheet;
                    if (Matches(attribute.Tag, _scaleTag)) edits |= Changes.TitleScale | Changes.SourceScale;
                    if (edits != Changes.None)
                    {
                        _frameAttributeEdits.TryGetValue(ownerId, out Changes earlier);
                        _frameAttributeEdits[ownerId] = earlier | edits;
                    }
                }
            }
            else if (obj is DBDictionary && _titles.ContainsKey(obj.OwnerId))
                _changed.Add(obj.OwnerId);
            else if (obj is Xrecord)
                _changed.Add(obj.OwnerId); // A mapping can be attached after its block append notification.
        }

        private bool IsTracked(ObjectId id) => _frames.ContainsKey(id) || _titles.ContainsKey(id) || _titlesBySourceBubble.ContainsKey(id);

        public void Process(Database database, Transaction transaction)
        {
            var work = new Dictionary<Pair, Changes>();
            if (NeedsDiscovery)
                Discover(database, transaction, work);
            else
            {
                var changed = ResolveCandidates(database, transaction, _changed);
                if (_undoChanges.Count != 0)
                {
                    // Restore index membership after native Undo/Redo without writing values back.
                    var restored = ResolveCandidates(database, transaction, _undoChanges);
                    restored.ExceptWith(changed);
                    RefreshChanges(database, transaction, restored, null);
                }
                RefreshChanges(database, transaction, changed, work);
            }
            _undoChanges.Clear();
            _changed.Clear();
            _frameAttributeEdits.Clear();
            var values = new Dictionary<Frame, (string Sheet, double? Scale)>();
            foreach (var item in work) Apply(database, transaction, item.Key, item.Value, values);
        }

        private void Discover(Database database, Transaction transaction, Dictionary<Pair, Changes> work)
        {
            _name = CalloutConfig.TitleBlockName;
            _sheetTag = CalloutConfig.SheetNumberTag;
            _scaleTag = CalloutConfig.ScaleTag;
            _frames.Clear();
            _framesBySpace.Clear();
            _titles.Clear();
            _titlesBySourceBubble.Clear();
            _positionsBySpace.Clear();

            var table = CalloutObjectAccess.Read<BlockTable>(transaction, database.BlockTableId, database);
            if (table != null)
            {
                foreach (ObjectId spaceId in table)
                {
                    var space = CalloutObjectAccess.Read<BlockTableRecord>(transaction, spaceId, database);
                    if (space == null || !space.IsLayout) continue;
                    foreach (ObjectId id in space)
                    {
                        if (!CalloutObjectAccess.IsClass(id, database, CalloutObjectAccess.BlockReferenceClass)) continue;
                        var block = CalloutObjectAccess.Read<BlockReference>(transaction, id, database);
                        if (block == null) continue;
                        RefreshFrame(transaction, id, block, null, null, null);
                        if (CalloutMappingRepository.TryRead(transaction, block, out ObjectId sourceId, out CalloutBubblePair link))
                            AddPair(sourceId, link);
                    }
                }
            }
            foreach (Pair pair in _titles.Values)
            {
                RefreshPositions(database, transaction, pair);
                AddWork(work, pair, Changes.All);
            }
            _discover = false;
        }

        private static HashSet<ObjectId> ResolveCandidates(Database database, Transaction transaction, HashSet<ObjectId> ids)
        {
            var result = new HashSet<ObjectId>();
            foreach (ObjectId id in ids)
            {
                if (CalloutObjectAccess.IsClass(id, database, CalloutObjectAccess.BlockReferenceClass)) result.Add(id);
                else
                {
                    var dictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, id, database);
                    if (dictionary != null) result.Add(dictionary.OwnerId);
                    else result.Add(id); // An erased block may still be in the index.
                }
            }
            return result;
        }

        private void RefreshChanges(Database database, Transaction transaction, HashSet<ObjectId> ids, Dictionary<Pair, Changes> work)
        {
            if (ids.Count == 0) return;
            var moved = new HashSet<BubblePosition>();
            var changedAreas = new List<Frame>();
            var changedValues = new Dictionary<Frame, Changes>();
            var changedPairs = new HashSet<ObjectId>();
            foreach (ObjectId id in ids)
            {
                var block = CalloutObjectAccess.Read<BlockReference>(transaction, id, database);
                if (block != null && CalloutObjectAccess.Read<BlockTableRecord>(transaction, block.OwnerId, database)?.IsLayout != true)
                    block = null;
                RefreshFrame(transaction, id, block, moved, changedAreas, changedValues);
                if (_titlesBySourceBubble.TryGetValue(id, out var titles)) changedPairs.UnionWith(titles);
                if (_titles.TryGetValue(id, out Pair previous)) RemovePair(previous);
                if (CalloutMappingRepository.TryRead(transaction, block, out ObjectId sourceId, out CalloutBubblePair link))
                {
                    AddPair(sourceId, link);
                    changedPairs.Add(id);
                }
            }

            // Resizing/moving a frame may bring in bubble positions from its new bounds.
            // For a text or scale edit with unchanged bounds this spatial query is skipped.
            foreach (Frame frame in changedAreas) GatherPositions(frame, moved);
            foreach (ObjectId id in changedPairs)
            {
                if (!_titles.TryGetValue(id, out Pair pair)) continue;
                if (pair.Title != null) moved.Remove(pair.Title);
                if (pair.Source != null) moved.Remove(pair.Source);
                RefreshPositions(database, transaction, pair);
                AddWork(work, pair, Changes.All);
            }
            foreach (BubblePosition position in moved)
            {
                if (!_titles.TryGetValue(position.Pair.Link.TitleBubbleId, out Pair pair) || pair != position.Pair) continue;
                if (BindFrame(position)) AddWork(work, pair, PositionChanges(position));
            }
            foreach (var entry in changedValues)
            {
                // This is the hot path for edits to a single title block attribute.
                // Only bubbles indexed under this frame are visited.
                foreach (BubblePosition position in entry.Key.Bubbles)
                {
                    Changes changes = position.IsSource ? entry.Value & Changes.SourceScale : entry.Value & (Changes.Sheet | Changes.TitleScale);
                    AddWork(work, position.Pair, changes);
                }
            }
        }

        private void RefreshFrame(Transaction transaction, ObjectId id, BlockReference block, HashSet<BubblePosition> moved,
            List<Frame> changedAreas, Dictionary<Frame, Changes> changedValues)
        {
            _frames.TryGetValue(id, out Frame frame);
            if (block == null || !Matches(CalloutHelpers.GetEffectiveBlockName(transaction, block), _name) ||
                !TryGetBounds(block, out Extents3d bounds))
            {
                if (frame == null) return;
                moved?.UnionWith(frame.Bubbles);
                RemoveFromIndex(_framesBySpace, frame.Space, frame);
                _frames.Remove(id);
                return;
            }

            ObjectId space = block.OwnerId;
            if (frame == null)
            {
                frame = new Frame { Id = id, Handle = id.Handle.Value, Space = space, Bounds = bounds };
                _frames.Add(id, frame);
                AddToIndex(_framesBySpace, space, frame);
                changedAreas?.Add(frame);
            }
            else if (frame.Space != space || !SameBounds(frame.Bounds, bounds))
            {
                moved?.UnionWith(frame.Bubbles);
                if (frame.Space != space)
                {
                    RemoveFromIndex(_framesBySpace, frame.Space, frame);
                    frame.Space = space;
                    AddToIndex(_framesBySpace, space, frame);
                }
                frame.Bounds = bounds;
                changedAreas?.Add(frame);
            }
            if (changedValues != null)
                changedValues[frame] = _frameAttributeEdits.TryGetValue(id, out Changes edited) ? edited : Changes.All;
        }

        private void AddPair(ObjectId sourceId, CalloutBubblePair link)
        {
            _titles.Add(link.TitleBubbleId, new Pair { SourceId = sourceId, Link = link });
            if (!link.SourceBubbleId.IsNull) AddToIndex(_titlesBySourceBubble, link.SourceBubbleId, link.TitleBubbleId);
        }

        private void RemovePair(Pair pair)
        {
            _titles.Remove(pair.Link.TitleBubbleId);
            RemoveFromIndex(_titlesBySourceBubble, pair.Link.SourceBubbleId, pair.Link.TitleBubbleId);
            RemovePosition(pair.Title);
            RemovePosition(pair.Source);
        }

        private void RefreshPositions(Database database, Transaction transaction, Pair pair)
        {
            RemovePosition(pair.Title);
            RemovePosition(pair.Source);
            pair.Title = AddPosition(database, transaction, pair, pair.Link.TitleBubbleId, false);
            pair.Source = AddPosition(database, transaction, pair, pair.Link.SourceBubbleId, true);
        }

        private BubblePosition AddPosition(Database database, Transaction transaction, Pair pair, ObjectId id, bool isSource)
        {
            var bubble = CalloutObjectAccess.Read<BlockReference>(transaction, id, database);
            if (bubble == null) return null;
            var position = new BubblePosition { Pair = pair, IsSource = isSource, TitleHandle = pair.Link.TitleBubbleId.Handle.Value,
                Space = bubble.OwnerId, Point = bubble.Position };
            if (!_positionsBySpace.TryGetValue(position.Space, out var positions))
                _positionsBySpace[position.Space] = positions = new SortedSet<BubblePosition>();
            positions.Add(position);
            BindFrame(position);
            return position;
        }

        private void RemovePosition(BubblePosition position)
        {
            if (position == null) return;
            position.Frame?.Bubbles.Remove(position);
            var positions = _positionsBySpace[position.Space];
            positions.Remove(position);
            if (positions.Count == 0) _positionsBySpace.Remove(position.Space);
        }

        private bool BindFrame(BubblePosition position)
        {
            Frame best = null;
            if (_framesBySpace.TryGetValue(position.Space, out var frames))
                foreach (Frame frame in frames)
                    if ((best == null || frame.Handle < best.Handle) && Contains(frame.Bounds, position.Point)) best = frame;
            if (best == position.Frame) return false;
            position.Frame?.Bubbles.Remove(position);
            position.Frame = best;
            best?.Bubbles.Add(position);
            return true;
        }

        private void GatherPositions(Frame frame, HashSet<BubblePosition> moved)
        {
            if (!_positionsBySpace.TryGetValue(frame.Space, out var positions)) return;
            var min = new BubblePosition { Point = frame.Bounds.MinPoint, TitleHandle = long.MinValue };
            var max = new BubblePosition { Point = frame.Bounds.MaxPoint, TitleHandle = long.MaxValue };
            foreach (BubblePosition position in positions.GetViewBetween(min, max))
                if (Contains(frame.Bounds, position.Point)) moved.Add(position);
        }

        private static Changes PositionChanges(BubblePosition position) => position.IsSource ? Changes.SourceScale : Changes.Sheet | Changes.TitleScale;

        private static void AddWork(Dictionary<Pair, Changes> work, Pair pair, Changes changes)
        {
            if (work == null || changes == Changes.None) return;
            work.TryGetValue(pair, out Changes existing);
            work[pair] = existing | changes;
        }

        private void Apply(Database database, Transaction transaction, Pair pair, Changes changes,
            Dictionary<Frame, (string Sheet, double? Scale)> values)
        {
            if (!CalloutObjectAccess.IsLive(pair.SourceId, database)) return;
            var target = (changes & (Changes.Sheet | Changes.TitleScale)) != 0 ? ReadValues(pair.Title?.Frame, database, transaction, values) : default;
            var sourceFrame = (changes & Changes.SourceScale) != 0 ? ReadValues(pair.Source?.Frame, database, transaction, values) : default;
            bool sheet = target.Sheet != null && (changes & Changes.Sheet) != 0;
            bool titleScale = target.Scale.HasValue && (changes & Changes.TitleScale) != 0;
            bool sourceScale = sourceFrame.Scale.HasValue;
            var title = sheet || titleScale ? CalloutObjectAccess.Read<BlockReference>(transaction, pair.Link.TitleBubbleId, database) : null;
            var source = sheet || sourceScale ? CalloutObjectAccess.Read<BlockReference>(transaction, pair.Link.SourceBubbleId, database) : null;
            if (sheet)
            {
                UpdateSheet(transaction, title, target.Sheet);
                UpdateSheet(transaction, source, target.Sheet);
            }
            if (titleScale) UpdateScale(transaction, title, target.Scale.Value);
            if (sourceScale) UpdateScale(transaction, source, sourceFrame.Scale.Value);
        }

        private (string Sheet, double? Scale) ReadValues(Frame frame, Database database, Transaction transaction,
            Dictionary<Frame, (string Sheet, double? Scale)> values)
        {
            if (frame == null) return default;
            if (values.TryGetValue(frame, out var value)) return value;
            var block = CalloutObjectAccess.Read<BlockReference>(transaction, frame.Id, database);
            if (block != null)
            {
                string sheet = CalloutHelpers.GetAttributeValue(transaction, block, _sheetTag);
                string text = CalloutHelpers.GetAttributeValue(transaction, block, _scaleTag);
                double? scale = CalloutHelpers.TryParseScale(text, out double parsed) ? parsed : (double?)null;
                value = (sheet, scale);
            }
            values.Add(frame, value);
            return value;
        }

        private static bool TryGetBounds(BlockReference block, out Extents3d bounds)
        {
            try { bounds = block.GeometricExtents; return true; }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus == ErrorStatus.NullExtents || ex.ErrorStatus == ErrorStatus.InvalidExtents)
            {
                bounds = default;
                return false;
            }
        }

        private static bool SameBounds(Extents3d a, Extents3d b) => a.MinPoint.X == b.MinPoint.X && a.MinPoint.Y == b.MinPoint.Y &&
            a.MaxPoint.X == b.MaxPoint.X && a.MaxPoint.Y == b.MaxPoint.Y;

        private static bool Contains(Extents3d bounds, Point3d point) => point.X >= bounds.MinPoint.X && point.X <= bounds.MaxPoint.X &&
            point.Y >= bounds.MinPoint.Y && point.Y <= bounds.MaxPoint.Y;

        private static void AddToIndex<T>(Dictionary<ObjectId, HashSet<T>> index, ObjectId key, T value)
        {
            if (!index.TryGetValue(key, out var items)) index[key] = items = new HashSet<T>();
            items.Add(value);
        }

        private static void RemoveFromIndex<T>(Dictionary<ObjectId, HashSet<T>> index, ObjectId key, T value)
        {
            if (index.TryGetValue(key, out var items) && items.Remove(value) && items.Count == 0) index.Remove(key);
        }

        private static void UpdateSheet(Transaction transaction, BlockReference bubble, string sheet)
        {
            if (bubble == null || CalloutObjectAccess.IsLayerLocked(transaction, bubble)) return;
            CalloutHelpers.SetAttributeValue(transaction, bubble, "SHEETNUMBER", sheet);
        }

        private static void UpdateScale(Transaction transaction, BlockReference bubble, double targetScale)
        {
            if (bubble == null) return;
            double currentScale = Math.Abs(bubble.ScaleFactors.X);
            if (currentScale <= 0.0 || Math.Abs(currentScale - targetScale) <= 0.001 ||
                CalloutObjectAccess.IsLayerLocked(transaction, bubble)) return;
            if (!bubble.IsWriteEnabled) bubble.UpgradeOpen();
            bubble.TransformBy(Matrix3d.Scaling(targetScale / currentScale, bubble.Position));
            CalloutBubbleLeaderLinks.SynchronizeBubble(transaction, bubble);
        }

        private static bool Matches(string a, string b) => !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}

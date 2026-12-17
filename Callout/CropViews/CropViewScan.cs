using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Callout.Logic;
using Callout.Services;

namespace Callout.CropViews
{
    internal sealed class CropViewScan
    {
        public readonly List<Entity> Geometry = new List<Entity>();
        public readonly List<Entity> Notes = new List<Entity>();
        public readonly List<GridAxis> Axes = new List<GridAxis>();
        public readonly List<string> Warnings = new List<string>();
        public int IgnoredBlocks;
        public bool Empty => Geometry.Count + Notes.Count + Axes.Count == 0;

        public static Point3d Anchor(Entity note)
        {
            if (note is MText m) return m.Location;
            var t = (DBText)note;
            return t.IsDefaultAlignment ? t.Position : t.AlignmentPoint;
        }

        public static CropViewScan Read(Transaction tr, Database db, CropViewSettings settings)
        {
            settings.Validate(db);
            var scan = new CropViewScan();
            var box = settings.Box;
            var rules = settings.Rules;
            var lines = new List<Curve>();
            var symbols = new List<GridSymbol>();
            var hidden = new HashSet<string>(settings.Hidden);
            var overrides = new HashSet<string>(settings.Axes.Keys.Concat(settings.NoteOffsets.Keys).Concat(hidden));
            var space = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                var entity = CalloutObjectAccess.Read<Entity>(tr, id, db);
                if (entity == null) continue;
                string handle = id.Handle.ToString();
                overrides.Remove(handle);
                if (!entity.Visible || hidden.Contains(handle)) continue;
                var layer = (LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead);
                if (layer.IsOff || layer.IsFrozen) continue;
                string name = layer.Name;
                if (entity is BlockReference block)
                {
                    if (CropViewStorage.IsView(tr, block)) continue;
                    var def = (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead);
                    if (def.IsFromExternalReference || def.IsFromOverlayReference)
                    {
                        if (Overlaps(block, box)) scan.Warnings.Add($"Bỏ qua Xref #{handle}.");
                        continue;
                    }
                    string effective = CalloutHelpers.GetEffectiveBlockName(tr, block);
                    if (effective.Equals(CalloutConfig.TitleBlockName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (CropRules.Matches(rules.Symbols, effective))
                    {
                        var symbol = GridSymbol.Read(tr, block, settings);
                        if (settings.Scope == null || settings.Scope.Contains(symbol.Center)) symbols.Add(symbol);
                    }
                    else if (Overlaps(block, box))
                    {
                        if (CropRules.Matches(rules.Columns, effective)) scan.Geometry.Add(block);
                        else scan.IgnoredBlocks++;
                    }
                }
                else if (entity is MText || entity is DBText && !(entity is AttributeDefinition))
                {
                    if (CropRules.Matches(rules.Notes, name) && box.Contains(Anchor(entity))) scan.Notes.Add(entity);
                }
                else if (entity is Hatch hatch)
                {
                    if (CropRules.Matches(rules.Hatches, name) && Overlaps(hatch, box) &&
                        (rules.Patterns.Length == 0 || CropRules.Matches(rules.Patterns, hatch.PatternName)))
                        scan.Geometry.Add(hatch);
                }
                else if (entity is Curve curve)
                {
                    if (CropRules.Matches(rules.Axes, name))
                    {
                        if (curve is Line || curve is Polyline p && !p.Closed && p.NumberOfVertices == 2 &&
                            p.GetBulgeAt(0) == 0 && p.Normal.IsEqualTo(Vector3d.ZAxis))
                        {
                            if (settings.Scope == null || settings.Scope.Contains(curve.StartPoint) &&
                                settings.Scope.Contains(curve.EndPoint)) lines.Add(curve);
                        }
                        else if (Overlaps(curve, box)) scan.Warnings.Add($"Bỏ trục cong hoặc nhiều đoạn #{handle}.");
                    }
                    else if ((curve is Line || curve is Arc || curve is Polyline || curve is Circle) &&
                        CropRules.Matches(rules.Walls, name) && Overlaps(curve, box))
                        scan.Geometry.Add(curve);
                }
            }

            // Head positions and codes must be resolved against the original, untrimmed endpoints.
            var matches = new Dictionary<string, string[]>();
            foreach (var line in lines)
            {
                var axis = GridAxis.Resolve(line, symbols, settings, scan.Warnings);
                if (axis == null) continue;
                scan.Axes.Add(axis);
                matches[line.Handle.ToString()] = axis.SourceHeads;
            }
            settings.MatchedHeads = matches;
            foreach (string handle in overrides) scan.Warnings.Add($"Không tìm thấy đối tượng nguồn #{handle} đã chỉnh riêng.");
            return scan;
        }

        private static bool Overlaps(Entity e, CropBox box)
        {
            try { return box.Intersects(e.GeometricExtents); }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.InvalidExtents)
            {
                return false;
            }
        }
    }

    internal sealed class GridSymbol
    {
        public BlockReference Block;
        public Point3d Center;
        public double Radius;
        public string Code;

        public static GridSymbol Read(Transaction tr, BlockReference block, CropViewSettings settings)
        {
            // Use the evaluated (possibly dynamic) definition for the rim, and the effective name for classification.
            var def = (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead);
            var symbol = new GridSymbol { Block = block, Center = block.Position };
            foreach (ObjectId id in def)
            {
                if (!CalloutObjectAccess.IsClass(id, block.Database, CalloutObjectAccess.CircleClass)) continue;
                var circle = (Circle)tr.GetObject(id, OpenMode.ForRead);
                if (!circle.Visible) continue;
                double radius = circle.Radius * Math.Max(Math.Abs(block.ScaleFactors.X), Math.Abs(block.ScaleFactors.Y));
                if (radius <= symbol.Radius) continue;
                symbol.Radius = radius;
                symbol.Center = circle.Center.TransformBy(block.BlockTransform);
            }
            if (symbol.Radius <= CropBox.Tolerance)
                symbol.Radius = settings.Rules.FallbackDiameter * settings.SourceScale / 2;

            var codes = new List<string>();
            foreach (ObjectId id in block.AttributeCollection)
            {
                var attribute = CalloutObjectAccess.Read<AttributeReference>(tr, id, block.Database);
                if (attribute == null || string.IsNullOrWhiteSpace(attribute.TextString)) continue;
                if (string.IsNullOrEmpty(settings.Rules.Tag) ||
                    attribute.Tag.Equals(settings.Rules.Tag, StringComparison.OrdinalIgnoreCase))
                    codes.Add(attribute.TextString.Trim());
            }
            if (codes.Count == 1) symbol.Code = codes[0];
            return symbol;
        }
    }

    internal sealed class GridAxis
    {
        public Curve Source;
        public Point3d Start, End;
        public GridSymbol First, Last;
        public string[] SourceHeads;
        public Point3d FirstCenter, LastCenter;
        public string Code => (First ?? Last)?.Code;

        private static GridSymbol Match(List<GridSymbol> heads, Point3d endpoint, Vector3d outward, double scale,
            string previous, out bool ambiguous)
        {
            GridSymbol result = null;
            ambiguous = false;
            foreach (var head in heads)
            {
                Vector3d delta = head.Center - endpoint;
                double along = delta.DotProduct(outward);
                double tolerance = 0.25 * scale;
                if (along < -tolerance || along > head.Radius + 3 * scale ||
                    Math.Abs(delta.X * outward.Y - delta.Y * outward.X) > tolerance) continue;
                // Reuse a saved pairing only while its source still meets the geometric tests.
                if (previous != null && head.Block.Handle.ToString() == previous)
                {
                    ambiguous = false;
                    return head;
                }
                if (result != null) ambiguous = true;
                result = head;
            }
            return ambiguous ? null : result;
        }

        public static GridAxis Resolve(Curve line, List<GridSymbol> heads, CropViewSettings settings, List<string> warnings)
        {
            var a = line.StartPoint;
            var b = line.EndPoint;
            string handle = line.Handle.ToString();
            if (a.DistanceTo(b) <= CropBox.Tolerance || Math.Abs(a.Z - b.Z) > CropBox.Tolerance) return null;
            Vector3d direction = (b - a).GetNormal();
            settings.MatchedHeads.TryGetValue(handle, out string[] previous);
            var first = Match(heads, a, -direction, settings.SourceScale, previous?[0], out bool ambiguousFirst);
            var last = Match(heads, b, direction, settings.SourceScale, previous?[1], out bool ambiguousLast);
            var axis = new GridAxis { Source = line, SourceHeads = new[] { first?.Block.Handle.ToString(), last?.Block.Handle.ToString() } };
            if (!settings.Box.Clip(a, b, out axis.Start, out axis.End)) return null;
            settings.Axes.TryGetValue(handle, out AxisEdit edit);
            var ends = edit?.Ends ?? settings.Ends;
            if (ends == GridEnds.None) return axis;
            if (previous != null && edit?.Symbol == null &&
                (previous[0] != null && previous[0] != axis.SourceHeads[0] || previous[1] != null && previous[1] != axis.SourceHeads[1]))
                warnings.Add($"Trục #{handle} đã mất hoặc đổi liên kết đầu trục. Kiểm tra lại bằng Grid.");

            if (edit?.Symbol != null)
            {
                var chosen = heads.Find(x => x.Block.Handle.ToString() == edit.Symbol);
                if (chosen == null)
                {
                    warnings.Add($"Trục #{handle} mất ký hiệu đã chọn #{edit.Symbol}.");
                    return axis;
                }
                if (ends == GridEnds.Source)
                    ends = chosen.Center.DistanceTo(a) < chosen.Center.DistanceTo(b) ? GridEnds.Start : GridEnds.End;
                first = last = chosen;
            }
            else if (ambiguousFirst || ambiguousLast || first != null && last != null &&
                (first.Code == null || last.Code == null || !string.Equals(first.Code, last.Code, StringComparison.OrdinalIgnoreCase)))
            {
                warnings.Add($"Trục #{handle} có nhiều ký hiệu hoặc mã mâu thuẫn ({first?.Code ?? "?"}, {last?.Code ?? "?"}). Chọn lại bằng Grid.");
                return axis;
            }
            if (first == null && last == null)
            {
                warnings.Add($"Trục #{handle} chưa ghép được ký hiệu.");
                return axis;
            }
            if (first != null && first.Code == null || last != null && last.Code == null)
                warnings.Add($"Trục #{handle} chưa xác định được mã. Kiểm tra tag Attribute.");
            axis.First = ends == GridEnds.End ? null : ends == GridEnds.Source ? first : first ?? last;
            axis.Last = ends == GridEnds.Start ? null : ends == GridEnds.Source ? last : last ?? first;
            if (axis.First != null)
                axis.FirstCenter = Place(settings, axis.First, -direction, edit?.ExtraStart ?? 0, ref axis.Start);
            if (axis.Last != null)
                axis.LastCenter = Place(settings, axis.Last, direction, edit?.ExtraEnd ?? 0, ref axis.End);
            return axis;
        }

        private static Point3d Place(CropViewSettings settings, GridSymbol head, Vector3d outward, double extra, ref Point3d tip)
        {
            var box = settings.Box;
            double radius = head.Radius * settings.Factor;
            // Exit a rectangle padded by the rim radius and paper gap. A nearly tangent
            // grid can clear an adjacent side long before it clears the side it crosses.
            double extension = extra * settings.TargetScale;
            if (!box.Contains(tip, -CropBox.Tolerance))
            {
                double padding = settings.Rules.PaperGap * settings.TargetScale + radius;
                double dx = outward.X > 0 ? box.Right - tip.X : tip.X - box.Left;
                double dy = outward.Y > 0 ? box.Top - tip.Y : tip.Y - box.Bottom;
                double travel = Math.Min((dx + padding) / Math.Abs(outward.X), (dy + padding) / Math.Abs(outward.Y));
                extension += travel - radius;
            }
            tip += outward * extension;
            return tip + outward * radius;
        }
    }
}

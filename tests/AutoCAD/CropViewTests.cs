using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.CropViews;
using Callout.Logic;
using Callout.Services;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Callout.NativeTests
{
    public sealed class CropViewTests
    {
        private static Database Db => Application.DocumentManager.MdiActiveDocument.Database;
        private static string Output => Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT");
        private static Point3d P(double x, double y) => new Point3d(x, y, 0);
        private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-5;
        private static void Check(bool test, string message)
        {
            if (!test) throw new InvalidOperationException(message);
        }

        private static void Run(string name, Action<Transaction, BlockTableRecord> run)
        {
            if (string.IsNullOrEmpty(Output)) return;
            string file = Path.Combine(Output, "cropview.txt");
            try
            {
                using (var tr = Db.TransactionManager.StartTransaction())
                {
                    run(tr, (BlockTableRecord)tr.GetObject(Db.CurrentSpaceId, OpenMode.ForRead));
                    tr.Commit();
                }
                File.AppendAllText(file, "PASS " + name + Environment.NewLine);
            }
            catch (System.Exception ex) { File.AppendAllText(file, "FAIL " + name + " " + ex + Environment.NewLine); }
        }

        private static T Append<T>(Transaction tr, BlockTableRecord space, T entity, string layer = "0") where T : Entity
        {
            if (!space.IsWriteEnabled) space.UpgradeOpen();
            space.AppendEntity(entity);
            tr.AddNewlyCreatedDBObject(entity, true);
            entity.Layer = layer;
            return entity;
        }

        private static BlockTableRecord Definition(Transaction tr, string name)
        {
            var table = (BlockTable)tr.GetObject(Db.BlockTableId, OpenMode.ForWrite);
            var definition = new BlockTableRecord { Name = name };
            table.Add(definition);
            tr.AddNewlyCreatedDBObject(definition, true);
            return definition;
        }

        private static BlockReference Head(Transaction tr, BlockTableRecord space, ObjectId def, Point3d center, string code)
        {
            var block = Append(tr, space, new BlockReference(center - new Vector3d(120, 80, 0), def), "GRID");
            CalloutHelpers.ApplyDictionaryAttributes(tr, block, new Dictionary<string, string> { { "CODE", code } });
            return block;
        }

        [CommandMethod("CVFIXTURE")]
        public void Fixture() => Run("fixture", (tr, space) =>
        {
            var layers = (LayerTable)tr.GetObject(Db.LayerTableId, OpenMode.ForWrite);
            foreach (string layer in new[] { "WALL", "GRID", "TEXT", "FLOOR" })
            {
                if (layers.Has(layer)) continue;
                var record = new LayerTableRecord { Name = layer };
                layers.Add(record);
                tr.AddNewlyCreatedDBObject(record, true);
            }
            var column = Definition(tr, "COLUMN");
            Append(tr, column, new CropBox(P(-200, -300), P(200, 300)).Outline());
            foreach (var pt in new[] { P(3000, 4000), P(3000, 8000), P(9000, 4000), P(9000, 8000), P(900, 6000), P(0, 1000) })
                Append(tr, space, new BlockReference(pt, column.ObjectId));
            var door = Definition(tr, "DOOR");
            Append(tr, door, new Circle(Point3d.Origin, Vector3d.ZAxis, 250));
            Append(tr, space, new BlockReference(P(4400, 3800), door.ObjectId));
            Append(tr, space, new RotatedDimension(0, P(3000, 4000), P(9000, 4000), P(4000, 3400), "", Db.Dimstyle));
            var wall = Append(tr, space, new CropBox(P(4000, 3000), P(8000, 3200)).Outline(), "WALL");
            Append(tr, space, new Line(P(-2000, 5000), P(14000, 5000)), "WALL");
            var outer = Append(tr, space, new CropBox(P(-2000, 7700), P(14000, 8300)).Outline(), "WALL");
            var inner = Append(tr, space, new CropBox(P(5600, 7800), P(6400, 8200)).Outline(), "WALL");
            var hatch = Append(tr, space, new Hatch(), "WALL");
            hatch.SetHatchPattern(HatchPatternType.PreDefined, "ANSI31");
            hatch.PatternScale = 30;
            hatch.PatternAngle = 0.17;
            hatch.Origin = new Point2d(101, 157);
            hatch.Associative = true;
            hatch.AppendLoop(HatchLoopTypes.Outermost, new ObjectIdCollection { outer.ObjectId });
            hatch.AppendLoop(HatchLoopTypes.Default, new ObjectIdCollection { inner.ObjectId });
            hatch.EvaluateHatch(true);
            var floor = Append(tr, space, new Hatch(), "FLOOR");
            floor.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
            floor.AppendLoop(HatchLoopTypes.Outermost, new ObjectIdCollection { wall.ObjectId });
            floor.EvaluateHatch(true);
            var grid = Definition(tr, "GRID_HEAD");
            Append(tr, grid, new Circle(P(120, 80), Vector3d.ZAxis, 400));
            Append(tr, grid, new AttributeDefinition { Tag = "CODE", Position = P(40, -20), Height = 220, TextString = "X" });
            for (int i = 0; i < 4; i++)
            {
                double x = -3000 + i * 6000, y = 12000 - i * 4000;
                Append(tr, space, new Line(P(x, -1000), P(x, 13600)), "GRID");
                Head(tr, space, grid.ObjectId, P(x, 14000), (i + 1).ToString());
                Append(tr, space, new Line(P(-4600, y), P(17000, y)), "GRID");
                Head(tr, space, grid.ObjectId, P(-5000, y), ((char)('A' + i)).ToString());
            }
            Append(tr, space, new Line(P(0, 3000), P(2000, 1000)), "GRID");
            Append(tr, space, new Line(P(5000, 0), P(5000, 1900)), "GRID");
            Append(tr, space, new Line(P(1000, 0), P(1000, 12000)), "GRID");
            Append(tr, space, new DBText { Position = P(5400, 6500), TextString = "P.02", Height = 250, Rotation = 0.15 }, "TEXT");
            Append(tr, space, new DBText { Position = P(995, 6600), TextString = "P.01", Height = 250 }, "TEXT");
            Append(tr, space, new DBText { Position = P(11000, 6500), TextString = "OUT", Height = 250 }, "TEXT");
            Append(tr, space, new MText { Location = P(5300, 5900), TextHeight = 250, Width = 2400, Contents = @"Room\P02" }, "TEXT");
            var bounds = new CropBox(P(1000, 2000), P(11000, 10000));
            Check(bounds.Clip(P(-1000, 0), P(12000, 13000), out var first, out var last) &&
                first.IsEqualTo(P(1000, 2000)) && last.IsEqualTo(P(9000, 10000)), "Diagonal clipping.");
            Check(!bounds.Clip(P(0, 3000), P(2000, 1000), out _, out _), "Corner touch.");
            Check(!bounds.Clip(P(1000, 0), P(1000, 14000), out _, out _), "Collinear boundary.");
            Check(!bounds.Clip(P(2000, 0), P(2000, 1900), out _, out _), "Artificial extension.");
        });

        private static Entity[] Members(Transaction tr, BlockTableRecord owner) =>
            owner.Cast<ObjectId>().Select(id => (Entity)tr.GetObject(id, OpenMode.ForRead)).ToArray();

        private static Entity[] Contents(Transaction tr, BlockReference block) =>
            Members(tr, (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead));

        private static BlockReference View(Transaction tr, BlockTableRecord space) =>
            Members(tr, space).OfType<BlockReference>().Single(b => CropViewStorage.IsView(tr, b));

        [LispFunction("CVINSERT")]
        public ResultBuffer SelectView(ResultBuffer args)
        {
            using (var tr = Db.TransactionManager.StartTransaction())
            {
                var view = View(tr, (BlockTableRecord)tr.GetObject(Db.CurrentSpaceId, OpenMode.ForRead));
                return new ResultBuffer(new TypedValue((int)LispDataType.ObjectId, view.ObjectId));
            }
        }

        private static ObjectId lastView;
        [CommandMethod("CVCHECK", CommandFlags.NoUndoMarker)]
        public void CheckView() => Run("view", (tr, space) =>
        {
            var view = View(tr, space);
            lastView = view.ObjectId;
            Verify(tr, view, 50);
        });

        [CommandMethod("CVUNDO", CommandFlags.NoUndoMarker)]
        public void Undo()
        {
            if (string.IsNullOrEmpty(Output)) return;
            // Starting another transaction here clears the host's REDO history.
            File.AppendAllText(Path.Combine(Output, "cropview.txt"),
                !lastView.IsNull && lastView.IsErased ? "PASS undo\n" : "FAIL undo\n");
        }

        [CommandMethod("CVCHECK200", CommandFlags.NoUndoMarker)]
        public void Check200() => Run("scale 200", (tr, space) => Verify(tr, View(tr, space), 200));

        [CommandMethod("CVCHECK100", CommandFlags.NoUndoMarker)]
        public void Check100() => Run("scale 100", (tr, space) => Verify(tr, View(tr, space), 100));

        [CommandMethod("CVCHECKREGION", CommandFlags.NoUndoMarker)]
        public void CheckRegion() => Run("region", (tr, space) =>
        {
            var view = View(tr, space);
            var items = Contents(tr, view);
            Check(view.Position.IsEqualTo(P(26000, 2000)) && P(1500, 2500).TransformBy(view.BlockTransform).IsEqualTo(view.Position),
                "Changing the source rectangle moved the view.");
            Check(items.OfType<Line>().Count() == 3 && items.OfType<BlockReference>().Count() == 7, "Two ends or region change.");
        });

        [CommandMethod("CVCHECKBORDER", CommandFlags.NoUndoMarker)]
        public void CheckBorder() => Run("boundary", (tr, space) =>
        {
            var view = View(tr, space);
            var border = Contents(tr, view).OfType<Polyline>().Single(e => e.Layer == CropViewBuilder.BoundaryLayer);
            Check(!((LayerTableRecord)tr.GetObject(border.LayerId, OpenMode.ForRead)).IsPlottable, "Plotting auxiliary boundary.");
            Check(CropViewStorage.ReadView(tr, view).Boundary && Near(border.Area, 80000000), "Wrong outline.");
        });

        private static CropViewScan Rebuild(Transaction tr, BlockReference view, CropViewSettings settings)
        {
            var scan = CropViewScan.Read(tr, Db, settings);
            var builder = new CropViewBuilder(Db, tr, settings, scan);
            builder.Prepare();
            builder.Publish(view.Position, view);
            return scan;
        }

        [CommandMethod("CVTESTCHANGES")]
        public void Changes() => Run("changes", (tr, space) =>
        {
            var original = View(tr, space);
            var definition = original.BlockTableRecord;
            var settings = CropViewStorage.ReadView(tr, original);
            var source = Members(tr, space);
            var hatch = source.OfType<Hatch>().Single(h => h.Layer == "WALL");
            Check(hatch.Associative && hatch.GetAssociatedObjectIds().Count == 2, "Lost source hatch reactors.");
            var text = source.OfType<DBText>().Single(t => t.TextString == "P.02");
            Check(Near(text.Height, 250), "Original text changed.");
            var axis = source.OfType<Line>().Single(l => l.StartPoint.IsEqualTo(P(3000, -1000)));
            var grid = source.OfType<BlockReference>().Single(b => CalloutHelpers.GetAttributeValue(tr, b, "CODE") == "2");
            var other = Head(tr, space, grid.BlockTableRecord, P(3000, -1400), "X");
            var scan = CropViewScan.Read(tr, Db, settings);
            Check(scan.Axes.Single(a => a.Source.ObjectId == axis.ObjectId).Code == null &&
                scan.Warnings.Any(s => s.Contains(axis.Handle.ToString())), "Conflict silently relabelled.");
            other.Erase();
            BlockReference copy;
            using (var map = new IdMapping())
            {
                Db.DeepCloneObjects(new ObjectIdCollection { original.ObjectId }, space.ObjectId, map, false);
                copy = (BlockReference)tr.GetObject(map.Lookup(original.ObjectId).Value, OpenMode.ForWrite);
                copy.Position = P(44000, 3000);
            }
            var copySettings = CropViewStorage.ReadView(tr, copy);
            var cut = new CropBox(P(1000, 2000), P(8500, 10000));
            copySettings.Box = cut;
            copySettings.Axes[axis.Handle.ToString()] = new AxisEdit { Symbol = grid.Handle.ToString(), Ends = GridEnds.Both, ExtraStart = 2 };
            copySettings.NoteOffsets[text.Handle.ToString()] = new[] { 1.0, -2.0 };
            copySettings.Hidden.Add(source.OfType<MText>().Single().Handle.ToString());
            var close = Head(tr, space, grid.BlockTableRecord, P(3280, 14000), "2A");
            Append(tr, space, new Line(P(3280, -1000), P(3280, 13600)), "GRID");
            scan = Rebuild(tr, copy, copySettings);
            Check(scan.Warnings.Any(s => s.Contains(close.Handle.ToString())), "Crowded labels were not reported.");
            Check(copy.Position == P(44000, 3000) && cut.Origin.TransformBy(copy.BlockTransform) == copy.Position, "Lost copy position.");
            Check(original.BlockTableRecord == definition && !definition.IsErased, "Changed original on copy update.");
            Verify(tr, original, 50);
            var copied = Contents(tr, copy);
            Check(!copied.OfType<MText>().Any() && copied.OfType<DBText>().Single().Position.IsEqualTo(P(5450, 6400)), "Hidden or moved notes.");
            Check(copied.OfType<Line>().Any(l => l.StartPoint.IsEqualTo(P(3000, 1750))), "Per-axis extension.");
            var column = source.OfType<BlockReference>().First(b => b.Name == "COLUMN");
            Append(tr, space, new BlockReference(P(5000, 5000), column.BlockTableRecord));
            text.UpgradeOpen();
            text.Erase();
            CalloutHelpers.SetAttributeValue(tr, grid, "CODE", "2B");
            var saved = CropViewStorage.ReadView(tr, copy);
            scan = Rebuild(tr, copy, saved);
            copied = Contents(tr, copy);
            Check(!copied.OfType<DBText>().Any() && !copied.OfType<MText>().Any(), "Removed note returned.");
            Check(copied.OfType<BlockReference>().Count(b => CalloutHelpers.GetAttributeValue(tr, b, "CODE") == "2B") == 2, "Changed code or overrides lost.");
            Check(scan.Geometry.OfType<BlockReference>().Count() == 4 && scan.Geometry.OfType<BlockReference>()
                .Any(b => b.Position == P(5000, 5000)), "Added column not detected.");
            Check(scan.Warnings.Any(s => s.Contains(text.Handle.ToString())), "Lost source override without a warning.");
            Check(!scan.Geometry.OfType<BlockReference>().Any(b => CropViewStorage.IsView(tr, b)), "Recursive views.");
            var before = copy.BlockTableRecord;
            using (var cancel = Db.TransactionManager.StartTransaction())
            {
                var temporary = new CropViewBuilder(Db, cancel, saved, CropViewScan.Read(cancel, Db, saved));
                temporary.Prepare();
                cancel.Abort();
            }
            Check(copy.BlockTableRecord == before && !before.IsErased, "Cancelled rebuild damaged prior view.");
        });

        [CommandMethod("CVTESTDYNAMIC")]
        public void Dynamic() => Run("dynamic", (tr, space) =>
        {
            string path = Environment.GetEnvironmentVariable("CALLOUT_DYNAMIC_SAMPLE");
            using (var source = new Database(false, true))
            {
                source.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                source.CloseInput(true);
                ObjectId dynamicId;
                using (var reader = source.TransactionManager.StartTransaction())
                {
                    var table = (BlockTable)reader.GetObject(source.BlockTableId, OpenMode.ForRead);
                    dynamicId = table.Cast<ObjectId>().First(id =>
                    {
                        var b = (BlockTableRecord)reader.GetObject(id, OpenMode.ForRead);
                        return b.IsDynamicBlock && !b.IsAnonymous;
                    });
                }
                using (var map = new IdMapping())
                {
                    source.WblockCloneObjects(new ObjectIdCollection { dynamicId }, Db.BlockTableId, map, DuplicateRecordCloning.Ignore, false);
                    var block = Append(tr, space, new BlockReference(P(4000, 5000), map.Lookup(dynamicId).Value) { Rotation = 0.3 });
                    var ext = block.GeometricExtents;
                    var view = Members(tr, space).OfType<BlockReference>().First(b => CropViewStorage.IsView(tr, b));
                    var settings = CropViewStorage.ReadView(tr, view);
                    settings.Rules.Columns = new[] { CalloutHelpers.GetEffectiveBlockName(tr, block) };
                    settings.Box = new CropBox(P((ext.MinPoint.X + ext.MaxPoint.X) / 2, ext.MinPoint.Y - 1),
                        P(ext.MaxPoint.X + 1, ext.MaxPoint.Y + 1));
                    Rebuild(tr, view, settings);
                    var nested = Contents(tr, view).OfType<BlockReference>().Single(b => !CalloutCropStorage.GetSpatialFilterId(tr, b).IsNull);
                    var clone = Contents(tr, nested).OfType<BlockReference>().Single();
                    Check(clone.IsDynamicBlock && clone.DynamicBlockTableRecord == block.DynamicBlockTableRecord &&
                        Near(clone.Rotation, 0.3) && clone.Position.IsEqualTo(block.Position), "Lost dynamic column.");
                    Check(clone.DynamicBlockReferencePropertyCollection.Cast<DynamicBlockReferenceProperty>().Select(p => p.Value)
                        .SequenceEqual(block.DynamicBlockReferencePropertyCollection.Cast<DynamicBlockReferenceProperty>().Select(p => p.Value)), "Dynamic state changed.");
                }
            }
        });

        private static void Verify(Transaction tr, BlockReference view, double scale)
        {
            var settings = CropViewStorage.ReadView(tr, view);
            Check(settings.Rules.Tag == "CODE" && Near(settings.TargetScale, scale) && Near(settings.SourceScale, 100), "Settings did not persist.");
            Check(settings.Rules.Patterns.SequenceEqual(new[] { "ANSI31" }) && settings.Rules.Columns.SequenceEqual(new[] { "COLUMN" }),
                "Sample filters lost.");
            Check(settings.MatchedHeads.Count == 4 && settings.MatchedHeads.Values.SelectMany(pair => pair).Count(h => h != null) == 4,
                "Source grid links lost.");
            Check(view.Position.IsEqualTo(P(26000, 2000)) && view.ScaleFactors.IsEqualTo(new Scale3d(1)), "Insert transform.");
            Check(P(1000, 2000).TransformBy(view.BlockTransform).IsEqualTo(view.Position), "Lower left moved.");
            var items = Contents(tr, view);
            var nested = items.OfType<BlockReference>().Single(b => !CalloutCropStorage.GetSpatialFilterId(tr, b).IsNull);
            var filter = (SpatialFilter)tr.GetObject(CalloutCropStorage.GetSpatialFilterId(tr, nested), OpenMode.ForRead);
            Check(filter.Definition.Enabled && !filter.Inverted && filter.Definition.GetPoints().Count >= 2, "No geometry XCLIP.");
            var geometry = Contents(tr, nested);
            Check(geometry.Length == 10 && geometry.OfType<BlockReference>().Count() == 5, "Geometry count " + geometry.Length);
            Check(geometry.OfType<BlockReference>().Any(b => b.Position.IsEqualTo(P(900, 6000))), "Outside insertion point.");
            Check(geometry.OfType<Polyline>().Any(p => Near(p.Area, 4000 * 200)), "Wall size.");
            var hatch = geometry.OfType<Hatch>().Single();
            Check(!hatch.Associative && hatch.NumberOfLoops == 2 && Near(hatch.PatternAngle, 0.17) && Near(hatch.PatternScale, 30)
                && hatch.Origin.IsEqualTo(new Point2d(101, 157)), "Hatch origin/scale/angle/loops.");
            var note = items.OfType<DBText>().Single(t => t.TextString == "P.02");
            Check(items.OfType<DBText>().Count() == 2 && Near(note.Height, 2.5 * scale) && Near(note.Rotation, 0.15) &&
                note.Position.IsEqualTo(P(5400, 6500)), "Text scale or anchor.");
            var m = items.OfType<MText>().Single();
            Check(m.Location.IsEqualTo(P(5300, 5900)) && Near(m.TextHeight, 2.5 * scale) && Near(m.Width, 24 * scale), "MTEXT.");
            var lines = items.OfType<Line>().ToArray();
            Check(lines.Length == 4 && lines.Any(l => l.StartPoint.IsEqualTo(P(3000, 2000)) &&
                l.EndPoint.IsEqualTo(P(3000, 10000 + 3 * scale))), "Grid line or gap.");
            var heads = items.OfType<BlockReference>().Where(b => b.ObjectId != nested.ObjectId)
                .ToDictionary(b => CalloutHelpers.GetAttributeValue(tr, b, "CODE"));
            Check(heads.Count == 4 && new[] { "2", "3", "B", "C" }.All(heads.ContainsKey), "Incorrect axis labels.");
            var symbol = heads["2"];
            Check(Near(symbol.ScaleFactors.X, scale / 100) && P(120, 80).TransformBy(symbol.BlockTransform)
                .IsEqualTo(P(3000, 10000 + 7 * scale)), "Rim alignment.");
            var attribute = (AttributeReference)tr.GetObject(symbol.AttributeCollection[0], OpenMode.ForRead);
            Check(attribute.Position.IsEqualTo(P(40, -20).TransformBy(symbol.BlockTransform)) &&
                Near(attribute.Height, 2.2 * scale), "Attribute transform " + attribute.Position + " height " + attribute.Height);
            Check(!items.Any(e => e is Dimension), "Dimension leaked.");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Callout.Services;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception = System.Exception;

namespace Callout.CropViews
{
    public sealed class CropViewCommands
    {
        private Database db;
        private Editor editor;

        [CommandMethod("CROPVIEW", CommandFlags.Modal)]
        public void Create() => Run(() =>
        {
            var settings = new CropViewSettings { Drawing = db.FingerprintGuid, Box = Rectangle("vùng Crop") };
            using (var tr = db.TransactionManager.StartTransaction())
            {
                settings.Rules = CropViewStorage.ReadRules(tr, db);
                settings.SourceScale = CalloutHelpers.GetScaleFromTitleBlockAtPosition(db, tr, settings.Box.Center) ?? 100;
                tr.Commit();
            }
            Scale(settings);
            Place(settings);
        });

        [CommandMethod("CROPVIEWSETUP", CommandFlags.Modal)]
        public void Setup() => Run(() =>
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var rules = Samples(tr, CropViewStorage.ReadRules(tr, db));
                CropViewStorage.WriteRules(tr, db, rules);
                tr.Commit();
            }
            editor.WriteMessage("\nĐã lưu bộ lọc trong DWG. Dùng CROPVIEWEDIT → Filters để áp dụng cho view cũ.");
        });

        [CommandMethod("CROPVIEWEDIT", CommandFlags.Modal)]
        public void Edit() => Run(() =>
        {
            ObjectId id = Pick("Chọn Crop View");
            CropViewSettings settings;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                settings = CropViewStorage.ReadView(tr, View(tr, id));
                tr.Commit();
            }
            string action = Choice("Chỉnh Crop View", "Region Scale Grid Boundary Hide Show Offset Filters Scope Duplicate Refresh", "Region");
            switch (action)
            {
                case "Region": settings.Box = Rectangle("vùng Crop mới trên nguồn"); break;
                case "Scale": Scale(settings); break;
                case "Grid": Grid(settings); break;
                case "Boundary": settings.Boundary = !settings.Boundary; break;
                case "Hide":
                    foreach (var item in Selection("Chọn đối tượng cần ẩn trên mặt bằng gốc", false))
                        if (!settings.Hidden.Contains(item.Handle.ToString())) settings.Hidden.Add(item.Handle.ToString());
                    break;
                case "Show": settings.Hidden.Clear(); break;
                case "Offset": Offset(settings); break;
                case "Filters":
                    using (var tr = db.TransactionManager.StartTransaction())
                        settings.Rules = CropViewStorage.ReadRules(tr, db);
                    break;
                case "Scope": Scope(settings); break;
                case "Duplicate": Place(settings); return;
            }
            Rebuild(id, settings);
        });

        [CommandMethod("CROPVIEWREFRESH", CommandFlags.Modal)]
        public void Refresh() => Run(() =>
        {
            int count = 0;
            foreach (var id in Selection("Chọn các Crop View cần cập nhật", false))
            {
                try
                {
                    if (Rebuild(id, null)) count++;
                }
                catch (Exception ex) { editor.WriteMessage($"\nGiữ nguyên #{id.Handle}. {ex.Message}"); }
            }
            editor.WriteMessage($"\nĐã cập nhật {count} Crop View.");
        });

        private void Run(Action action)
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            db = document.Database;
            editor = document.Editor;
            try
            {
                if (db.CurrentSpaceId != SymbolUtilityServices.GetBlockModelSpaceId(db) || !db.TileMode)
                    throw new InvalidOperationException("Chuyển sang thẻ Model để dùng Crop View.");
                action();
            }
            catch (OperationCanceledException) { editor.WriteMessage("\nĐã hủy Crop View."); }
            catch (Exception ex) { editor.WriteMessage("\n[Crop View] " + ex.Message); }
        }

        private bool Rebuild(ObjectId id, CropViewSettings settings)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference block) ||
                    !CropViewStorage.IsView(tr, block)) return false;
                if (settings == null) settings = CropViewStorage.ReadView(tr, block);
                var scan = CropViewScan.Read(tr, db, settings);
                var builder = new CropViewBuilder(db, tr, settings, scan);
                builder.Prepare();
                builder.Publish(block.Position, block);
                tr.Commit();
                Report(settings, scan);
                return true;
            }
        }

        private void Place(CropViewSettings settings)
        {
            bool saveRules = false;
            while (true)
            {
                string action;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var scan = CropViewScan.Read(tr, db, settings);
                    var builder = new CropViewBuilder(db, tr, settings, scan);
                    if (!scan.Empty) builder.Prepare();
                    Report(settings, scan);
                    if (scan.Empty) editor.WriteMessage("\nChưa có đối tượng phù hợp. Chọn Filters để khai báo mẫu.");
                    action = Choice("Xem trước", "Place Grid Scale Scope Filters", scan.Empty ? "Filters" : "Place");
                    if (action == "Place")
                    {
                        if (scan.Empty) throw new InvalidOperationException("Không có đối tượng phù hợp.");
                        using (var jig = new CropViewJig(builder.Definition.ObjectId, settings.Box))
                        {
                            if (editor.Drag(jig).Status != PromptStatus.OK) throw new OperationCanceledException();
                            builder.Publish(jig.Position);
                        }
                        if (saveRules) CropViewStorage.WriteRules(tr, db, settings.Rules);
                        tr.Commit();
                        editor.WriteMessage("\nĐã tạo Crop View. Dùng CROPVIEWEDIT hoặc CROPVIEWREFRESH để cập nhật.");
                        return;
                    }
                    // Discard the entire provisional definition before retrying with new inputs.
                }
                if (action == "Grid") Grid(settings);
                else if (action == "Scale") Scale(settings);
                else if (action == "Scope") Scope(settings);
                else if (action == "Filters")
                {
                    using (var tr = db.TransactionManager.StartTransaction())
                        settings.Rules = Samples(tr, settings.Rules);
                    saveRules = true;
                }
            }
        }

        private void Report(CropViewSettings settings, CropViewScan scan)
        {
            editor.WriteMessage($"\n1:{settings.SourceScale:g} → 1:{settings.TargetScale:g}. Hình ×1, chữ và ký hiệu ×{settings.Factor:g}." +
                $"\nTường {scan.Geometry.Count(e => e is Curve)}, hatch {scan.Geometry.Count(e => e is Hatch)}, " +
                $"cột {scan.Geometry.Count(e => e is BlockReference)}, chữ {scan.Notes.Count}, trục {scan.Axes.Count} " +
                $"[{string.Join(", ", scan.Axes.Select(a => a.Code ?? "-"))}].");
            if (scan.IgnoredBlocks > 0) editor.WriteMessage($"\nBỏ qua {scan.IgnoredBlocks} block ngoài bộ lọc. Không quét mặt bằng lồng trong block.");
            foreach (var warning in scan.Warnings) editor.WriteMessage("\n! " + warning);
        }

        private void Scale(CropViewSettings settings)
        {
            settings.SourceScale = Number("Mẫu số tỷ lệ nguồn 1/", settings.SourceScale);
            var options = new PromptDoubleOptions("\nMẫu số tỷ lệ đích 1/ hoặc đọc từ khung CT2")
            {
                DefaultValue = settings.TargetScale, UseDefaultValue = true, AllowNegative = false, AllowZero = false
            };
            options.Keywords.Add("Frame");
            var value = editor.GetDouble(options);
            if (value.Status == PromptStatus.Keyword)
            {
                var p = Point("Chọn một điểm trong khung đích CT2");
                using (var tr = db.TransactionManager.StartTransaction())
                    settings.TargetScale = CalloutHelpers.GetScaleFromTitleBlockAtPosition(db, tr, p) ??
                        throw new InvalidOperationException("Không đọc được tỷ lệ. Hãy cấu hình CT2 hoặc nhập mẫu số.");
            }
            else
            {
                Require(value);
                settings.TargetScale = value.Value;
            }
        }

        private void Scope(CropViewSettings settings)
        {
            settings.Scope = Choice("Phạm vi tìm trục và ký hiệu", "Window All", "Window") == "All"
                ? null : Rectangle("phạm vi chứa cả đường trục và đầu trục nguồn");
        }

        private void Grid(CropViewSettings settings)
        {
            string mode = Choice("Chỉnh lưới trục", "All Single Gap Reset", "All");
            if (mode == "Gap")
            {
                settings.Rules.PaperGap = Number("Khe từ biên tới vành, mm giấy", settings.Rules.PaperGap, true);
                return;
            }
            if (mode == "Reset")
            {
                settings.Axes.Clear();
                settings.Ends = GridEnds.Source;
                return;
            }
            string handle = null;
            if (mode == "Single")
            {
                var id = Pick("Chọn đường trục trên mặt bằng gốc");
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var line = tr.GetObject(id, OpenMode.ForRead) as Curve;
                    if (line == null || !CropRules.Matches(settings.Rules.Axes, line.Layer))
                        throw new InvalidOperationException("Đường đã chọn không thuộc nhóm trục.");
                }
                handle = id.Handle.ToString();
            }
            var ends = (GridEnds)Enum.Parse(typeof(GridEnds), Choice("Đầu ký hiệu theo hướng vẽ trục", "Source Start End Both None", "Source"));
            if (handle == null)
            {
                settings.Ends = ends;
                settings.Axes.Clear();
                return;
            }
            var edit = new AxisEdit { Ends = ends };
            if (ends != GridEnds.None)
            {
                if (Choice("Ghép ký hiệu", "Auto Pick", "Auto") == "Pick")
                {
                    var id = Pick("Chọn block ký hiệu gốc");
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var symbol = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (symbol == null || !CropRules.Matches(settings.Rules.Symbols, CalloutHelpers.GetEffectiveBlockName(tr, symbol)))
                            throw new InvalidOperationException("Block không thuộc nhóm ký hiệu trục.");
                    }
                    edit.Symbol = id.Handle.ToString();
                }
                if (ends != GridEnds.End) edit.ExtraStart = Number("Dời thêm phía Start, mm giấy", 0, true);
                if (ends != GridEnds.Start) edit.ExtraEnd = Number("Dời thêm phía End, mm giấy", 0, true);
            }
            settings.Axes[handle] = edit;
        }

        private void Offset(CropViewSettings settings)
        {
            var id = Pick("Chọn TEXT hoặc MTEXT trên mặt bằng gốc");
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var note = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (!(note is DBText || note is MText) || !CropRules.Matches(settings.Rules.Notes, note.Layer))
                    throw new InvalidOperationException("Đối tượng không thuộc nhóm ghi chú.");
            }
            settings.NoteOffsets[id.Handle.ToString()] = new[] {
                Number("Dời X theo mm giấy", 0, true, true), Number("Dời Y theo mm giấy", 0, true, true) };
        }

        private CropRules Samples(Transaction tr, CropRules current)
        {
            if (Choice("Bộ lọc Crop View", "Samples Defaults", "Samples") == "Defaults") return new CropRules();
            editor.WriteMessage("\nChọn một hoặc nhiều mẫu cho từng nhóm. Enter giữ danh sách hiện tại.");
            current.Walls = Group(tr, "Nét tường", current.Walls, e => e is Line || e is Polyline || e is Arc || e is Circle);
            var hatches = Selection($"Hatch tường [{string.Join(", ", current.Hatches)}]", true);
            if (hatches.Length > 0)
            {
                var selected = hatches.Select(id => tr.GetObject(id, OpenMode.ForRead) as Hatch ??
                    throw new InvalidOperationException("Chỉ chọn hatch tường.")).ToArray();
                current.Hatches = selected.Select(h => h.Layer).Distinct().ToArray();
                current.Patterns = Choice("Lọc hatch theo", "Layer Pattern", "Layer") == "Layer"
                    ? Array.Empty<string>() : selected.Select(h => h.PatternName).Distinct().ToArray();
            }
            current.Columns = Group(tr, "Block cột", current.Columns, e => e is BlockReference);
            current.Notes = Group(tr, "TEXT/MTEXT", current.Notes, e => e is DBText || e is MText);
            current.Axes = Group(tr, "Đường trục", current.Axes, e => e is Line || e is Polyline);
            current.Symbols = Group(tr, "Block ký hiệu trục", current.Symbols, e => e is BlockReference);
            if (current.Walls.Intersect(current.Axes, StringComparer.OrdinalIgnoreCase).Any() ||
                current.Columns.Intersect(current.Symbols, StringComparer.OrdinalIgnoreCase).Any())
                throw new InvalidOperationException("Tách layer nét tường và trục, tên block cột và ký hiệu trục.");
            var tag = editor.GetString(new PromptStringOptions("\nTag Attribute mã trục, nhập * nếu chỉ có một tag")
                { DefaultValue = string.IsNullOrEmpty(current.Tag) ? "*" : current.Tag, UseDefaultValue = true });
            Require(tag);
            current.Tag = tag.StringResult == "*" ? "" : tag.StringResult.Trim();
            current.PaperGap = Number("Khe từ biên tới vành, mm giấy", current.PaperGap, true);
            current.FallbackDiameter = Number("Đường kính dự phòng nếu không có Circle, mm giấy", current.FallbackDiameter);
            return current;
        }

        private string[] Group(Transaction tr, string message, string[] current, Func<Entity, bool> valid)
        {
            var ids = Selection($"{message} [{string.Join(", ", current)}]", true);
            if (ids.Length == 0) return current;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
            {
                var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                if (!valid(e) || e is BlockReference view && CropViewStorage.IsView(tr, view))
                    throw new InvalidOperationException("Mẫu không hợp lệ cho nhóm " + message);
                names.Add(e is BlockReference block ? CalloutHelpers.GetEffectiveBlockName(tr, block) : e.Layer);
            }
            return names.ToArray();
        }

        private BlockReference View(Transaction tr, ObjectId id) =>
            tr.GetObject(id, OpenMode.ForRead) as BlockReference ?? throw new InvalidOperationException("Hãy chọn block Crop View.");

        private ObjectId[] Selection(string message, bool allowEmpty)
        {
            var result = editor.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n" + message + ": " });
            if (allowEmpty && (result.Status == PromptStatus.None || result.Status == PromptStatus.Error)) return Array.Empty<ObjectId>();
            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
            return result.Value.GetObjectIds();
        }

        private ObjectId Pick(string message)
        {
            var result = editor.GetEntity("\n" + message + ": ");
            Require(result);
            return result.ObjectId;
        }

        private Point3d Point(string message)
        {
            var result = editor.GetPoint("\n" + message + ": ");
            Require(result);
            return result.Value.TransformBy(editor.CurrentUserCoordinateSystem);
        }

        private CropBox Rectangle(string message)
        {
            var a = Point("Góc thứ nhất " + message);
            var b = editor.GetCorner("\nGóc đối diện: ", a.TransformBy(editor.CurrentUserCoordinateSystem.Inverse()));
            Require(b);
            return new CropBox(a, b.Value.TransformBy(editor.CurrentUserCoordinateSystem));
        }

        private string Choice(string message, string choices, string initial)
        {
            var options = new PromptKeywordOptions("\n" + message + " [" + choices.Replace(' ', '/') + "]", choices) { AllowNone = true };
            options.Keywords.Default = initial;
            var result = editor.GetKeywords(options);
            if (result.Status == PromptStatus.None) return initial;
            Require(result);
            return result.StringResult;
        }

        private double Number(string message, double initial, bool zero = false, bool negative = false)
        {
            var result = editor.GetDouble(new PromptDoubleOptions("\n" + message)
                { DefaultValue = initial, UseDefaultValue = true, AllowZero = zero, AllowNegative = negative });
            Require(result);
            return result.Value;
        }

        private static void Require(PromptResult value)
        {
            if (value.Status != PromptStatus.OK) throw new OperationCanceledException();
        }
    }

    internal sealed class CropViewJig : DrawJig, IDisposable
    {
        private readonly BlockReference preview;
        private readonly Polyline outline;
        public Point3d Position => preview.Position;

        public CropViewJig(ObjectId definition, CropBox box)
        {
            preview = new BlockReference(box.Origin, definition);
            outline = box.Outline();
            outline.ColorIndex = 2;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var point = prompts.AcquirePoint(new JigPromptPointOptions("\nĐặt góc dưới trái Crop View: ")
            { UserInputControls = UserInputControls.Accept3dCoordinates });
            if (point.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            var target = new Point3d(point.Value.X, point.Value.Y, 0);
            if (target.IsEqualTo(Position)) return SamplerStatus.NoChange;
            outline.TransformBy(Matrix3d.Displacement(target - Position));
            preview.Position = target;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw)
        {
            preview.WorldDraw(draw);
            draw.Geometry.Draw(outline);
            return true;
        }

        public void Dispose()
        {
            preview.Dispose();
            outline.Dispose();
        }
    }
}

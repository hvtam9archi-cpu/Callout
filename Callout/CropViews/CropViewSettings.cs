using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Callout.Logic;

namespace Callout.CropViews
{
    [Serializable]
    internal sealed class CropBox
    {
        public double Left, Bottom, Right, Top;
        public const double Tolerance = 1e-6;

        public CropBox(Point3d a, Point3d b)
        {
            Left = Math.Min(a.X, b.X);
            Bottom = Math.Min(a.Y, b.Y);
            Right = Math.Max(a.X, b.X);
            Top = Math.Max(a.Y, b.Y);
            Validate();
        }

        public void Validate()
        {
            if (!(Right - Left > Tolerance && Top - Bottom > Tolerance) ||
                double.IsInfinity(Right - Left) || double.IsInfinity(Top - Bottom))
                throw new InvalidOperationException("Hai góc phải tạo thành hình chữ nhật có diện tích dương.");
        }

        public Point3d Origin => new Point3d(Left, Bottom, 0);
        public Point3d Center => new Point3d((Left + Right) / 2, (Bottom + Top) / 2, 0);
        public bool Contains(Point3d p, double margin = Tolerance) =>
            p.X >= Left - margin && p.X <= Right + margin && p.Y >= Bottom - margin && p.Y <= Top + margin;

        public bool Intersects(Extents3d ext) => ext.MaxPoint.X >= Left && ext.MinPoint.X <= Right &&
            ext.MaxPoint.Y >= Bottom && ext.MinPoint.Y <= Top;

        public Polyline Outline()
        {
            var line = new Polyline(4);
            line.AddVertexAt(0, new Point2d(Left, Bottom), 0, 0, 0);
            line.AddVertexAt(1, new Point2d(Right, Bottom), 0, 0, 0);
            line.AddVertexAt(2, new Point2d(Right, Top), 0, 0, 0);
            line.AddVertexAt(3, new Point2d(Left, Top), 0, 0, 0);
            line.Closed = true;
            return line;
        }

        // Intersect the finite segment with each pair of parallel sides.
        public bool Clip(Point3d a, Point3d b, out Point3d first, out Point3d last)
        {
            Vector3d delta = b - a;
            double lo = 0, hi = 1;
            first = last = a;
            if (!Trim(a.X, delta.X, Left, Right, ref lo, ref hi) ||
                !Trim(a.Y, delta.Y, Bottom, Top, ref lo, ref hi)) return false;
            first = a + delta * lo;
            last = a + delta * hi;
            return first.DistanceTo(last) > Tolerance && Contains(a + delta * ((lo + hi) / 2), -Tolerance);
        }

        private static bool Trim(double origin, double delta, double min, double max, ref double lo, ref double hi)
        {
            if (Math.Abs(delta) < Tolerance) return origin >= min && origin <= max;
            double a = (min - origin) / delta, b = (max - origin) / delta;
            lo = Math.Max(lo, Math.Min(a, b));
            hi = Math.Min(hi, Math.Max(a, b));
            return hi > lo;
        }
    }

    [Serializable]
    internal sealed class CropRules
    {
        public string[] Walls = { "WALL", "A-WALL", "TUONG", "TƯỜNG" };
        public string[] Hatches = { "WALL", "A-WALL", "A-WALL-PATT", "TUONG", "TƯỜNG" };
        public string[] Patterns = Array.Empty<string>();
        public string[] Columns = { "COLUMN", "COL", "COT", "CỘT", "S-COLS" };
        public string[] Notes = { "TEXT", "A-TEXT", "A-ANNO-TEXT", "NOTE", "CHU", "CHỮ" };
        public string[] Axes = { "GRID", "AXIS", "A-GRID", "S-GRID", "TRUC", "TRỤC" };
        public string[] Symbols = { "GRID", "AXIS", "GRID_HEAD", "GRID_BUBBLE", "TRUC", "TRỤC" };
        public string Tag = "";
        public double PaperGap = 3;
        public double FallbackDiameter = 8;

        public static bool Matches(string[] names, string value) => names.Contains(value, StringComparer.OrdinalIgnoreCase);
    }

    internal enum GridEnds { Source, Start, End, Both, None }

    [Serializable]
    internal sealed class AxisEdit
    {
        public GridEnds Ends;
        public string Symbol;
        public double ExtraStart, ExtraEnd;
    }

    [Serializable]
    internal sealed class CropViewSettings
    {
        public string Drawing;
        public CropBox Box, Scope;
        public CropRules Rules = new CropRules();
        public double SourceScale = 100, TargetScale = 50;
        public double Factor => TargetScale / SourceScale;
        public bool Boundary;
        public GridEnds Ends;
        public List<string> Hidden = new List<string>();
        public Dictionary<string, AxisEdit> Axes = new Dictionary<string, AxisEdit>();
        public Dictionary<string, string[]> MatchedHeads = new Dictionary<string, string[]>();
        public Dictionary<string, double[]> NoteOffsets = new Dictionary<string, double[]>();

        public void Validate(Database db)
        {
            if (Drawing != db.FingerprintGuid)
                throw new InvalidOperationException("Crop View thuộc DWG khác. Hãy cập nhật trong bản vẽ nguồn.");
            Box.Validate();
            Scope?.Validate();
            if (!(SourceScale > 0 && TargetScale > 0 && Factor > 0 && Rules.PaperGap >= 0 && Rules.FallbackDiameter > 0)
                || double.IsInfinity(Factor + SourceScale + TargetScale + Rules.PaperGap + Rules.FallbackDiameter))
                throw new InvalidOperationException("Tỷ lệ hoặc kích thước ký hiệu không hợp lệ.");
        }
    }

    // Keep settings on the INSERT, so ordinary COPY and MOVE can be edited independently.
    // Source handles are meaningful only in the original DWG. They must not pull source objects into WBLOCK.
    internal static class CropViewStorage
    {
        private const string ViewKey = "TH_CROPVIEW_V1";
        private const string RulesKey = "TH_CROPVIEW_RULES_V1";

        public static bool IsView(Transaction tr, BlockReference block) =>
            CalloutObjectAccess.Read<DBDictionary>(tr, block.ExtensionDictionary, block.Database)?.Contains(ViewKey) == true;

        public static CropViewSettings ReadView(Transaction tr, BlockReference view)
        {
            if (!IsView(tr, view)) throw new InvalidOperationException("Hãy chọn block tạo bằng CROPVIEW.");
            var settings = Read<CropViewSettings>(tr, view.ExtensionDictionary, ViewKey);
            settings.Validate(view.Database);
            return settings;
        }

        public static void WriteView(Transaction tr, BlockReference view, CropViewSettings settings)
        {
            if (view.ExtensionDictionary.IsNull) view.CreateExtensionDictionary();
            Write(tr, view.ExtensionDictionary, ViewKey, settings);
        }

        public static CropRules ReadRules(Transaction tr, Database db) =>
            Read<CropRules>(tr, db.NamedObjectsDictionaryId, RulesKey) ?? new CropRules();

        public static void WriteRules(Transaction tr, Database db, CropRules rules) =>
            Write(tr, db.NamedObjectsDictionaryId, RulesKey, rules);

        private static T Read<T>(Transaction tr, ObjectId owner, string key) where T : class
        {
            var dictionary = (DBDictionary)tr.GetObject(owner, OpenMode.ForRead);
            if (!dictionary.Contains(key)) return null;
            var record = (Xrecord)tr.GetObject(dictionary.GetAt(key), OpenMode.ForRead);
            using (var stream = new MemoryStream())
            using (var data = record.Data)
            {
                foreach (TypedValue value in data)
                {
                    var bytes = (byte[])value.Value;
                    stream.Write(bytes, 0, bytes.Length);
                }
                stream.Position = 0;
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        private static void Write<T>(Transaction tr, ObjectId owner, string key, T item)
        {
            var dictionary = (DBDictionary)tr.GetObject(owner, OpenMode.ForWrite);
            Xrecord record;
            if (dictionary.Contains(key)) record = (Xrecord)tr.GetObject(dictionary.GetAt(key), OpenMode.ForWrite);
            else
            {
                record = new Xrecord();
                dictionary.SetAt(key, record);
                tr.AddNewlyCreatedDBObject(record, true);
            }
            using (var stream = new MemoryStream())
            using (var data = new ResultBuffer())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, item);
                stream.Position = 0;
                while (stream.Position < stream.Length)
                {
                    var chunk = new byte[Math.Min(127, stream.Length - stream.Position)];
                    stream.Read(chunk, 0, chunk.Length);
                    data.Add(new TypedValue((int)DxfCode.BinaryChunk, chunk));
                }
                record.Data = data;
            }
        }
    }
}

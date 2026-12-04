using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Callout.Logic;
using Callout.Services;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Callout.NativeTests
{
    public class ErasedReferenceTests
    {
        private static readonly Type Links = typeof(CalloutCoreLogic).Assembly.GetType("Callout.Logic.CalloutLeaderLinks", true);
        private static readonly Type Crops = typeof(CalloutCoreLogic).Assembly.GetType("Callout.Logic.CalloutCropStorage", true);
        private static readonly MethodInfo SyncLeaders = Links.GetMethod("Synchronize");
        private static readonly MethodInfo SyncChangedLeaders = Links.GetMethod("SynchronizeChanged");
        private static readonly MethodInfo SyncCrops = Crops.GetMethod("Synchronize");
        private static ObjectId saveHealthyLeader, saveStaleDictionary;
        private static int quickSaveCount;
        private static string saveFailure;

        [CommandMethod("CTERASEDSAVESETUP", CommandFlags.Modal)]
        public void SetupSaves()
        {
            try
            {
                Document document = Application.DocumentManager.MdiActiveDocument;
                Database db = document.Database;
                quickSaveCount = 0;
                saveFailure = null;
                CalloutWatcher.Initialize();
                document.CommandEnded += CountQuickSave;
                ObjectId stale = LeaderLinkTests.Create(db);
                saveHealthyLeader = LeaderLinkTests.Create(db);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                    saveStaleDictionary = ((Polyline)tr.GetObject(stale, OpenMode.ForRead)).ExtensionDictionary;
                Erase(db, saveStaleDictionary);
                MoveStart(db, saveHealthyLeader, new Point2d(-105, 65));
            }
            catch (System.Exception ex) { saveFailure = ex.ToString(); }
        }

        private static void CountQuickSave(object sender, CommandEventArgs args)
        {
            if (string.Equals(args.GlobalCommandName, "QSAVE", StringComparison.OrdinalIgnoreCase)) quickSaveCount++;
        }

        [CommandMethod("CTERASEDSAVECHECK", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
        public void CheckSaves()
        {
            string output = Environment.GetEnvironmentVariable("CALLOUT_TEST_OUTPUT");
            Document document = Application.DocumentManager.MdiActiveDocument;
            try
            {
                Check(saveFailure == null, "Save fixture failed: " + saveFailure);
                Check(quickSaveCount >= 3, "Three native QSAVE commands did not finish.");
                Check(!string.IsNullOrEmpty(document.Database.Filename) && File.Exists(document.Database.Filename), "Native SAVEAS/QSAVE did not create a drawing.");
                Check(Path.GetFullPath(document.Database.Filename).StartsWith(Path.GetFullPath(output) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase), "Saved drawing is outside the disposable test output.");
                Check(saveStaleDictionary.IsErased, "Saving resurrected erased metadata.");
                AssertMarkerPosition(document.Database, saveHealthyLeader);
                File.WriteAllText(Path.Combine(output, "erased-save-commands.txt"),
                    "PASS: SAVEAS and three native QSAVE commands with erased leader metadata; healthy marker updates; erased dictionary stays erased.");
            }
            catch (System.Exception ex)
            {
                File.WriteAllText(Path.Combine(output, "erased-save-commands.txt"), "FAIL: " + ex);
            }
            finally
            {
                document.CommandEnded -= CountQuickSave;
                CalloutWatcher.Terminate();
            }
        }

        public static void Run(string output)
        {
            var failures = new List<string>();
            RunCase("erased crop owner and live filter descendants", CheckErasedCropOwner, failures);
            RunCase("erased filter dictionary", CheckErasedFilters, failures);
            RunCase("erased crop reference record", CheckErasedCropRecord, failures);
            RunCase("erased leader dictionary alongside healthy leader", CheckErasedLeaderDictionary, failures);
            RunCase("erased marker replacement and erased leader", CheckErasedMarkerAndLeader, failures);
            RunCase("erased block definition with effectively erased child", CheckErasedDefinition, failures);
            RunCase("erased CT1 title dictionary alongside healthy mapping", CheckErasedMapping, failures);
            string result = failures.Count == 0
                ? "PASS: seven erased-reference scenarios; erased owners/dictionaries/records/markers/block definitions and CT1 title mappings; healthy links continue synchronizing."
                : "FAIL: " + string.Join(Environment.NewLine, failures);
            File.WriteAllText(Path.Combine(output, "erased-references.txt"), result);
            if (failures.Count != 0) throw new InvalidOperationException(result);
        }

        private static void CheckErasedCropOwner()
        {
            using (var db = new Database(true, true))
            {
                ObjectId erased = CropRoundTripTests.CreateClippedBlock(db, Matrix3d.Identity);
                ObjectId healthy = Clone(db, erased);
                ObjectId[] chain = CropIds(db, erased);
                Erase(db, erased);
                // Erasing the owner can leave a child's IsErased false while its ancestor is erased.
                SynchronizeCrops(db, new[] { chain[2], chain[1], chain[0], erased, healthy });
                SynchronizeCrops(db, null);
                Check(erased.IsErased, "Synchronization resurrected an erased block.");
                CropRoundTripTests.AssertCrop(db, healthy);
            }
        }

        private static void CheckErasedFilters()
        {
            using (var db = new Database(true, true))
            {
                ObjectId block = CropRoundTripTests.CreateClippedBlock(db, Matrix3d.Identity);
                ObjectId[] chain = CropIds(db, block);
                Erase(db, chain[1]);
                SynchronizeCrops(db, new[] { chain[2], chain[1], chain[0], block });
                SynchronizeCrops(db, null);
                Check(chain[1].IsErased, "Synchronization resurrected an explicitly erased filter dictionary.");
                Check(chain[2].IsEffectivelyErased, "Synchronization resurrected the deleted crop.");
            }
        }

        private static void CheckErasedCropRecord()
        {
            using (var db = new Database(true, true))
            {
                ObjectId block = CropRoundTripTests.CreateClippedBlock(db, Matrix3d.Identity);
                ObjectId record;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var reference = (BlockReference)tr.GetObject(block, OpenMode.ForRead);
                    var dictionary = (DBDictionary)tr.GetObject(reference.ExtensionDictionary, OpenMode.ForRead);
                    record = dictionary.GetAt("TH_CALLOUT_CROP_REFS_V1");
                }
                Erase(db, record);
                SynchronizeCrops(db, new[] { block });
                SynchronizeCrops(db, null);
                Check(record.IsErased, "Synchronization unerased deleted metadata.");
            }
        }

        private static void CheckErasedLeaderDictionary()
        {
            using (var db = new Database(true, true))
            {
                ObjectId stale = LeaderLinkTests.Create(db), healthy = LeaderLinkTests.Create(db);
                ObjectId dictionary;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                    dictionary = ((Polyline)tr.GetObject(stale, OpenMode.ForRead)).ExtensionDictionary;
                Erase(db, dictionary);
                MoveStart(db, healthy, new Point2d(-75, 38));
                SynchronizeLeaders(db, new[] { stale, healthy });
                SynchronizeLeaders(db, null);
                AssertMarkerPosition(db, healthy);
                Check(dictionary.IsErased, "Synchronization unerased a deleted leader dictionary.");
            }
        }

        private static void CheckErasedMarkerAndLeader()
        {
            using (var db = new Database(true, true))
            {
                ObjectId leader = LeaderLinkTests.Create(db);
                ObjectId marker = MarkerIds(db, leader)[0];
                Erase(db, marker);
                MoveStart(db, leader, new Point2d(-65, 18));
                SynchronizeLeaders(db, new[] { marker, leader });
                Check(MarkerIds(db, leader)[0] != marker && marker.IsErased, "An erased marker was reused instead of replaced.");
                AssertMarkerPosition(db, leader);
                Erase(db, leader);
                SynchronizeLeaders(db, new[] { leader, marker });
                SynchronizeLeaders(db, null);
                Check(leader.IsErased, "Synchronization resurrected a deleted leader.");
            }
        }

        private static void CheckErasedDefinition()
        {
            using (var db = new Database(true, true))
            {
                ObjectId owner, child;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                    var definition = new BlockTableRecord { Name = "ERASED_CALLOUT_DEFINITION" };
                    table.Add(definition);
                    tr.AddNewlyCreatedDBObject(definition, true);
                    // A plain polyline suffices to exercise the layout/definition full scan.
                    var line = new Polyline(2);
                    line.AddVertexAt(0, Point2d.Origin, 0, 0, 0);
                    line.AddVertexAt(1, new Point2d(10, 0), 0, 0, 0);
                    definition.AppendEntity(line);
                    tr.AddNewlyCreatedDBObject(line, true);
                    owner = definition.ObjectId;
                    child = line.ObjectId;
                    definition.Erase();
                    tr.Commit();
                }
                SynchronizeCrops(db, null);
                SynchronizeLeaders(db, null);
                SynchronizeLeaders(db, new[] { child });
                Check(owner.IsErased && child.IsEffectivelyErased, "Erased ownership fixture was resurrected.");
            }
        }

        private static void CheckErasedMapping()
        {
            Type repository = typeof(CalloutCoreLogic).Assembly.GetType("Callout.Logic.CalloutMappingRepository", true);
            using (var db = new Database(true, true))
            {
                ObjectId sourceId, healthyTitle, dictionaryId;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                    var definition = new BlockTableRecord { Name = "ERASED_MAPPING_FIXTURE" };
                    table.Add(definition);
                    tr.AddNewlyCreatedDBObject(definition, true);
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var blocks = new BlockReference[4];
                    for (int i = 0; i < blocks.Length; i++)
                    {
                        blocks[i] = new BlockReference(new Point3d(i * 20, 0, 0), definition.ObjectId);
                        space.AppendEntity(blocks[i]);
                        tr.AddNewlyCreatedDBObject(blocks[i], true);
                    }
                    sourceId = blocks[0].ObjectId;
                    healthyTitle = blocks[3].ObjectId;
                    repository.GetMethod("Save").Invoke(null, new object[] { tr, blocks[2], sourceId, blocks[1].ObjectId });
                    repository.GetMethod("Save").Invoke(null, new object[] { tr, blocks[3], sourceId, blocks[1].ObjectId });
                    dictionaryId = blocks[2].ExtensionDictionary;
                    tr.Commit();
                }
                Erase(db, dictionaryId);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var mappings = (Dictionary<ObjectId, List<CalloutBubblePair>>)repository.GetMethod("Read").Invoke(null, new object[] { db, tr });
                    Check(mappings.Count == 1 && mappings.ContainsKey(sourceId) && mappings[sourceId].Count == 1 &&
                        mappings[sourceId][0].TitleBubbleId == healthyTitle, "Erased CT1 metadata prevented the healthy mapping from being read.");
                    Check(dictionaryId.IsErased, "Reading mappings resurrected erased metadata.");
                }
            }
        }

        private static ObjectId Clone(Database db, ObjectId id)
        {
            using (var mapping = new IdMapping())
            {
                db.DeepCloneObjects(new ObjectIdCollection(new[] { id }), db.CurrentSpaceId, mapping, false);
                return mapping.Lookup(id).Value;
            }
        }

        private static ObjectId[] CropIds(Database db, ObjectId id)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                var extension = (DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
                var filters = (DBDictionary)tr.GetObject(extension.GetAt("ACAD_FILTER"), OpenMode.ForRead);
                return new[] { extension.ObjectId, filters.ObjectId, filters.GetAt("SPATIAL") };
            }
        }

        private static ObjectId[] MarkerIds(Database db, ObjectId id)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var leader = (Polyline)tr.GetObject(id, OpenMode.ForRead);
                var dictionary = (DBDictionary)tr.GetObject(leader.ExtensionDictionary, OpenMode.ForRead);
                var record = (Xrecord)tr.GetObject(dictionary.GetAt("TH_CALLOUT_LEADER_V1"), OpenMode.ForRead);
                using (ResultBuffer buffer = record.Data)
                {
                    TypedValue[] values = buffer.AsArray();
                    return new[] { (ObjectId)values[1].Value, (ObjectId)values[2].Value };
                }
            }
        }

        private static void Erase(Database db, ObjectId id)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                tr.GetObject(id, OpenMode.ForWrite).Erase();
                tr.Commit();
            }
        }

        private static void MoveStart(Database db, ObjectId id, Point2d point)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ((Polyline)tr.GetObject(id, OpenMode.ForWrite)).SetPointAt(0, point);
                tr.Commit();
            }
        }

        private static void AssertMarkerPosition(Database db, ObjectId leaderId)
        {
            ObjectId markerId = MarkerIds(db, leaderId)[0];
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var leader = (Polyline)tr.GetObject(leaderId, OpenMode.ForRead);
                var marker = (Polyline)tr.GetObject(markerId, OpenMode.ForRead);
                Point3d center = marker.GetPoint3dAt(0) + (marker.GetPoint3dAt(1) - marker.GetPoint3dAt(0)) * 0.5;
                Check(center.DistanceTo(leader.StartPoint) < 1e-6, "A stale reference prevented the healthy leader from updating.");
            }
        }

        private static void SynchronizeCrops(Database db, ObjectId[] changed)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                SyncCrops.Invoke(null, new object[] { db, tr, changed });
                tr.Commit();
            }
        }

        private static void SynchronizeLeaders(Database db, ObjectId[] changed)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (changed == null) SyncLeaders.Invoke(null, new object[] { db, tr });
                else SyncChangedLeaders.Invoke(null, new object[] { db, tr, changed });
                tr.Commit();
            }
        }

        private static void RunCase(string name, Action action, List<string> failures)
        {
            try { action(); }
            catch (System.Exception ex)
            {
                while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                failures.Add(name + ": " + ex);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

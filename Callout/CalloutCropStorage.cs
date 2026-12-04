using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;

namespace Callout.Logic
{
    internal static class CalloutCropStorage
    {
        private const string ReferencesKey = "TH_CALLOUT_CROP_REFS_V1";
        private const short CurrentVersion = 1;
        private const string FilterDictionaryName = "ACAD_FILTER";
        private const string SpatialFilterName = "SPATIAL";
        public static ObjectId GetSpatialFilterId(Transaction transaction, BlockReference block)
        {
            var extension = CalloutObjectAccess.Read<DBDictionary>(transaction, block.ExtensionDictionary, block.Database);
            if (extension == null || !extension.Contains(FilterDictionaryName)) return ObjectId.Null;
            var filters = CalloutObjectAccess.Read<DBDictionary>(transaction, extension.GetAt(FilterDictionaryName), block.Database);
            if (filters == null || !filters.Contains(SpatialFilterName)) return ObjectId.Null;
            ObjectId filterId = filters.GetAt(SpatialFilterName);
            return CalloutObjectAccess.IsLive(filterId, block.Database) ? filterId : ObjectId.Null;
        }

        // A null set requests the one-time scan when a drawing is attached.
        // Later commands inspect only changed blocks and their filter objects.
        public static void Synchronize(Database database, Transaction transaction, IEnumerable<ObjectId> changedIds)
        {
            var blockIds = new HashSet<ObjectId>();
            var blockReferenceClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
            if (changedIds == null)
            {
                var table = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId recordId in table)
                {
                    var record = CalloutObjectAccess.Read<BlockTableRecord>(transaction, recordId, database);
                    if (record == null || record.IsFromExternalReference || record.IsFromOverlayReference) continue;
                    foreach (ObjectId id in record)
                    {
                        if (CalloutObjectAccess.IsLive(id, database) && id.ObjectClass.IsDerivedFrom(blockReferenceClass)) blockIds.Add(id);
                    }
                }
            }
            else
            {
                foreach (ObjectId changedId in changedIds)
                {
                    ObjectId id = changedId;
                    // SpatialFilter -> ACAD_FILTER -> extension dictionary -> block.
                    for (int depth = 0; depth < 4; depth++)
                    {
                        DBObject changed = CalloutObjectAccess.Read<DBObject>(transaction, id, database);
                        if (changed == null) break;
                        if (changed is BlockReference)
                        {
                            blockIds.Add(id);
                            break;
                        }
                        if (!(changed is SpatialFilter) && !(changed is DBDictionary)) break;
                        id = changed.OwnerId;
                    }
                }
            }

            foreach (ObjectId id in blockIds)
            {
                var block = CalloutObjectAccess.Read<BlockReference>(transaction, id, database);
                if (block == null) continue;
                var extension = CalloutObjectAccess.Read<DBDictionary>(transaction, block.ExtensionDictionary, database);
                if (extension == null) continue;
                // Only maintain clips registered by CT/CT1 or CTFIXCROP.
                if (!extension.Contains(ReferencesKey)) continue;
                EnsureCloneable(transaction, block, out bool changed);
                if (changed)
                {
                    if (!block.IsWriteEnabled) block.UpgradeOpen();
                    block.RecordGraphicsModified(true);
                }
            }
        }

        public static bool EnsureCloneable(Transaction transaction, BlockReference blockReference, out bool changed)
        {
            changed = false;
            if (!CalloutObjectAccess.IsLive(blockReference.ObjectId, blockReference.Database)) return false;
            var extensionDictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, blockReference.ExtensionDictionary, blockReference.Database);
            if (extensionDictionary == null || !extensionDictionary.Contains(FilterDictionaryName)) return false;
            var filterDictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, extensionDictionary.GetAt(FilterDictionaryName), blockReference.Database);
            if (filterDictionary == null || !filterDictionary.Contains(SpatialFilterName)) return false;

            ObjectId spatialFilterId = filterDictionary.GetAt(SpatialFilterName);
            var filter = CalloutObjectAccess.Read<SpatialFilter>(transaction, spatialFilterId, blockReference.Database);
            if (filter == null) return false;

            if (!extensionDictionary.TreatElementsAsHard)
            {
                if (!extensionDictionary.IsWriteEnabled) extensionDictionary.UpgradeOpen();
                extensionDictionary.TreatElementsAsHard = true;
                changed = true;
            }
            if (!filterDictionary.TreatElementsAsHard)
            {
                if (!filterDictionary.IsWriteEnabled) filterDictionary.UpgradeOpen();
                filterDictionary.TreatElementsAsHard = true;
                changed = true;
            }
            changed = EnsureReferences(transaction, extensionDictionary, filterDictionary.ObjectId, spatialFilterId) || changed;
            return true;
        }

        // Persistent hard pointers keep both levels of ACAD_FILTER/SPATIAL in
        // the WblockClone graph, including after a save/reopen or clipboard hop.
        public static bool EnsureReferences(Transaction transaction, DBDictionary extensionDictionary,
            ObjectId filterDictionaryId, ObjectId spatialFilterId)
        {
            Xrecord record = null;
            if (extensionDictionary.Contains(ReferencesKey))
            {
                record = CalloutObjectAccess.Read<Xrecord>(transaction, extensionDictionary.GetAt(ReferencesKey), extensionDictionary.Database);
                if (record == null) return false; // Explicitly removed metadata must stay removed.
                using (ResultBuffer buffer = record.Data)
                {
                    TypedValue[] values = buffer?.AsArray();
                    if (values != null && values.Length == 3 &&
                        values[0].TypeCode == (int)DxfCode.Int16 && Equals(values[0].Value, CurrentVersion) &&
                        values[1].TypeCode == (int)DxfCode.HardPointerId && Equals(values[1].Value, filterDictionaryId) &&
                        values[2].TypeCode == (int)DxfCode.HardPointerId && Equals(values[2].Value, spatialFilterId) &&
                        record.XlateReferences) return false;
                }
                record.UpgradeOpen();
            }

            using (ResultBuffer data = new ResultBuffer(
                new TypedValue((int)DxfCode.Int16, CurrentVersion),
                new TypedValue((int)DxfCode.HardPointerId, filterDictionaryId),
                new TypedValue((int)DxfCode.HardPointerId, spatialFilterId)))
            {
                if (record != null)
                {
                    record.Data = data;
                    record.XlateReferences = true;
                }
                else
                {
                    Xrecord created = new Xrecord { XlateReferences = true };
                    try
                    {
                        created.Data = data;
                        if (!extensionDictionary.IsWriteEnabled) extensionDictionary.UpgradeOpen();
                        extensionDictionary.SetAt(ReferencesKey, created);
                        transaction.AddNewlyCreatedDBObject(created, true);
                        created = null;
                    }
                    finally { created?.Dispose(); }
                }
            }
            return true;
        }
    }
}

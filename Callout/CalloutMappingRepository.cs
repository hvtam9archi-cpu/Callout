using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;

namespace Callout.Logic
{
    internal static class CalloutMappingRepository
    {
        private const string LinkKey = "TH_CALLOUT_LINK_V1";

        public static void Save(Transaction transaction, BlockReference titleBubble, ObjectId sourceId, ObjectId sourceBubbleId)
        {
            if (titleBubble.ExtensionDictionary.IsNull) titleBubble.CreateExtensionDictionary();
            DBDictionary dictionary = (DBDictionary)transaction.GetObject(titleBubble.ExtensionDictionary, OpenMode.ForWrite);
            Xrecord record = new Xrecord { XlateReferences = true };
            bool added = false;
            try
            {
                using (ResultBuffer data = new ResultBuffer(
                    new TypedValue((int)DxfCode.Int16, (short)1),
                    new TypedValue((int)DxfCode.SoftPointerId, sourceId),
                    new TypedValue((int)DxfCode.SoftPointerId, sourceBubbleId)))
                {
                    record.Data = data;
                }
                dictionary.SetAt(LinkKey, record);
                transaction.AddNewlyCreatedDBObject(record, true);
                added = true;
            }
            finally
            {
                if (!added) record.Dispose();
            }
        }

        public static Dictionary<ObjectId, List<CalloutBubblePair>> Read(Database database, Transaction transaction)
        {
            var mappings = new Dictionary<ObjectId, List<CalloutBubblePair>>();
            BlockTable table = CalloutObjectAccess.Read<BlockTable>(transaction, database.BlockTableId, database);
            if (table == null) return mappings;
            foreach (ObjectId spaceId in table)
            {
                BlockTableRecord space = CalloutObjectAccess.Read<BlockTableRecord>(transaction, spaceId, database);
                if (space == null || !space.IsLayout) continue;
                foreach (ObjectId id in space)
                {
                    if (!CalloutObjectAccess.IsClass(id, database, CalloutObjectAccess.BlockReferenceClass)) continue;
                    var titleBubble = CalloutObjectAccess.Read<BlockReference>(transaction, id, database);
                    if (!TryRead(transaction, titleBubble, out ObjectId sourceId, out CalloutBubblePair pair) ||
                        CalloutObjectAccess.Read<BlockReference>(transaction, sourceId, database) == null) continue;
                    if (!mappings.TryGetValue(sourceId, out List<CalloutBubblePair> pairs))
                    {
                        pairs = new List<CalloutBubblePair>();
                        mappings.Add(sourceId, pairs);
                    }
                    if (CalloutObjectAccess.Read<BlockReference>(transaction, pair.SourceBubbleId, database) == null)
                        pair.SourceBubbleId = ObjectId.Null;
                    pairs.Add(pair);
                }
            }
            return mappings;
        }

        internal static bool TryRead(Transaction transaction, BlockReference titleBubble, out ObjectId sourceId,
            out CalloutBubblePair pair)
        {
            sourceId = ObjectId.Null;
            pair = null;
            if (titleBubble == null) return false;
            Database database = titleBubble.Database;
            var dictionary = CalloutObjectAccess.Read<DBDictionary>(transaction, titleBubble.ExtensionDictionary, database);
            if (dictionary == null || !dictionary.Contains(LinkKey)) return false;
            var record = CalloutObjectAccess.Read<Xrecord>(transaction, dictionary.GetAt(LinkKey), database);
            if (record == null) return false;
            using (ResultBuffer data = record.Data)
            {
                TypedValue[] values = data?.AsArray();
                if (values == null || values.Length != 3 ||
                    values[0].TypeCode != (int)DxfCode.Int16 || !Equals(values[0].Value, (short)1) ||
                    values[1].TypeCode != (int)DxfCode.SoftPointerId ||
                    values[2].TypeCode != (int)DxfCode.SoftPointerId ||
                    !(values[1].Value is ObjectId source) || !(values[2].Value is ObjectId sourceBubble)) return false;
                sourceId = source;
                pair = new CalloutBubblePair { TitleBubbleId = titleBubble.ObjectId, SourceBubbleId = sourceBubble };
                return true;
            }
        }

    }
}

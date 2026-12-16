using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace Callout.Logic
{
    internal static class CalloutObjectAccess
    {
        public static readonly RXClass BlockReferenceClass = RXObject.GetClass(typeof(BlockReference));
        public static readonly RXClass PolylineClass = RXObject.GetClass(typeof(Polyline));
        public static readonly RXClass CircleClass = RXObject.GetClass(typeof(Circle));

        public static bool IsClass(ObjectId id, Database database, RXClass expected) =>
            !id.IsNull && id.IsValid && id.Database == database && !id.IsErased && id.ObjectClass.IsDerivedFrom(expected);

        public static bool IsLayerLocked(Transaction transaction, Entity entity) =>
            Read<LayerTableRecord>(transaction, entity.LayerId, entity.Database)?.IsLocked != false;

        // A child can report IsErased == false after its owning dictionary/block is erased.
        // Never open that child, or resurrect metadata removed by ERASE/XCLIP/Undo.
        public static bool IsLive(ObjectId id, Database database) =>
            !id.IsNull && id.IsValid && id.Database == database && !id.IsErased && !id.IsEffectivelyErased;

        public static T Read<T>(Transaction transaction, ObjectId id, Database database) where T : DBObject
        {
            if (!IsLive(id, database)) return null;
            try
            {
                return transaction.GetObject(id, OpenMode.ForRead, false, true) as T;
            }
            catch (Exception ex) when (ex.ErrorStatus == ErrorStatus.WasErased || ex.ErrorStatus == ErrorStatus.PermanentlyErased)
            {
                // A stale ID can survive a native command/Undo notification until it is opened.
                return null;
            }
        }
    }
}

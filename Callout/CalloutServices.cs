using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Callout.Services
{
    public static class CalloutConfig
    {
        public static string TitleBlockName { get; set; } = "";
        public static string SheetNumberTag { get; set; } = "";
        public static string ScaleTag { get; set; } = "";
    }

    public static class CalloutWatcher
    {
        private static bool _initialized = false;
        private static bool _isUpdating = false;
        private static readonly Dictionary<Database, CalloutPositionalUpdates> _positions = new Dictionary<Database, CalloutPositionalUpdates>();
        private static readonly HashSet<Database> _pendingDatabases = new HashSet<Database>();
        private static readonly HashSet<Database> _pendingLeaderDatabases = new HashSet<Database>();
        private static readonly Dictionary<Database, HashSet<ObjectId>> _changedLeaderIds = new Dictionary<Database, HashSet<ObjectId>>();
        private static readonly HashSet<Database> _pendingCropDatabases = new HashSet<Database>();
        private static readonly Dictionary<Database, HashSet<ObjectId>> _changedCropIds = new Dictionary<Database, HashSet<ObjectId>>();

        public static void Initialize()
        {
            if (_initialized) return;
            var docMgr = Application.DocumentManager;
            try
            {
                docMgr.DocumentCreated += DocMgr_DocumentCreated;
                docMgr.DocumentToBeDestroyed += DocMgr_DocumentToBeDestroyed;
                foreach (Document doc in docMgr)
                {
                    try
                    {
                        AttachToDocument(doc);
                    }
                    catch (Exception ex)
                    {
                        WriteError("Attach", ex);
                    }
                }
                Application.Idle += Application_Idle;
                _initialized = true;
            }
            catch (Exception ex)
            {
                Terminate();
                WriteError("Initialize", ex);
                throw;
            }
        }

        public static void Terminate()
        {
            Application.Idle -= Application_Idle;
            var docMgr = Application.DocumentManager;
            docMgr.DocumentCreated -= DocMgr_DocumentCreated;
            docMgr.DocumentToBeDestroyed -= DocMgr_DocumentToBeDestroyed;
            foreach (Document doc in docMgr)
            {
                try
                {
                    DetachFromDocument(doc);
                }
                catch (Exception ex)
                {
                    WriteError("Detach", ex);
                }
            }
            _positions.Clear();
            _pendingDatabases.Clear();
            _pendingLeaderDatabases.Clear();
            _changedLeaderIds.Clear();
            _pendingCropDatabases.Clear();
            _changedCropIds.Clear();
            _initialized = false;
        }

        public static void TriggerManualUpdate()
        {
            foreach (var entry in _positions)
            {
                entry.Value.Refresh();
                if (entry.Value.HasWork) _pendingDatabases.Add(entry.Key);
            }
        }

        private static void DocMgr_DocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            try
            {
                AttachToDocument(e.Document);
            }
            catch (Exception ex)
            {
                WriteError("DocumentCreated", ex);
            }
        }

        private static void DocMgr_DocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            try
            {
                DetachFromDocument(e.Document);
                _positions.Remove(e.Document.Database);
                _pendingDatabases.Remove(e.Document.Database);
                _pendingLeaderDatabases.Remove(e.Document.Database);
                _changedLeaderIds.Remove(e.Document.Database);
                _pendingCropDatabases.Remove(e.Document.Database);
                _changedCropIds.Remove(e.Document.Database);
            }
            catch (Exception ex)
            {
                WriteError("DocumentToBeDestroyed", ex);
            }
        }

        private static void AttachToDocument(Document doc)
        {
            doc.Database.ObjectAppended += Database_ObjectModified;
            doc.Database.ObjectModified += Database_ObjectModified;
            doc.Database.ObjectReappended += Database_ObjectModified;
            doc.Database.ObjectErased += Database_ObjectErased;
            doc.CommandEnded += Document_CommandFinished;
            doc.CommandCancelled += Document_CommandFinished;
            doc.CommandFailed += Document_CommandFinished;
            var positions = new CalloutPositionalUpdates();
            _positions[doc.Database] = positions;
            if (positions.HasWork) _pendingDatabases.Add(doc.Database);
            _pendingLeaderDatabases.Add(doc.Database);
            _pendingCropDatabases.Add(doc.Database);
        }

        private static void DetachFromDocument(Document doc)
        {
            doc.Database.ObjectAppended -= Database_ObjectModified;
            doc.Database.ObjectModified -= Database_ObjectModified;
            doc.Database.ObjectReappended -= Database_ObjectModified;
            doc.Database.ObjectErased -= Database_ObjectErased;
            doc.CommandEnded -= Document_CommandFinished;
            doc.CommandCancelled -= Document_CommandFinished;
            doc.CommandFailed -= Document_CommandFinished;
        }

        private static void Database_ObjectModified(object sender, ObjectEventArgs e)
        {
            try
            {
                if (_isUpdating) return;

                var database = sender as Database;
                DBObject obj = e.DBObject;
                if (database == null || database.IsDisposed || obj.ObjectId.IsNull) return;
                if (obj is SpatialFilter || obj is DBDictionary ||
                    (obj is BlockReference block && !block.ExtensionDictionary.IsNull))
                    QueueId(_changedCropIds, database, obj.ObjectId);
                if ((obj is Polyline || obj is BlockReference) && !obj.ExtensionDictionary.IsNull)
                    QueueId(_changedLeaderIds, database, obj.ObjectId);
                QueuePosition(database, obj);
            }
            catch (Exception ex)
            {
                WriteError("ObjectModified", ex);
            }
        }

        private static void Database_ObjectErased(object sender, ObjectErasedEventArgs e)
        {
            if (_isUpdating || !CalloutPositionalUpdates.IsConfigured || !(sender is Database database)) return;
            try { QueuePosition(database, e.DBObject, e.Erased); }
            catch (Exception ex) { WriteError("ObjectErased", ex); }
        }

        private static void QueuePosition(Database database, DBObject obj, bool erased = false)
        {
            if (!CalloutPositionalUpdates.IsConfigured || !_positions.TryGetValue(database, out var positions)) return;
            positions.Queue(obj, erased);
            if (positions.HasWork) _pendingDatabases.Add(database);
        }

        private static void QueueId(Dictionary<Database, HashSet<ObjectId>> queues, Database database, ObjectId id)
        {
            if (!queues.TryGetValue(database, out var ids)) queues[database] = ids = new HashSet<ObjectId>();
            ids.Add(id);
        }

        private static void Application_Idle(object sender, EventArgs e)
        {
            if (_isUpdating || (_pendingDatabases.Count == 0 && _pendingLeaderDatabases.Count == 0 && _changedLeaderIds.Count == 0 &&
                _pendingCropDatabases.Count == 0 && _changedCropIds.Count == 0)) return;

            try
            {
                Document doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null || !doc.Editor.IsQuiescent)
                {
                    return;
                }

                SynchronizePendingObjects(doc);
                SynchronizePositions(doc);
            }
            catch (Exception ex)
            {
                WriteError("Idle", ex);
                _isUpdating = false;
            }
        }

        private static void Document_CommandFinished(object sender, CommandEventArgs e)
        {
            if (_isUpdating) return;
            try
            {
                Document document = sender as Document;
                if (document == null || document.Database.IsDisposed) return;
                string command = e.GlobalCommandName;
                if (string.Equals(command, "U", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(command, "UNDO", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(command, "REDO", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(command, "MREDO", StringComparison.OrdinalIgnoreCase))
                {
                    // Dependent changes made at CommandEnded belong to the
                    // original command's undo record. Do not start another
                    // write transaction after U/REDO and invalidate its redo chain.
                    _pendingLeaderDatabases.Remove(document.Database);
                    _changedLeaderIds.Remove(document.Database);
                    _pendingDatabases.Remove(document.Database);
                    if (_positions.TryGetValue(document.Database, out var undoPositions)) undoPositions.DeferUndoChanges();
                    _pendingCropDatabases.Remove(document.Database);
                    _changedCropIds.Remove(document.Database);
                    return;
                }
                SynchronizePendingObjects(document);
                if (string.Equals(command, "BCLOSE", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(command, "REFCLOSE", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(command, "RENAME", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(command, "-RENAME", StringComparison.OrdinalIgnoreCase))
                {
                    if (CalloutPositionalUpdates.IsConfigured && _positions.TryGetValue(document.Database, out var positions))
                    {
                        positions.Refresh();
                        _pendingDatabases.Add(document.Database);
                    }
                }
                SynchronizePositions(document);
            }
            catch (Exception ex)
            {
                WriteError("Command completed", ex);
            }
        }

        private static void SynchronizePendingObjects(Document document)
        {
            Database database = document.Database;
            bool fullScan = _pendingLeaderDatabases.Contains(database);
            _changedLeaderIds.TryGetValue(database, out var changedIds);
            bool fullCropScan = _pendingCropDatabases.Contains(database);
            _changedCropIds.TryGetValue(database, out var changedCropIds);
            if (_isUpdating || (!fullScan && (changedIds == null || changedIds.Count == 0) &&
                !fullCropScan && (changedCropIds == null || changedCropIds.Count == 0))) return;
            _isUpdating = true;
            try
            {
                // Command callbacks and Idle both run on AutoCAD's main thread.
                // Never modify dependent entities in ObjectModified itself.
                using (DocumentLock documentLock = document.LockDocument())
                using (Transaction transaction = document.Database.TransactionManager.StartTransaction())
                {
                    // Scan existing links once when attaching a drawing. Edits
                    // thereafter inspect only the changed polylines/markers.
                    if (changedIds != null && changedIds.Count != 0)
                    {
                        Callout.Logic.CalloutLeaderLinks.SynchronizeChanged(database, transaction, changedIds);
                        Callout.Logic.CalloutBubbleLeaderLinks.SynchronizeChanged(database, transaction, changedIds);
                    }
                    if (fullScan) Callout.Logic.CalloutLeaderLinks.Synchronize(database, transaction);
                    if (fullCropScan || (changedCropIds != null && changedCropIds.Count != 0))
                        Callout.Logic.CalloutCropStorage.Synchronize(database, transaction, fullCropScan ? null : changedCropIds);
                    transaction.Commit();
                }
            }
            catch (Exception ex)
            {
                WriteError("Synchronize leaders and crop references", ex);
            }
            finally
            {
                _pendingLeaderDatabases.Remove(document.Database);
                _changedLeaderIds.Remove(document.Database);
                _pendingCropDatabases.Remove(document.Database);
                _changedCropIds.Remove(document.Database);
                _isUpdating = false;
            }
        }

        private static void SynchronizePositions(Document doc)
        {
            Database database = doc.Database;
            if (!_pendingDatabases.Remove(database) || !_positions.TryGetValue(database, out var positions) || !positions.HasWork) return;
            _isUpdating = true;
            try
            {
                using (DocumentLock docLock = doc.LockDocument())
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    positions.Process(database, transaction);
                    transaction.Commit();
                }
            }
            catch (Exception ex)
            {
                positions.Refresh();
                WriteError("Update CT1 sheet and scale", ex);
            }
            finally { _isUpdating = false; }
        }

        private static void WriteError(string operation, Exception exception)
        {
            try
            {
                Document document = Application.DocumentManager.MdiActiveDocument;
                System.Diagnostics.Debug.WriteLine($"[Callout Watcher - {operation}] {document?.Name}: {exception}");
                document?.Editor.WriteMessage($"\n[Callout Watcher - {operation}] {exception.Message}");
            }
            catch (Exception fallbackException)
            {
                System.Diagnostics.Debug.WriteLine($"[Callout Watcher - {operation}] {exception}\nFallback: {fallbackException}");
            }
        }
    }
}

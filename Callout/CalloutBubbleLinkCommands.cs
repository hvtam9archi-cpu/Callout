using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Callout.Logic;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Callout
{
    public class CalloutBubbleLinkCommands
    {
        [CommandMethod("CT1LINK", CommandFlags.Modal)]
        public void Link()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            var editor = document.Editor;

            try
            {
                var bubblePick = Pick(editor, "\nChọn bubble ở vùng trích gốc: ",
                    "\nHãy chọn block bubble.", typeof(BlockReference));
                if (bubblePick.Status != PromptStatus.OK) return;

                var leaderPick = Pick(editor, "\nChọn polyline đường nối bubble: ",
                    "\nHãy chọn polyline đường nối.", typeof(Polyline));
                if (leaderPick.Status != PromptStatus.OK) return;

                var dotPick = Pick(editor, "\nChọn chấm tròn ở đầu đường nối phía vùng trích: ",
                    "\nHãy chọn polyline chấm tròn.", typeof(Polyline));
                if (dotPick.Status != PromptStatus.OK) return;

                Database database = document.Database;
                using (document.LockDocument())
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var bubble = CalloutObjectAccess.Read<BlockReference>(transaction, bubblePick.ObjectId, database);
                    var leader = CalloutObjectAccess.Read<Polyline>(transaction, leaderPick.ObjectId, database);
                    var dot = CalloutObjectAccess.Read<Polyline>(transaction, dotPick.ObjectId, database);
                    if (bubble == null || leader == null || dot == null)
                    {
                        editor.WriteMessage("\nĐối tượng đã chọn không còn trong bản vẽ.");
                        return;
                    }

                    if (!CalloutBubbleLeaderLinks.TryAttach(transaction, bubble, leader, dot, out string error))
                    {
                        editor.WriteMessage("\n" + error);
                        return;
                    }

                    transaction.Commit();
                }

                editor.WriteMessage("\nĐã liên kết bubble, đường nối và chấm tròn CT1.");
            }
            catch (System.Exception ex)
            {
                editor.WriteMessage("\nKhông thể liên kết CT1. " + ex.Message);
            }
        }

        [CommandMethod("CT1UNLINK", CommandFlags.Modal)]
        public void Unlink()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            var editor = document.Editor;

            try
            {
                var pick = Pick(editor, "\nChọn bubble, đường nối hoặc chấm tròn CT1 cần ngắt liên kết: ",
                    "\nHãy chọn block bubble hoặc polyline của đường nối.", typeof(BlockReference), typeof(Polyline));
                if (pick.Status != PromptStatus.OK) return;

                Database database = document.Database;
                using (document.LockDocument())
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var selected = CalloutObjectAccess.Read<Entity>(transaction, pick.ObjectId, database);
                    if (selected == null)
                    {
                        editor.WriteMessage("\nĐối tượng đã chọn không còn trong bản vẽ.");
                        return;
                    }

                    if (!CalloutBubbleLeaderLinks.TryDetach(transaction, selected, out string error))
                    {
                        editor.WriteMessage("\n" + error);
                        return;
                    }

                    transaction.Commit();
                }

                editor.WriteMessage("\nĐã ngắt liên kết CT1. Có thể chỉnh từng đối tượng bằng lệnh AutoCAD.");
            }
            catch (System.Exception ex)
            {
                editor.WriteMessage("\nKhông thể ngắt liên kết CT1. " + ex.Message);
            }
        }

        private static PromptEntityResult Pick(Editor editor, string prompt, string rejection, params Type[] types)
        {
            var options = new PromptEntityOptions(prompt);
            options.SetRejectMessage(rejection);
            foreach (Type type in types) options.AddAllowedClass(type, true);
            return editor.GetEntity(options);
        }
    }
}

// C# 5 source appended to the isolated Windows PowerShell test worker.
// No window or accessibility calls. Only blocked fixtures use test-only IPC.
public static class GingerDocumentSource
{
    public static void Read(GingerObservationQuery q, GingerDocumentReply reply)
    {
        q.Check();
        if (q.ProcessId != 5 || q.Started <= 0 || q.Main != 42 ||
            q.Is32Bit != (System.IntPtr.Size == 4) || q.Table < 43 || q.Table > 48)
            throw new System.InvalidOperationException("wrong synthetic target");

        reply.Field(51, 42, 5, true, true, 51, 42, 5, true, true,
            42, "\u041d\u043e\u043c\u0435\u0440", "500");
        GingerEvidenceWindows.StopCheckpoint(q, 'D');
        if (q.Table == 47)
            throw new System.InvalidOperationException("synthetic-document-secret");
        if (q.Table == 48)
        {
            string key = @"Local\unix-test-document-" +
                q.Started.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using (var ready = System.Threading.EventWaitHandle.OpenExisting(key + "-ready"))
            using (var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(key + "-pid"))
            using (var view = map.CreateViewAccessor(0, 4))
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
            {
                view.Write(0, self.Id);
                ready.Set();
                // Deliberately ignore q.Check to simulate a blocked external call.
                // A failed parent test must not leave the child alive indefinitely.
                System.Threading.Thread.Sleep(30000);
                throw new System.TimeoutException("synthetic-document-secret");
            }
        }

        q.Check();
        string supplier = "\u041f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a";
        reply.Field(52, 42, 5, true, true, 52, 42, q.Table == 44 ? 6 : 5, true, true,
            42, q.Table == 45 ? supplier + " 2" : supplier, "\u0422\u0435\u0441\u0442 \ud83c\udf38");
        if (q.Table != 46) reply.Complete(8);
    }
}

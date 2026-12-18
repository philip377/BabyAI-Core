// synthetic-grid-only. C# 5 fixture for the isolated process. Only structural
// roles and column captions are emitted, never data-cell contents.
public sealed class GingerGridSource : GingerEvidenceWindows
{
    public GingerGridSource(GingerObservationQuery q) : base(q) { }

    private static GingerExact Exact(int n)
    {
        return new GingerExact(n, n + 1, n, 1);
    }

    private void Block()
    {
        string key = @"Local\unix-test-grid-" +
            query.Started.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using (var ready = System.Threading.EventWaitHandle.OpenExisting(key + "-ready"))
        using (var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(key + "-pid"))
        using (var view = map.CreateViewAccessor(0, 4))
        using (var self = System.Diagnostics.Process.GetCurrentProcess())
        {
            view.Write(0, self.Id);
            ready.Set();
            // Intentionally ignore cancellation like a blocked external call.
            System.Threading.Thread.Sleep(30000);
            throw new System.TimeoutException("synthetic-grid-secret");
        }
    }

    public void Read(GingerGridReply reply)
    {
        query.Check();
        long scenario = query.Table;
        if (query.ProcessId != 5 || query.Started <= 0 || query.Main != 42 ||
            query.Is32Bit != (System.IntPtr.Size == 4) || scenario < 43 || scenario > 53)
            throw new System.InvalidOperationException("unexpected test query");
        var site = new GingerGridSite(scenario, 42, 5, true, true);
        int[] header = { 26, 25, 25, 25 };
        int[] cells = { 26, 29, 29, 29 };
        string[] labels = {
            "", "\u041d\u0430\u0437\u0432\u0430\u043d\u0438\u0435 \u0432 \u043f\u0440\u0430\u0439\u0441\u0435",
            "\u0426\u0435\u043d\u0430", "\u0422\u043e\u0432\u0430\u0440"
        };
        var other = new GingerGridSite(777, 42, 5, true, true);
        if (scenario == 51 || scenario == 52) reply.Heading(other, other, 24, Exact(4), header, labels);
        if (scenario != 52) reply.Heading(site, site, 24, Exact(4), header, labels);
        reply.VerifyTarget(scenario);
        reply.Begin(scenario, Exact(503));
        for (int i = 0; i < 503; ++i)
        {
            if (i % 16 == 0)
            {
                query.Check();
                if (i == 496) StopCheckpoint(query, 'G');
                if (i == 496 && scenario == 50) Block();
                var sample = Sample(i);
                if (i == 496 && scenario == 49) sample.VirtualBytes = 1792L * 1024 * 1024;
                if (i != 496 || scenario != 48) reply.Checkpoint(sample);
            }
            if (i == 0 || i == 502)
            {
                if (i == 502 && scenario == 44) return; // lost final slot and completion
                reply.Item(i, 3, null, new int[0]);
            }
            else if (i == 1)
            {
                reply.Item(i, 28, Exact(4), header);
                var repeated = (string[])labels.Clone();
                if (scenario == 46) repeated[1] = "Different";
                reply.RepeatedHeader(header, repeated);
            }
            else
            {
                var counts = i == 501 && scenario == 45 ? new GingerExact(4, 5, 3, 1) : Exact(4);
                reply.Item(i, 28, counts, cells);
            }
        }
        query.Check();
        reply.Complete(503, scenario == 47 ? new GingerGridSite(scenario, 42, 6, true, true) : site, 6);
        if (scenario == 53) throw new System.InvalidOperationException("synthetic-grid-secret");
    }
}

// synthetic-platform-only. No native calls or access to the actual desktop.
public abstract class GingerEvidenceWindows : System.IDisposable
{
    protected readonly GingerObservationQuery query;
    protected GingerEvidenceWindows(GingerObservationQuery q) { query = q; }
    public void Dispose() { }

    // The full STOP test uses a fresh synthetic start time instead of 123.
    // Only the test assembly embeds this provider. The three integers in the
    // private map are the requested step, current step and blocked worker PID.
    internal static void StopCheckpoint(GingerObservationQuery q, char worker)
    {
        if (q.Table != 43 || q.Started == 123) return;
        string key = @"Local\unix-test-stop-" +
            q.Started.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using (var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(key + "-state"))
        using (var view = map.CreateViewAccessor(0, 12))
        {
            int step = view.ReadInt32(4) + 1;
            if (step < 1 || step > 5 || "DTGTD"[step - 1] != worker)
                throw new System.InvalidOperationException("unexpected synthetic worker order");
            view.Write(4, step);
            if (step != view.ReadInt32(0)) return;
            using (var ready = System.Threading.EventWaitHandle.OpenExisting(key + "-ready"))
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
            {
                view.Write(8, self.Id);
                ready.Set();
                // Simulate an unresponsive provider. Bound even a failed test.
                System.Threading.Thread.Sleep(30000);
                throw new System.TimeoutException("blocked synthetic worker");
            }
        }
    }

    protected GingerGridSample Sample(int index)
    {
        query.Check();
        return new GingerGridSample {
            Index = index, ProcessId = query.ProcessId, Started = query.Started,
            ImageName = "Ginger4.exe", Running = true, Is32Bit = query.Is32Bit,
            VirtualBytes = 64L * 1024 * 1024, Main = query.Main, Table = query.Table,
            MainPid = query.ProcessId, TablePid = query.ProcessId,
            Foreground = query.Main, Popup = query.Main,
            MainVisible = true, MainEnabled = true, Minimized = false,
            Child = true, TableVisible = true, TableEnabled = true, TableClass = "Grid"
        };
    }
}

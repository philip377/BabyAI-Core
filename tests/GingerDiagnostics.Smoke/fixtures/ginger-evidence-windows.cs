// synthetic-platform-only. No native calls or access to the actual desktop.
public abstract class GingerEvidenceWindows : IDisposable
{
    protected readonly GingerObservationQuery query;
    protected GingerEvidenceWindows(GingerObservationQuery q) { query = q; }
    public void Dispose() { }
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

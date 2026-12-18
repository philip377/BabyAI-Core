// synthetic-tabs-only. All six fragments are constructed in memory.
public sealed class GingerTabsSource : GingerEvidenceWindows
{
    public GingerTabsSource(GingerObservationQuery q) : base(q) { }

    private void CheckRecognition()
    {
        query.Check();
        if (query.Table != 50) return;
        // Simulate a hung provider after the first set but before a full result.
        string key = @"Local\unix-test-tabs-" +
            query.Started.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using (var ready = System.Threading.EventWaitHandle.OpenExisting(key + "-ready"))
        using (var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(key + "-pid"))
        using (var view = map.CreateViewAccessor(0, 4))
        using (var self = System.Diagnostics.Process.GetCurrentProcess())
        {
            view.Write(0, self.Id);
            ready.Set();
            System.Threading.Thread.Sleep(30000);
            throw new System.TimeoutException("synthetic-tabs-secret");
        }
    }

    private void Frames(GingerTabsReply reply, int index)
    {
        reply.Begin(Sample(index), 1, 100, 0, 0, 1024, 768);
        int x = 10;
        for (int i = 0; i < 3; i++)
        {
            query.Check();
            int width = 180 + i * 2;
            bool selected = i == 1;
            using (var pixels = new System.Drawing.Bitmap(width, 24, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                using (var pen = System.Drawing.Graphics.FromImage(pixels))
                {
                    pen.Clear(selected ? System.Drawing.Color.Blue : System.Drawing.Color.White);
                    // Glyph width is the fixture's alphabet. No installed fonts are needed.
                    int ink = 16 * (1 + i);
                    if (query.Table == 64 && selected) ink = 16;
                    pen.FillRectangle(selected ? System.Drawing.Brushes.White : System.Drawing.Brushes.Black,
                        (width - ink) / 2, 8, ink, 8);
                }
                if (index == 1 && i == 2 && query.Table == 61)
                    pixels.SetPixel(0, 0, System.Drawing.Color.Red);
                reply.Frame(100 + i, 90, 42, 5, query.Table == 63 && i == 2 ? 6 : 5,
                    "WindowsForms10.Window.Synthetic", x, 24, width, 24, true, true, true, true, pixels);
            }
            x += width + 2;
        }
    }

    public void Read(GingerTabsReply reply)
    {
        query.Check();
        if (query.ProcessId != 5 || query.Started <= 0 || query.Main != 42 ||
            query.Is32Bit != (System.IntPtr.Size == 4) ||
            !(query.Table == 43 || query.Table == 50 || (query.Table >= 61 && query.Table <= 67)))
            throw new System.InvalidOperationException("unexpected test query");
        Frames(reply, 0);
        StopCheckpoint(query, 'T');
        reply.Recognize(CheckRecognition);
        if (query.Table == 62) return;
        Frames(reply, 1);
        var sample = Sample(2);
        if (query.Table == 65) sample.VirtualBytes = 1792L * 1024 * 1024;
        if (query.Table == 66) sample.Foreground = 1;
        reply.Finish(sample);
        if (query.Table == 67) throw new System.InvalidOperationException("synthetic-tabs-secret");
    }
}

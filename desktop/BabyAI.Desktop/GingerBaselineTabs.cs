namespace BabyAI.Desktop;

// In-memory contract only. The bounded source must check ownership, coverage
// and the complete source rectangle on both sides of each copy. Frames are in
// increasing X order. Only the first set carries one OCR result per frame.
// Once pinned, the source may omit recognition for byte-identical samples.
internal sealed record GingerTabScreen(long Foreground, int Displays, int ScalePercent,
    int Left, int Top, int Width, int Height);
internal sealed record GingerTabLayout(long Handle, long Parent, long Root, int ProcessId,
    int ParentProcessId, string ClassName, int X, int Y, int Width, int Height);
internal sealed record GingerTabFrame(GingerProbe Probe, GingerTabLayout Layout, bool Visible,
    bool ParentVisible, bool Uncovered, bool CompleteSource, byte[] Rgb, string[]? Lines);
internal sealed record GingerTabSet(GingerProbe Probe, GingerObservedTarget Target, long Serial,
    GingerTabScreen Screen, GingerTabFrame[] Frames);
internal sealed record GingerTabEvidence(GingerProbe Probe, GingerObservedTarget Target,
    GingerTabSet Before, GingerTabSet After, TimeSpan OcrElapsed, TimeSpan OcrLimit);

internal sealed class GingerBaselineTabs
{
    private const int Available = 0, Inspecting = 1, Stopped = 2;
    private const string Caption = "сопоставление - новые";
    private sealed record Reference(GingerTabLayout Layout, string Label, byte[] Rgb);
    private readonly HashSet<GingerProbe> used = new(ReferenceEqualityComparer.Instance);
    private Reference[]? pinned;
    private GingerTabScreen? screen;
    private GingerObservedTarget? owner;
    private long serial;
    private int state;

    internal bool Verify(GingerTabEvidence evidence, GingerProbe probe, GingerObservedTarget target)
    {
        if (Interlocked.CompareExchange(ref state, Inspecting, Available) != Available)
        {
            Interlocked.Exchange(ref state, Stopped);
            return false;
        }
        bool success = false;
        try
        {
            probe.Budget.Remaining();
            if (!used.Add(probe) || !Check(evidence, probe, target)) return false;
            probe.Budget.Remaining();
            success = Interlocked.CompareExchange(ref state, Available, Inspecting) == Inspecting;
            return success;
        }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { throw; }
        catch (Exception) { return false; }
        finally { if (!success) Interlocked.Exchange(ref state, Stopped); }
    }

    private bool Check(GingerTabEvidence e, GingerProbe probe, GingerObservedTarget target)
    {
        bool reuse = e.OcrElapsed == TimeSpan.Zero && e.OcrLimit == TimeSpan.Zero;
        if (reuse ? pinned == null : e.OcrElapsed <= TimeSpan.Zero || e.OcrElapsed >= e.OcrLimit ||
            e.OcrLimit > TimeSpan.FromSeconds(15)) return false;
        if (target is not { ProcessId: > 0, Started: > 0, Main: > 0, Table: > 0 } ||
            target.Main == target.Table || target.Started > DateTime.UtcNow.Ticks ||
            (owner != null && target != owner) || e.Probe != probe || e.Target != target ||
            e.Before.Serial <= serial || e.After.Serial <= e.Before.Serial ||
            e.Before.Screen != e.After.Screen || (screen != null && screen != e.Before.Screen) ||
            !ValidSet(e.Before, probe, target) || !ValidSet(e.After, probe, target)) return false;

        var frames = new Reference[3];
        var buffers = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        int matches = 0;
        for (int i = 0; i < 3; i++)
        {
            probe.Budget.Remaining();
            var a = e.Before.Frames[i];
            var b = e.After.Frames[i];
            if (a.Layout != b.Layout || !buffers.Add(a.Rgb) || !buffers.Add(b.Rgb) ||
                b.Lines != null || (reuse && a.Lines != null)) return false;
            string? label = reuse ? pinned![i].Label : Normalize(a.Lines);
            if (string.IsNullOrEmpty(label)) return false;
            var reference = pinned?[i] ?? new Reference(a.Layout, label, (byte[])a.Rgb.Clone());
            if (reference.Layout != a.Layout || reference.Label != label ||
                !reference.Rgb.AsSpan().SequenceEqual(a.Rgb) || !reference.Rgb.AsSpan().SequenceEqual(b.Rgb) ||
                IsBlue(reference.Rgb, a.Layout) != (label == Caption)) return false;
            if (label == Caption) matches++;
            frames[i] = reference;
        }
        if (matches != 1) return false;
        pinned ??= frames;
        owner ??= target;
        screen ??= e.Before.Screen;
        serial = e.After.Serial;
        return true;
    }

    private static string? Normalize(string[]? lines)
    {
        if (lines is not [string line] || line.Length > 256 ||
            line.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')) return null;
        return System.Text.RegularExpressions.Regex.Replace(
            line.Replace("&", "").Trim().ToLowerInvariant(), @"\s+", " ").Replace('—', '-').Replace('–', '-');
    }

    private static bool ValidSet(GingerTabSet set, GingerProbe probe, GingerObservedTarget target)
    {
        var s = set.Screen;
        if (set.Probe != probe || set.Target != target || set.Frames is not { Length: 3 } ||
            s.Foreground != target.Main || s.Displays != 1 || s.ScalePercent != 100 ||
            s.Width < 2 || s.Height < 2 || (long)s.Left + s.Width > int.MaxValue ||
            (long)s.Top + s.Height > int.MaxValue) return false;
        var first = set.Frames[0].Layout;
        for (int i = 0; i < 3; i++)
        {
            var f = set.Frames[i];
            var g = f.Layout;
            if (f.Probe != probe || !f.Visible || !f.ParentVisible || !f.Uncovered || !f.CompleteSource ||
                g.Root != target.Main || g.ProcessId != target.ProcessId || g.ParentProcessId != target.ProcessId ||
                !g.ClassName.StartsWith("WindowsForms10.Window.", StringComparison.Ordinal) ||
                g.Handle <= 0 || g.Handle == target.Main || g.Handle == target.Table || g.Handle == g.Parent ||
                g.Parent <= 0 || g.Parent == target.Table || g.Parent != first.Parent ||
                g.Y != first.Y || g.Height != first.Height || g.Height is < 16 or > 40 ||
                g.Width is < 150 or > 4096 || g.X < s.Left || g.Y < s.Top ||
                (long)g.X + g.Width > (long)s.Left + s.Width || (long)g.Y + g.Height > (long)s.Top + s.Height ||
                f.Rgb.Length != 3 * g.Width * g.Height) return false;
            for (int j = 0; j < i; j++)
            {
                var previous = set.Frames[j].Layout;
                if (previous.Handle == g.Handle || Math.Abs(g.Width - previous.Width) > 4 ||
                    (j == i - 1 && (long)g.X - previous.X - previous.Width is < 0 or > 4)) return false;
            }
        }
        return true;
    }

    private static bool IsBlue(byte[] rgb, GingerTabLayout g)
    {
        int blue = 0, total = 0;
        for (int y = 2; y < g.Height - 2; y += 2)
        for (int x = 4; x < g.Width - 4; x += 5)
        {
            int k = 3 * (y * g.Width + x);
            if (rgb[k + 2] > rgb[k] + 30 && rgb[k + 2] > rgb[k + 1] + 15) blue++;
            total++;
        }
        return blue * 2 >= total;
    }
}

using BabyAI.Desktop;

// All frame bytes, labels, handles and sequence numbers are synthetic.
internal static class BaselineTabProofTests
{
    private static readonly GingerObservedTarget Target = new(5, 123, 42, 43, true);
    private static long next;
    private static GingerProbe Probe() => new(new(TimeSpan.FromSeconds(5), default));

    internal static GingerTabEvidence Valid(GingerProbe probe, GingerObservedTarget target)
    {
        long end = Interlocked.Add(ref next, 2);
        var ids = Enumerable.Range(100, 6).Where(i => i != target.Main && i != target.Table).ToArray();
        var screen = new GingerTabScreen(target.Main, 1, 100, 0, 0, 1024, 768);
        GingerTabFrame Frame(int i)
        {
            var geometry = new GingerTabLayout(ids[i], ids[3], target.Main, target.ProcessId,
                target.ProcessId, "WindowsForms10.Window.Fixture", 20 + i * 152, 40, 150, 16);
            var rgb = new byte[150 * 16 * 3];
            if (i == 1) for (int k = 2; k < rgb.Length; k += 3) rgb[k] = 160;
            return new(probe, geometry, true, true, true, true, rgb,
                [i == 1 ? "  &СОПОСТАВЛЕНИЕ  —  НОВЫЕ  " : "Other"]);
        }
        var before = new GingerTabSet(probe, target, end - 1, screen, [Frame(0), Frame(1), Frame(2)]);
        var after = before with { Serial = end, Frames = before.Frames.Select(f =>
            f with { Lines = null, Rgb = (byte[])f.Rgb.Clone() }).ToArray() };
        var limit = TimeSpan.FromTicks(Math.Min(probe.Budget.Remaining().Ticks, TimeSpan.TicksPerSecond));
        return new(probe, target, before, after, TimeSpan.FromMilliseconds(10), limit);
    }

    private static void Reject(GingerTabEvidence e, GingerBaselineTabs? tabs = null)
    {
        tabs ??= new();
        var fresh = Probe();
        if (tabs.Verify(e, e.Probe, Target) || tabs.Verify(Valid(fresh, Target), fresh, Target))
            throw new Exception("Invalid tab proof accepted or attempt reused");
    }

    private static void Shapes()
    {
        foreach (var corrupt in new Func<GingerTabLayout, GingerTabLayout>[] {
            g => g with { Handle = Target.Table }, g => g with { Handle = Target.Main },
            g => g with { Parent = g.Handle }, g => g with { Parent = Target.Table },
            g => g with { ParentProcessId = 7 }, g => g with { ProcessId = 7 },
            g => g with { Root = 1 }, g => g with { ClassName = "Other" },
            g => g with { X = 169 }, g => g with { X = 175 }, g => g with { X = int.MaxValue },
            g => g with { Y = -1 }, g => g with { Width = 149 }, g => g with { Width = 4097 },
            g => g with { Height = 15 }, g => g with { Height = 41 }
        })
        {
            var e = Valid(Probe(), Target);
            foreach (var set in new[] { e.Before, e.After })
                set.Frames[1] = set.Frames[1] with { Layout = corrupt(set.Frames[1].Layout) };
            Reject(e);
        }
        foreach (var corrupt in new Func<GingerTabScreen, GingerTabScreen>[] {
            s => s with { Foreground = 0 }, s => s with { Displays = 2 }, s => s with { ScalePercent = 125 },
            s => s with { Width = 473 }, s => s with { Height = 55 }, s => s with { Left = int.MaxValue }
        })
        {
            var e = Valid(Probe(), Target);
            var screen = corrupt(e.Before.Screen);
            Reject(e with { Before = e.Before with { Screen = screen }, After = e.After with { Screen = screen } });
        }
        foreach (var bad in new Func<GingerTabFrame, GingerTabFrame>[] {
            f => f with { Probe = Probe() }, f => f with { Visible = false },
            f => f with { ParentVisible = false }, f => f with { Uncovered = false },
            f => f with { CompleteSource = false }, f => f with { Rgb = [1] },
            f => f with { Layout = f.Layout with { X = f.Layout.X + 1 } },
            f => f with { Layout = f.Layout with { Handle = 100 } }
        })
        {
            var e = Valid(Probe(), Target);
            e.After.Frames[1] = bad(e.After.Frames[1]);
            Reject(e);
        }
    }

    private static void LabelsAndPixels()
    {
        foreach (var lines in new string[]?[] { null, [], [""], ["&"], ["A", "B"], [new string('x', 257)],
            ["Сопоставление - новые товары"], ["Сопоставление\n- новые"], ["Сопоставление -\u2028новые"] })
        {
            var e = Valid(Probe(), Target);
            e.Before.Frames[1] = e.Before.Frames[1] with { Lines = lines };
            Reject(e);
        }
        var duplicate = Valid(Probe(), Target);
        duplicate.Before.Frames[0] = duplicate.Before.Frames[0] with { Lines = ["Сопоставление – новые"] };
        Reject(duplicate);
        foreach (int i in new[] { 0, 1, 2 })
        {
            var e = Valid(Probe(), Target);
            foreach (var set in new[] { e.Before, e.After })
            {
                var middle = set.Frames[1];
                var other = set.Frames[i];
                set.Frames[1] = other with { Layout = middle.Layout };
                set.Frames[i] = middle with { Layout = other.Layout };
            }
            if (!new GingerBaselineTabs().Verify(e, e.Probe, Target)) throw new Exception("Wrong target index");
        }
        foreach (var (count, red, green, valid) in new[] {
            (87, 0, 0, true), (86, 0, 0, false), (174, 130, 0, false), (174, 0, 145, false)
        })
        {
            // 29 columns * 6 rows. Exactly half passes, equality at either color threshold fails.
            var e = Valid(Probe(), Target);
            foreach (var set in new[] { e.Before, e.After })
            {
                var rgb = set.Frames[1].Rgb;
                Array.Clear(rgb);
                for (int n = 0; n < count; n++)
                {
                    int k = 3 * ((2 + 2 * (n / 29)) * 150 + 4 + 5 * (n % 29));
                    rgb[k] = (byte)red; rgb[k + 1] = (byte)green; rgb[k + 2] = 160;
                }
            }
            if (new GingerBaselineTabs().Verify(e, e.Probe, Target) != valid)
                throw new Exception("Incorrect blue threshold");
        }
        var extra = Valid(Probe(), Target);
        foreach (var set in new[] { extra.Before, extra.After })
            set.Frames[1].Rgb.CopyTo(set.Frames[0].Rgb, 0);
        Reject(extra);
        var changed = Valid(Probe(), Target);
        changed.After.Frames[2].Rgb[0]++;
        Reject(changed);
        var shared = Valid(Probe(), Target);
        shared.After.Frames[0] = shared.After.Frames[0] with { Rgb = shared.Before.Frames[0].Rgb };
        Reject(shared);
    }

    private static void WithoutLabels()
    {
        static GingerTabEvidence Pixels()
        {
            var e = Valid(Probe(), Target);
            for (int i = 0; i < 3; i++)
                e.Before.Frames[i] = e.Before.Frames[i] with { Lines = null };
            return e with { OcrElapsed = TimeSpan.Zero, OcrLimit = TimeSpan.Zero };
        }
        Reject(Pixels());
        foreach (var kind in new[] { "pixels", "layout", "mixed", "second", "timing" })
        {
            var tabs = new GingerBaselineTabs();
            var initial = Valid(Probe(), Target);
            var fresh = Pixels();
            if (!tabs.Verify(initial, initial.Probe, Target) || !tabs.Verify(fresh, fresh.Probe, Target))
                throw new Exception("Fresh unchanged pixels were not accepted after recognition");
            var bad = Pixels();
            foreach (var set in new[] { bad.Before, bad.After })
            {
                var f = set.Frames[1];
                if (kind == "pixels") f.Rgb[0]++;
                if (kind == "layout") set.Frames[1] = f with { Layout = f.Layout with { X = 173 } };
            }
            if (kind == "mixed") bad.Before.Frames[1] = bad.Before.Frames[1] with { Lines = ["Сопоставление - новые"] };
            if (kind == "second") bad.After.Frames[0] = bad.After.Frames[0] with { Lines = ["Other"] };
            if (kind == "timing") bad = bad with { OcrLimit = TimeSpan.FromSeconds(1) };
            Reject(bad, tabs);
        }
    }

    private static void Freshness()
    {
        var e = Valid(Probe(), Target);
        Reject(e with { Probe = Probe() });
        Reject(e with { Target = Target with { Started = 124 } });
        Reject(e with { Before = e.Before with { Frames = e.Before.Frames[..2] } });
        Reject(e with { After = e.After with { Serial = e.Before.Serial } });
        Reject(e with { After = e.After with { Target = Target with { Main = 7 } } });
        Reject(e with { OcrElapsed = e.OcrLimit });
        Reject(e with { OcrElapsed = TimeSpan.Zero });
        Reject(e with { OcrLimit = TimeSpan.FromSeconds(16) });
        var tabs = new GingerBaselineTabs();
        if (!tabs.Verify(e, e.Probe, Target)) throw new Exception("Initial proof rejected");
        e.Before.Frames[0].Rgb[0]++;
        var nextProof = Valid(Probe(), Target);
        if (!tabs.Verify(nextProof, nextProof.Probe, Target)) throw new Exception("Reference was not copied");
        var changed = Valid(Probe(), Target);
        changed.Before.Frames[0].Rgb[0]++;
        changed.After.Frames[0].Rgb[0]++;
        Reject(changed, tabs);
        foreach (var kind in new[] { "probe", "serial", "layout" })
        {
            tabs = new();
            var start = Valid(Probe(), Target);
            if (!tabs.Verify(start, start.Probe, Target)) throw new Exception("Initial proof rejected");
            var later = Valid(kind == "probe" ? start.Probe : Probe(), Target);
            if (kind == "serial") later = later with { Before = later.Before with { Serial = start.After.Serial } };
            if (kind == "layout")
                foreach (var set in new[] { later.Before, later.After })
                    set.Frames[1] = set.Frames[1] with { Layout = set.Frames[1].Layout with { X = 173 } };
            Reject(later, tabs);
        }
        using var cancel = new CancellationTokenSource();
        var probe = new GingerProbe(new(TimeSpan.FromSeconds(5), cancel.Token));
        var pending = Valid(probe, Target);
        cancel.Cancel();
        try { new GingerBaselineTabs().Verify(pending, probe, Target); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token) { }
    }

    internal static void Run()
    {
        Shapes();
        LabelsAndPixels();
        WithoutLabels();
        Freshness();
        Console.WriteLine("PASS: synthetic tab captions, geometry, selection, independent frames and freshness");
    }
}

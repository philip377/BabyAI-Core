using BabyAI.Desktop;

internal static class BaselineViewTests
{
    private static readonly GingerObservedTarget Target = new(5, 123, 42, 43, true);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static GingerProbe Probe() => new(new(Limit, default));

    // No controls, accessibility clients or product values are created here.
    internal sealed class Source(GingerObservedTarget target) : IGingerBaselineViewSource
    {
        internal string Steps = "";
        internal int TabReads;
        internal Action<string, GingerProbe>? OnStep;
        internal Func<GingerDocumentEvidence, GingerDocumentEvidence?> Document = d => d;
        internal Func<GingerGridEvidence, GingerGridEvidence?> Grid = g => g;
        internal Func<GingerTabEvidence, GingerTabEvidence?> Tabs = t => t;
        internal int Total = 500;
        private readonly HashSet<GingerProbe> probes = [];

        private void Step(string key, GingerProbe probe)
        {
            if (!probes.Add(probe)) throw new Exception("Repeated challenge");
            Steps += key;
            OnStep?.Invoke(Steps, probe);
        }

        public GingerDocumentEvidence? ReadDocument(GingerProbe challenge)
        {
            Step("D", challenge);
            var first = new GingerControlSite(51, target.Main, target.ProcessId, true, true);
            var second = first with { Handle = 52 };
            return Document(new(challenge, target, 8, true,
                [new(first, first, 42, " &Номер ", "500"), new(second, second, 42, "ПОСТАВЩИК", "Тест 🌸")]));
        }

        public GingerGridEvidence? ReadGrid(GingerProbe challenge)
        {
            Step("G", challenge);
            return Grid(BaselineGridTests.Valid(challenge, target, Total));
        }

        public GingerTabEvidence? ReadTabs(GingerProbe challenge)
        {
            Step("T", challenge);
            var result = BaselineTabProofTests.Valid(challenge, target);
            if (++TabReads > 1)
            {
                for (int i = 0; i < 3; i++)
                    result.Before.Frames[i] = result.Before.Frames[i] with { Lines = null };
                result = result with { OcrElapsed = TimeSpan.Zero, OcrLimit = TimeSpan.Zero };
            }
            return Tabs(result);
        }
    }

    private static void Reject(Source s, string steps, GingerBaselineView? view = null, GingerProbe? probe = null)
    {
        view ??= new(Target, s);
        if (view.ReadView(probe ?? Probe()) is not null || s.Steps != steps ||
            view.ReadView(Probe()) is not null || s.Steps != steps)
            throw new Exception($"Unsafe view or repeated attempt: {s.Steps}, expected {steps}");
    }

    private static void Fields()
    {
        foreach (var bad in new Func<GingerDocumentEvidence, GingerDocumentEvidence?>[] {
            _ => null, d => d with { Probe = Probe() }, d => d with { WindowCount = 1 },
            d => d with { WindowCount = 601 }, d => d with { Complete = false },
            d => d with { Target = Target with { Started = 124 } }, d => d with { Fields = default },
            d => d with { Fields = [d.Fields[0]] }, d => d with { Fields = d.Fields.Add(d.Fields[1]) },
            _ => throw new IOException("private")
        }) Reject(new Source(Target) { Document = bad }, "D");

        foreach (var bad in new Func<GingerIdentityField, GingerIdentityField>[] {
            f => f with { Role = 24 }, f => f with { Label = "Номер" }, f => f with { Label = "Поставщик 2" },
            f => f with { Value = "  " }, f => f with { Value = " (null) " }, f => f with { Value = "X\nY" },
            f => f with { Value = new string('x', 513) }, f => f with { After = f.After with { Handle = 53 } }
        })
        {
            var s = new Source(Target);
            s.Document = d => d with { Fields = [d.Fields[0], bad(d.Fields[1])] };
            Reject(s, "D");
        }

        foreach (var bad in new Func<GingerControlSite, GingerControlSite>[] {
            c => c with { ProcessId = 7 }, c => c with { Child = false }, c => c with { Visible = false },
            c => c with { Main = 99 }, c => c with { Handle = 51 }, c => c with { Handle = Target.Table },
            c => c with { Handle = Target.Main }, c => c with { Handle = 0 }
        })
        {
            var s = new Source(Target);
            s.Document = d =>
            {
                var replacement = bad(d.Fields[1].Before);
                return d with { Fields = [d.Fields[0], d.Fields[1] with { Before = replacement, After = replacement }] };
            };
            Reject(s, "D");
        }
        foreach (int i in new[] { 0, 1 })
        {
            var s = new Source(Target);
            s.Document = d => s.Steps == "D" ? d : d with {
                Fields = d.Fields.SetItem(i, d.Fields[i] with { Value = d.Fields[i].Value + " " }) };
            Reject(s, "DTGTD");
        }
        GingerDocumentEvidence? cached = null;
        Reject(new Source(Target) { Document = d => cached ??= d }, "DTGTD");
    }

    private static void StableView()
    {
        foreach (var fault in new[] { "replay", "fields", "grid", "class", "tab", "count", "valid" })
        {
            var p = Probe();
            var s = new Source(Target);
            var view = new GingerBaselineView(Target, s);
            var actual = view.ReadView(p);
            if (actual != new GingerViewSample(p, Target, "500", "Тест 🌸", 500, true, true, "Grid") ||
                s.Steps != "DTGTD" || s.TabReads != 2) throw new Exception("Did not verify both boundaries");
            s.Steps = "";
            switch (fault)
            {
                case "replay": Reject(s, "", view, p); break;
                case "fields":
                    s.Document = d => d with { Fields = [d.Fields[0] with { Value = "501" }, d.Fields[1]] };
                    Reject(s, "D", view); break;
                case "grid":
                    s.Grid = g => g with { Complete = false };
                    Reject(s, "DTG", view); break;
                case "class":
                    s.Grid = g => g with { Grid = g.Grid with { Checkpoints =
                        [.. g.Grid.Checkpoints.Select(c => c with { Window = c.Window with { TableClass = "Replacement" } })] } };
                    Reject(s, "DTG", view); break;
                case "tab":
                    s.Tabs = t => { t.Before.Frames[0].Rgb[0]++; t.After.Frames[0].Rgb[0]++; return t; };
                    Reject(s, "DT", view); break;
                case "count": s.Total--; Reject(s, "DTG", view); break;
                case "valid":
                    if (view.ReadView(Probe()) is null || s.Steps != "DTGTD" || s.TabReads != 4)
                        throw new Exception("Fresh view refused");
                    break;
            }
        }
        var switched = new Source(Target);
        switched.Tabs = t => { if (switched.TabReads == 2) t.After.Frames[1].Rgb[0]++; return t; };
        Reject(switched, "DTGT");
        Reject(new Source(Target) { Tabs = _ => null }, "DT");
        Reject(new Source(Target) { Grid = _ => throw new IOException("private") }, "DTG");
        Reject(new Source(Target) { Grid = g => g with { Probe = Probe() } }, "DTG");
    }

    private static void Cancellation()
    {
        foreach (string step in new[] { "", "D", "DT", "DTG", "DTGT", "DTGTD" })
        {
            if (step.Length != 0)
            {
                var nested = new Source(Target);
                var single = new GingerBaselineView(Target, nested);
                nested.OnStep = (at, _) =>
                {
                    if (at == step && single.ReadView(Probe()) is not null)
                        throw new Exception("Repeated inspection returned data");
                };
                Reject(nested, step, single);
            }
            using var cancel = new CancellationTokenSource();
            var source = new Source(Target);
            var p = new GingerProbe(new(Limit, cancel.Token));
            source.OnStep = (current, challenge) =>
            {
                if (challenge.Budget != p.Budget || challenge == p) throw new Exception("Wrong probe");
                if (current == step) cancel.Cancel();
            };
            if (step == "") cancel.Cancel();
            var view = new GingerBaselineView(Target, source);
            try { view.ReadView(p); throw new Exception("Ignored cancellation"); }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token) { }
            Reject(source, step, view);
        }
        var slow = new Source(Target) { Document = d => { Thread.Sleep(250); return d; } };
        var reader = new GingerBaselineView(Target, slow);
        try
        {
            reader.ReadView(new(new(TimeSpan.FromMilliseconds(200), default)));
            throw new Exception("Accepted late proof");
        }
        catch (TimeoutException) { }
        Reject(slow, "D", reader);
    }

    internal static void Run()
    {
        var source = new Source(Target);
        var platform = new BaselineObserverTests.Source();
        var reader = new GingerBaselineView(Target, source);
        source.Grid = g => g with { Grid = g.Grid with { Checkpoints =
            [.. g.Grid.Checkpoints.Select(c => c with { Window = c.Window with { TableClass = "Replacement" } })] } };
        platform.View = v => reader.ReadView(v.Probe);
        if (platform.Create().Inspect(Limit, default) is not null || source.Steps != "DTGTD" || platform.Steps != "PWAV")
            throw new Exception("Platform and grid class disagreement went undetected");
        Fields();
        StableView();
        Cancellation();
        Console.WriteLine("PASS: verified view, independent document fields, table structure, tab before and after, expiry and cancellation");
    }
}

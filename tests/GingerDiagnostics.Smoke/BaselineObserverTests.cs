using BabyAI.Desktop;

// Entirely synthetic. Never instantiate the native adapter, inspect the desktop,
// or use the real session lock or files for these tests.
internal static class BaselineObserverTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private const long Stop = 1792L * 1024 * 1024;
    private static readonly GingerObservedTarget Target = new(5, 123, 42, 43, true);

    internal sealed class Source(bool x86 = true) : IGingerBaselinePlatform, IGingerBaselineProofs
    {
        internal readonly GingerObservedTarget Binding = Target with { Is32Bit = x86 };
        internal GingerProcessSample? Process = new(5, 123, "Ginger4.exe", true, x86, x86 ? Stop - 1 : 0);
        internal GingerWindowSample? Window = new(42, 43, 5, 5, 42, 42, true, true, false, true, true, true, "Grid");
        internal Func<GingerAccessSample, GingerAccessSample?> Access = s => s;
        internal Func<GingerViewSample, GingerViewSample?> View = s => s;
        internal Action<string, GingerProbeBudget>? Step;
        internal string Steps = "";
        internal Guid Lease = Guid.NewGuid();

        internal GingerBaselineObserver Create() => new(Binding, this, this);

        private void Mark(string step, GingerProbeBudget budget)
        {
            Steps += step;
            budget.Remaining();
            Step?.Invoke(Steps, budget);
        }

        public GingerProcessSample? ProcessSample(int pid, GingerProbeBudget budget)
        {
            Mark("P", budget);
            return pid == Binding.ProcessId ? Process : null;
        }

        public GingerWindowSample? WindowSample(GingerProcessSample process, long table, GingerProbeBudget budget)
        {
            Mark("W", budget);
            return process == Process && table == Binding.Table ? Window : null;
        }

        public GingerAccessSample? ReadAccess(GingerProbe probe)
        {
            Mark("A", probe.Budget);
            return Access(new(probe, Binding, Lease, true, true, false, false));
        }

        public GingerViewSample? ReadView(GingerProbe probe)
        {
            Mark("V", probe.Budget);
            return View(new(probe, Binding, "500", "Тест 🌸", 500, true, true, "Grid"));
        }
    }

    private static void Reject(Source s, string steps, GingerBaselineObserver? observer = null)
    {
        observer ??= s.Create();
        if (observer.Inspect(Limit, default) is not null || s.Steps != steps ||
            observer.Inspect(Limit, default) is not null || s.Steps != steps)
            throw new Exception($"Unsafe observation or repeated probe ({s.Steps}, expected {steps})");
    }

    private static void PlatformFailures()
    {
        // A temporary class change observed only during the view must poison
        // the entire budget, even if a provider catches the rejection.
        var transient = new Source();
        transient.Step = (steps, budget) =>
        {
            if (steps != "PWAV") return;
            try { budget.RequireTableClass("Replacement"); }
            catch (InvalidDataException) { return; }
            throw new Exception("Initial table class was not pinned");
        };
        Reject(transient, "PWAV");
        var p = new Source().Process!;
        foreach (var bad in new GingerProcessSample?[] {
            null, p with { ProcessId = 6 }, p with { Started = 124 }, p with { Running = false },
            p with { Is32Bit = false }, p with { ImageName = "Other.exe" },
            p with { VirtualBytes = 0 }, p with { VirtualBytes = -1 },
            p with { VirtualBytes = Stop }, p with { VirtualBytes = Stop + 1 }
        })
        {
            Reject(new Source { Process = bad }, "P");
            var s = new Source();
            s.View = view => { s.Process = bad; return view; };
            Reject(s, "PWAVP");
        }
        var w = new Source().Window!;
        foreach (var bad in new GingerWindowSample?[] {
            null, w with { Main = 99 }, w with { Table = 99 }, w with { MainPid = 6 },
            w with { TablePid = 6 }, w with { Foreground = 0 }, w with { Foreground = 99 },
            w with { Popup = 0 }, w with { Popup = 99 }, w with { MainVisible = false },
            w with { MainEnabled = false }, w with { Minimized = true }, w with { Child = false },
            w with { TableVisible = false }, w with { TableEnabled = false }, w with { TableClass = "" }
        })
        {
            Reject(new Source { Window = bad }, "PW");
            var s = new Source();
            s.View = view => { s.Window = bad; return view; };
            Reject(s, "PWAVPW");
        }
        var changed = new Source();
        changed.View = view => { changed.Window = w with { TableClass = "Replacement" }; return view; };
        Reject(changed, "PWAVPW");
        foreach (var invalid in new[] {
            Target with { ProcessId = 0 }, Target with { Started = 0 }, Target with { Started = long.MaxValue },
            Target with { Main = 0 }, Target with { Table = 0 }, Target with { Main = Target.Table }
        })
        {
            var s = new Source();
            Reject(s, "", new(invalid, s, s));
        }
    }

    private static void ProofFailures()
    {
        foreach (var bad in new Func<GingerAccessSample, GingerAccessSample?>[] {
            _ => null, a => a with { SessionLockHeld = false }, a => a with { CanRead = false },
            a => a with { CanWrite = true }, a => a with { CanMatch = true },
            a => a with { CanWrite = null }, a => a with { CanMatch = null },
            a => a with { LeaseId = Guid.Empty }, a => a with { Target = Target with { Started = 124 } },
            a => a with { Probe = new(a.Probe.Budget) }
        })
        {
            Reject(new Source { Access = bad }, "PWA");
            var s = new Source();
            s.View = view => { s.Access = bad; return view; };
            Reject(s, "PWAVPWA");
        }
        foreach (var bad in new Func<GingerViewSample, GingerViewSample?>[] {
            _ => null, v => v with { UniqueTable = false }, v => v with { NewMatchingTabSelected = false },
            v => v with { TableClass = "Replacement" },
            v => v with { Total = 0 }, v => v with { Total = 501 }, v => v with { Supplier = " (null) " },
            v => v with { Document = " " }, v => v with { Document = "X\nY" },
            v => v with { Supplier = new string('Y', 513) }, v => v with { Target = Target with { Table = 44 } },
            v => v with { Probe = new(v.Probe.Budget) }, _ => throw new IOException("private")
        }) Reject(new Source { View = bad }, "PWAV");

        var rotated = new Source();
        rotated.View = v => { rotated.Lease = Guid.NewGuid(); return v; };
        Reject(rotated, "PWAVPWA");
        GingerAccessSample? cached = null;
        Reject(new Source { Access = a => cached ??= a }, "PWAVPWA");
        foreach (var (edit, expected) in new (Action<Source>, string)[] {
            (s => s.View = v => v with { Supplier = "Other" }, "PWAVPWA"),
            (s => s.View = v => v with { Document = "999" }, "PWAVPWA"),
            (s => s.View = v => v with { Total = 499 }, "PWAVPWA"),
            (s => s.Lease = Guid.NewGuid(), "PWA"),
            (s => s.Window = s.Window! with { TableClass = "Different" }, "PW"),
            (_ => { }, "PWAV") // replay the old view unchanged
        })
        {
            var s = new Source();
            GingerViewSample? old = null;
            s.View = v => old = v;
            var observer = s.Create();
            if (observer.Inspect(Limit, default) is null || old is null) throw new Exception("No first observation");
            s.View = _ => old;
            edit(s);
            Reject(s, "PWAVPWA" + expected, observer);
        }
    }

    private static void Budgets()
    {
        foreach (var stage in new[] { "", "P", "PW", "PWA", "PWAV", "PWAVP", "PWAVPW", "PWAVPWA" })
        {
            using var cancel = new CancellationTokenSource();
            var s = new Source();
            if (stage == "") cancel.Cancel();
            s.Step = (steps, _) => { if (steps == stage) cancel.Cancel(); };
            var observer = s.Create();
            try { observer.Inspect(Limit, cancel.Token); throw new Exception("Ignored cancellation"); }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token) { }
            Reject(s, stage, observer);
        }
        foreach (var delay in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(200), TimeSpan.MaxValue })
        {
            var s = new Source { View = v => { Thread.Sleep(250); return v; } };
            var observer = s.Create();
            try { observer.Inspect(delay, default); throw new Exception("Ignored deadline"); }
            catch (TimeoutException) { }
            Reject(s, delay == TimeSpan.FromMilliseconds(200) ? "PWAV" : "", observer);
        }
        var nested = new Source();
        var once = nested.Create();
        nested.View = v => once.Inspect(Limit, default) is null ? v : null;
        Reject(nested, "PWAV", once);
    }

    internal static void Run()
    {
        foreach (var x86 in new[] { true, false })
        {
            using var cancel = new CancellationTokenSource();
            var s = new Source(x86);
            if (!x86) s.Process = s.Process! with { VirtualBytes = Stop + 1 };
            GingerProbeBudget? shared = null;
            TimeSpan prior = Limit;
            s.Step = (_, budget) =>
            {
                shared ??= budget;
                var remaining = budget.Remaining();
                if (budget != shared || budget.Token != cancel.Token || remaining > prior)
                    throw new Exception("Budget changed");
                prior = remaining;
            };
            var actual = s.Create().Inspect(Limit, cancel.Token);
            var owner = new GingerBaselineOwner(5, 123, 42, 43, "500", "Тест 🌸", 500);
            if (actual != new GingerBaselineObservation(owner, true, true, true, true, false, false) ||
                s.Steps != "PWAVPWA") throw new Exception("Missing verified observation");
        }
        PlatformFailures();
        ProofFailures();
        Budgets();
        Console.WriteLine("PASS: isolated Ginger observer, x86/x64 thresholds, identity, focus, grid, proof freshness, lock, permissions, cancellation and time");
    }
}

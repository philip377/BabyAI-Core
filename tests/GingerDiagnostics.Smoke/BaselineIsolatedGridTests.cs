using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineIsolatedGridTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private const long Ceiling = 1792L * 1024 * 1024;

    private sealed class Platform(GingerObservedTarget target) : IGingerBaselinePlatform
    {
        internal GingerProcessSample Process = new(target.ProcessId, target.Started, "Ginger4.exe",
            true, target.Is32Bit, 64L * 1024 * 1024);
        internal GingerWindowSample Window = new(target.Main, target.Table, target.ProcessId,
            target.ProcessId, target.Main, target.Main, true, true, false, true, true, true, "Grid");
        internal int Processes, Windows;

        public GingerProcessSample? ProcessSample(int pid, GingerProbeBudget budget)
        {
            budget.Remaining();
            Processes++;
            return pid == target.ProcessId ? Process : null;
        }

        public GingerWindowSample? WindowSample(GingerProcessSample process, long table, GingerProbeBudget budget)
        {
            budget.Remaining();
            Windows++;
            return process == Process && table == target.Table ? Window : null;
        }
    }

    private static GingerProbe Probe(GingerObservedTarget target, CancellationToken revoked,
        CancellationToken caller = default, TimeSpan? limit = null)
    {
        var budget = new GingerProbeBudget(limit ?? Limit, caller);
        if (!budget.Bind(new GingerReadLifetime(revoked, DateTimeOffset.UtcNow.Add(Limit + Limit), target)))
            throw new Exception("Test grid lease unavailable");
        budget.OpenView();
        return new(budget);
    }

    private static void Reject(GingerBaselineGrid source, GingerProbe probe, string scenario)
    {
        if (source.ReadGrid(probe) is not null)
            throw new Exception("Unexpected grid evidence: " + scenario);
    }

    private static void Guards(GingerObservedTarget target)
    {
        using var active = new CancellationTokenSource();
        var platform = new Platform(target);
        var source = new GingerBaselineGrid(target, platform);
        Reject(source, new(new(Limit, default)), "unbound");
        var wrong = Probe(target with { Table = 44 }, active.Token);
        Reject(source, wrong, "other table");
        var closed = Probe(target, active.Token);
        closed.Budget.CloseView();
        Reject(source, closed, "outside view");
        using var retired = new CancellationTokenSource();
        var revoked = Probe(target, retired.Token);
        retired.Cancel();
        Reject(source, revoked, "revoked");
        if (platform.Processes != 0 || platform.Windows != 0)
            throw new Exception("Grid measured without an active grant");

        var changed = new Platform(target);
        changed.Process = changed.Process with { Started = target.Started + 1 };
        Reject(new(target, changed), Probe(target, active.Token), "process changed");
        var unfocused = new Platform(target);
        unfocused.Window = unfocused.Window with { Foreground = 0 };
        Reject(new(target, unfocused), Probe(target, active.Token), "lost focus");
        if (target.Is32Bit)
        {
            var full = new Platform(target);
            full.Process = full.Process with { VirtualBytes = Ceiling };
            Reject(new(target, full), Probe(target, active.Token), "x86 capacity before launch");
        }
        using var stop = new CancellationTokenSource();
        var cancelled = Probe(target, active.Token, stop.Token);
        stop.Cancel();
        try { source.ReadGrid(cancelled); throw new Exception("Ignored grid cancellation"); }
        catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token) { }
        var expired = Probe(target, active.Token, limit: TimeSpan.FromMilliseconds(80));
        Thread.Sleep(100);
        try { source.ReadGrid(expired); throw new Exception("Ignored grid deadline"); }
        catch (TimeoutException) { }
    }

    private static void ReadTable(GingerObservedTarget target)
    {
        using var active = new CancellationTokenSource();
        var platform = new Platform(target);
        var source = new GingerBaselineGrid(target, platform);
        var probe = Probe(target, active.Token);
        try
        {
            var reply = source.ReadGrid(probe);
            if (reply is not { Complete: true, WindowCount: 6 } || reply.Probe != probe ||
                reply.Target != target || reply.Tables.Length != 1 || platform.Processes < 2 || platform.Windows < 2 ||
                GingerBaselineView.CountRows(reply, probe, target) != 500)
                throw new Exception("Missing complete grid evidence");
            var grid = reply.Grid;
            if (grid.Table != target.Table || !grid.Children.Exact(503) || grid.CountAfter != 503 ||
                grid.Items.Length != 503 || grid.Items[0].Role != 3 || grid.Items[502].Role != 3 ||
                grid.Checkpoints.Length != 32 || grid.Checkpoints[^1].Index != 496 ||
                !grid.Items[1].CellRoles.SequenceEqual(new[] { 26, 25, 25, 25 }) ||
                !grid.RepeatedHeader.Select(c => c.Label.ToLowerInvariant())
                    .SequenceEqual(new[] { "", "название в прайсе", "цена", "товар" }))
                throw new Exception("Changed grid structure");
            int measured = platform.Processes;
            Reject(source, probe, "repeated challenge");
            Reject(new(target, platform), new(probe.Budget), "second grid on one budget");
            if (platform.Processes != measured) throw new Exception("Repeated grid reached the platform");
        }
        finally { probe.Budget.CloseView(); }

        foreach (var (table, fault) in new[] {
            (44, "truncated"), (45, "partial cells"), (46, "different header"),
            (47, "different owner"), (48, "missing checkpoint"), (49, "x86 capacity at checkpoint"),
            (51, "ambiguous product table"), (52, "wrong target"), (53, "late failure")
        })
        {
            if (table == 49 && !target.Is32Bit) continue;
            var scenario = target with { Table = table };
            var request = Probe(scenario, active.Token);
            try { Reject(new(scenario, new Platform(scenario)), request, fault); }
            finally { request.Budget.CloseView(); }
        }
    }

    private static async Task Interrupt(GingerObservedTarget target, string mode)
    {
        // The worker has to reach the blocked checkpoint before we cancel. Only
        // its PID crosses this local signal channel. No user process is queried.
        var blocked = target with { Table = 50, Started = DateTime.UtcNow.Ticks };
        string key = @"Local\unix-test-grid-" + blocked.Started.ToString(CultureInfo.InvariantCulture);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-ready", out bool created);
        if (!created) throw new Exception("Grid test signal already in use");
        using var map = MemoryMappedFile.CreateNew(key + "-pid", 4);
        using var view = map.CreateViewAccessor(0, 4);
        using var lease = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var lifetime = new GingerReadLifetime(lease.Token, DateTimeOffset.UtcNow.Add(Limit + Limit), blocked);
        var source = new GingerBaselineGrid(blocked, new Platform(blocked));
        var read = Task.Factory.StartNew(() =>
        {
            var budget = new GingerProbeBudget(Limit, caller.Token);
            if (!budget.Bind(lifetime)) throw new Exception("Grid lifetime was not bound");
            budget.OpenView();
            try { return source.ReadGrid(new(budget)); }
            finally { budget.CloseView(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            if (WaitHandle.WaitAny([ready, ((IAsyncResult)read).AsyncWaitHandle], Limit) != 0)
                throw new Exception("Grid worker never reached the blocked checkpoint");
            using var child = Process.GetProcessById(view.ReadInt32(0));
            if (child.Id == Environment.ProcessId || child.HasExited || child.SafeHandle.IsInvalid)
                throw new Exception("Expected a live isolated grid worker");
            if (mode == "retire") lifetime.Retire();
            else if (mode == "cancel") caller.Cancel();
            else lease.Cancel();
            try
            {
                if (await read.WaitAsync(TimeSpan.FromSeconds(5)) is not null || mode == "cancel")
                    throw new Exception("Aborted grid accepted or caller cancellation lost");
            }
            catch (OperationCanceledException ex) when (mode == "cancel" && ex.CancellationToken == caller.Token) { }
            if (!child.HasExited) throw new Exception("Aborted grid left a worker running");
        }
        finally { lease.Cancel(); }
    }

    // Both workers run through a real temporary lease, with a fake platform
    // and in-memory tab frames. No complete source exists in the application.
    private sealed class TestView(GingerObservedTarget target, Platform platform) : IGingerBaselineViewSource
    {
        private readonly GingerBaselineDocument document = new(target, platform);
        private readonly GingerBaselineGrid grid = new(target, platform);
        private readonly BaselineViewTests.Source tabs = new(target);
        internal string Steps = "";

        public GingerDocumentEvidence? ReadDocument(GingerProbe challenge)
        {
            Steps += "D";
            return document.ReadDocument(challenge);
        }

        public GingerTabEvidence? ReadTabs(GingerProbe challenge)
        {
            Steps += "T";
            return tabs.ReadTabs(challenge);
        }

        public GingerGridEvidence? ReadGrid(GingerProbe challenge)
        {
            Steps += "G";
            return grid.ReadGrid(challenge);
        }
    }

    private static void Combined(bool x86)
    {
        using var grant = new BaselineLeaseTests.Fixture(x86);
        var target = grant.Target;
        var platform = new Platform(target);
        var source = new TestView(target, platform);
        var view = new GingerBaselineView(target, source);
        var observer = new GingerBaselineObserver(target, platform, new GingerBaselineProofs(grant.Lease, view.ReadView));
        var observed = observer.Inspect(TimeSpan.FromSeconds(45), default);
        if (source.Steps != "DTGTD" || grant.Calls != 2 ||
            observed is not { SessionLockHeld: true, CanMatch: false, CanWrite: false, NewMatchingTabSelected: true } ||
            observed.Owner != new GingerBaselineOwner(5, 123, 42, 43, "500", "Тест 🌸", 500))
            throw new Exception("Incomplete independent view or unexpected permissions");
    }

    internal static async Task Run()
    {
        using var package = GingerBaselineHost.OpenGridPackage();
        using var fieldPackage = GingerBaselineHost.OpenDocumentPackage();
        foreach (var (file, marker) in new[] {
            ("ginger-document-source.cs", "synthetic-document-secret"),
            ("ginger-grid-source.cs", "synthetic-grid-only"),
            ("ginger-evidence-windows.cs", "synthetic-platform-only")
        })
        {
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Ginger", file));
            if (!source.Contains(marker, StringComparison.Ordinal) || source.Contains("DllImport") ||
                source.Contains("Accessibility")) throw new Exception("Only synthetic grid dependencies are allowed");
        }
        foreach (bool x86 in new[] { false, true })
        {
            var target = new GingerObservedTarget(5, 123, 42, 43, x86);
            Guards(target);
            ReadTable(target);
            Combined(x86);
            foreach (string mode in new[] { "revoke", "retire", "cancel" }) await Interrupt(target, mode);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit isolated grid, 503 slots, 500 rows, temporary lease, field/grid/field, synthetic tabs, strict checkpoints and blocked worker termination");
        }
    }
}

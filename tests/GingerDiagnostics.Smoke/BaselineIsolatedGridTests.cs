using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text.Json;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineIsolatedGridTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private const long Ceiling = 1792L * 1024 * 1024;

    internal sealed class Platform(GingerObservedTarget target) : IGingerBaselinePlatform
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

        var changedClass = new Platform(target);
        var shared = Probe(target, active.Token);
        try
        {
            shared.Budget.RequireTableClass("Grid");
            changedClass.Window = changedClass.Window with { TableClass = "Replacement" };
            if (new GingerBaselineTabSource(target, changedClass).ReadTabs(shared) is not null ||
                changedClass.Windows != 1) throw new Exception("Class change reached tab worker");
            changedClass.Window = changedClass.Window with { TableClass = "Grid" };
            Reject(new(target, changedClass), new(shared.Budget), "class restored after mismatch");
            if (changedClass.Windows != 1) throw new Exception("Rejected view authorized another worker");
        }
        finally { shared.Budget.CloseView(); }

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

    private static void ReadTabs(GingerObservedTarget target)
    {
        using var active = new CancellationTokenSource();
        var platform = new Platform(target);
        var source = new GingerBaselineTabSource(target, platform);
        var other = Probe(target with { Table = 44 }, active.Token);
        try
        {
            if (source.ReadTabs(other) is not null || source.ReadTabs(new(new(Limit, default))) is not null ||
                platform.Processes != 0 || platform.Windows != 0)
                throw new Exception("Tab worker accepted a missing grant or another target");
        }
        finally { other.Budget.CloseView(); }

        var first = Probe(target, active.Token, limit: Limit + Limit);
        try
        {
            var verifier = new GingerBaselineTabs();
            var firstResult = source.ReadTabs(first);
            if (firstResult is null || !verifier.Verify(firstResult, first, target) ||
                firstResult.Before.Frames[0].Lines is not ["First"] ||
                firstResult.Before.Frames[1].Lines is not ["Сопоставление - новые"] ||
                firstResult.Before.Frames[2].Lines is not ["Last"] ||
                firstResult.After.Frames.Any(frame => frame.Lines is not null))
                throw new Exception("Independent tab evidence or synthetic OCR was incomplete");
            int measured = platform.Processes;
            if (source.ReadTabs(first) is not null || platform.Processes != measured)
                throw new Exception("Repeated tab challenge reached the platform");
            var second = new GingerProbe(first.Budget);
            var nextResult = source.ReadTabs(second);
            if (nextResult is null || nextResult.Before.Serial <= firstResult.After.Serial ||
                !verifier.Verify(nextResult, second, target) || platform.Processes <= measured)
                throw new Exception("Second independent tab worker did not provide fresh frames");
            measured = platform.Processes;
            if (new GingerBaselineTabSource(target, platform).ReadTabs(new(first.Budget)) is not null ||
                platform.Processes != measured)
                throw new Exception("Third tab request escaped the view budget");
        }
        finally { first.Budget.CloseView(); }

        foreach (var (table, fault) in new[] {
            (61, "last pixel changed"), (62, "missing second set"), (63, "foreign parent"),
            (64, "different text on selected tab"), (65, "lost x86 capacity"),
            (66, "lost focus on final sample"), (67, "late failure")
        })
        {
            if (table == 65 && !target.Is32Bit) continue;
            var scenario = target with { Table = table };
            var request = Probe(scenario, active.Token);
            try
            {
                var invalid = new GingerBaselineTabSource(scenario, new Platform(scenario));
                if (invalid.ReadTabs(request) is not null)
                    throw new Exception("Unexpected tab evidence: " + fault);
            }
            finally { request.Budget.CloseView(); }
        }
    }

    private static async Task Interrupt(GingerObservedTarget target, string mode, bool tabs)
    {
        // The worker has to reach the blocked checkpoint before we cancel. Only
        // its PID crosses this local signal channel. No user process is queried.
        var blocked = target with { Table = 50, Started = DateTime.UtcNow.Ticks };
        string worker = tabs ? "tabs" : "grid";
        string key = $@"Local\unix-test-{worker}-" + blocked.Started.ToString(CultureInfo.InvariantCulture);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-ready", out bool created);
        if (!created) throw new Exception($"{worker} test signal already in use");
        using var map = MemoryMappedFile.CreateNew(key + "-pid", 4);
        using var view = map.CreateViewAccessor(0, 4);
        using var lease = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var lifetime = new GingerReadLifetime(lease.Token, DateTimeOffset.UtcNow.Add(Limit + Limit), blocked);
        var platform = new Platform(blocked);
        var read = Task.Factory.StartNew<object?>(() =>
        {
            var budget = new GingerProbeBudget(Limit, caller.Token);
            if (!budget.Bind(lifetime)) throw new Exception($"{worker} lifetime was not bound");
            budget.OpenView();
            try
            {
                return tabs ? new GingerBaselineTabSource(blocked, platform).ReadTabs(new(budget))
                            : new GingerBaselineGrid(blocked, platform).ReadGrid(new(budget));
            }
            finally { budget.CloseView(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            if (WaitHandle.WaitAny([ready, ((IAsyncResult)read).AsyncWaitHandle], Limit) != 0)
                throw new Exception($"{worker} worker never reached the blocked checkpoint");
            using var child = Process.GetProcessById(view.ReadInt32(0));
            if (child.Id == Environment.ProcessId || child.HasExited || child.SafeHandle.IsInvalid)
                throw new Exception($"Expected a live isolated {worker} worker");
            (tabs ? BaselineReaderPackageTests.Tabs : BaselineReaderPackageTests.Grid).CheckLocked();
            if (mode == "retire") lifetime.Retire();
            else if (mode == "cancel") caller.Cancel();
            else lease.Cancel();
            try
            {
                if (await read.WaitAsync(TimeSpan.FromSeconds(5)) is not null || mode == "cancel")
                    throw new Exception($"Aborted {worker} accepted or caller cancellation lost");
            }
            catch (OperationCanceledException ex) when (mode == "cancel" && ex.CancellationToken == caller.Token) { }
            if (!child.HasExited) throw new Exception($"Aborted {worker} left a worker running");
        }
        finally { lease.Cancel(); }
    }

    // All workers run under one temporary lease with the fake platform,
    // synthetic bitmaps and an in-memory PNG decoder.
    internal sealed class TestView(GingerObservedTarget target, Platform platform) : IGingerBaselineViewSource
    {
        private readonly GingerBaselineViewSource source = new(target, platform);
        internal string Steps = "";

        public GingerDocumentEvidence? ReadDocument(GingerProbe challenge)
        {
            Steps += "D";
            return source.ReadDocument(challenge);
        }

        public GingerTabEvidence? ReadTabs(GingerProbe challenge)
        {
            Steps += "T";
            return source.ReadTabs(challenge);
        }

        public GingerGridEvidence? ReadGrid(GingerProbe challenge)
        {
            Steps += "G";
            return source.ReadGrid(challenge);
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
        var timer = Stopwatch.StartNew();
        var observed = observer.Inspect(TimeSpan.FromSeconds(45), default);
        if (source.Steps != "DTGTD" || grant.Calls != 2 ||
            observed is not { SessionLockHeld: true, CanMatch: false, CanWrite: false, NewMatchingTabSelected: true } ||
            observed.Owner != new GingerBaselineOwner(5, 123, 42, 43, "500", "Тест 🌸", 500))
            throw new Exception("Incomplete independent view or unexpected permissions");
        Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit composed synthetic view, 5 workers in {timer.ElapsedMilliseconds} ms");
    }

    // Keep the lock and capture in separate disposable roots. The latter must
    // start empty. All 35 observation workers share the original lease expiry.
    private static async Task FullCapture(bool x86)
    {
        using var grant = new BaselineLeaseTests.Fixture(x86);
        var target = grant.Target;
        var platform = new Platform(target);
        var source = new TestView(target, platform);
        var view = new GingerBaselineView(target, source);
        var observer = new GingerBaselineObserver(target, platform, new GingerBaselineProofs(grant.Lease, view.ReadView));
        var owner = new GingerBaselineOwner(5, 123, 42, 43, "500", "Тест 🌸", 500);
        var durations = new List<long>();
        var previous = grant.Expires - DateTimeOffset.UtcNow;

        GingerBaselineObservation? Inspect(TimeSpan remaining, CancellationToken token)
        {
            if (remaining <= TimeSpan.Zero || remaining >= previous || durations.Count >= 7)
                throw new Exception("Invalid shared capture budget or repeated observation");
            previous = remaining;
            BaselineLeaseTests.MustBeExclusive(grant.PathName);
            long start = Stopwatch.GetTimestamp();
            var observed = observer.Inspect(remaining, token);
            durations.Add((long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (source.Steps != string.Concat(Enumerable.Repeat("DTGTD", durations.Count)) ||
                grant.Calls != 2 * durations.Count || observed?.Owner != owner)
                throw new Exception("Incorrect observation sequence or missing read-only grant");
            return observed;
        }

        var root = Directory.CreateTempSubdirectory("unix-synthetic-capture-");
        try
        {
            var capture = new GingerBaselineCapture(root.FullName, owner, x86, Inspect);
            var timer = Stopwatch.StartNew();
            var (before, baseline) = await capture.RunAsync(grant.Expires - DateTimeOffset.UtcNow, grant.Revocation.Token);
            timer.Stop();
            BaselineLeaseTests.MustBeExclusive(grant.PathName);
            var rows = before.GetProperty("rows");
            if (durations.Count != 7 || grant.Calls != 14 || source.Steps.Length != 35 ||
                !File.Exists(Path.Combine(root.FullName, "bounds.local.json")) ||
                File.Exists(Path.Combine(root.FullName, "bounds.pending")) ||
                rows.GetArrayLength() != 500 || baseline.GetProperty("row_count").GetInt32() != 500 ||
                !JsonElement.DeepEquals(rows[250].GetProperty("Observation"), baseline.GetProperty("source")))
                throw new Exception("Incomplete synthetic capture or verified readback");
            for (int i = 0; i < rows.GetArrayLength(); i++)
            {
                var cell = rows[i].GetProperty("Observation");
                if (rows[i].GetProperty("Selected").GetBoolean() != (i == 250) ||
                    cell.GetProperty("ObservedRowPosition").GetInt32() != i + 1 ||
                    cell.GetProperty("Title").GetString() != $"Тест 🌸-{i + 1}" ||
                    cell.GetProperty("PriceText").GetString() != "1" ||
                    cell.GetProperty("LinkedProductText").GetString() != "fixture" ||
                    cell.GetProperty("CanMatch").GetBoolean() || cell.GetProperty("IdentityVerified").GetBoolean())
                    throw new Exception("Unexpected synthetic row or permission");
            }
            grant.Lease.Dispose();
            using var nextOwner = File.Open(grant.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit synthetic capture, 500 rows, 35 view workers, " +
                $"total {timer.ElapsedMilliseconds} ms, 7 inspections {durations.Sum()} ms [{string.Join(", ", durations)}]");
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task VerifyAndCapture()
    {
        using var package = GingerBaselineHost.OpenGridPackage();
        using var tabsPackage = GingerBaselineHost.OpenTabsPackage();
        foreach (var (file, marker) in new[] {
            ("ginger-navigation.ps1", "throw 'fixture trap'"),
            ("ginger-document-source.cs", "synthetic-document-secret"),
            ("ginger-grid-source.cs", "synthetic-grid-only"),
            ("ginger-tabs-source.cs", "synthetic-tabs-only"),
            ("ginger-tab-ocr.ps1", "synthetic-ocr-only"),
            ("ginger-evidence-windows.cs", "synthetic-platform-only")
        })
        {
            string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Ginger", file));
            if (!source.Contains(marker, StringComparison.Ordinal) || source.Contains("DllImport") ||
                source.Contains("Accessibility") || source.Contains("Windows.Media.Ocr") ||
                source.Contains("CopyFromScreen") || source.Contains("BitBlt"))
                throw new Exception("Only synthetic view dependencies are allowed");
        }
        await BaselineOperationTests.Run();
        await BaselineOperationFaultTests.Run();
        await BaselineStopWorkerTests.Run();
        foreach (bool x86 in new[] { false, true })
        {
            var target = new GingerObservedTarget(5, 123, 42, 43, x86);
            Guards(target);
            ReadTable(target);
            await BaselineReaderPackageTests.Grid.RejectInputs(x86, Limit,
                token => GingerGridRequest.Create(Probe(target, token), target));
            ReadTabs(target);
            await BaselineReaderPackageTests.Tabs.RejectInputs(x86, Limit,
                token => GingerTabsRequest.Create(Probe(target, token), target));
            Combined(x86);
            await FullCapture(x86);
        }
    }

    internal static async Task Run()
    {
        using var hostPackage = GingerBaselineHost.OpenVerifiedPackage();
        using var fieldPackage = GingerBaselineHost.OpenDocumentPackage();
        await VerifyAndCapture();
        // No outer grid or tab handle may mask a blocked reader releasing its own pins.
        foreach (bool x86 in new[] { false, true })
        {
            var target = new GingerObservedTarget(5, 123, 42, 43, x86);
            foreach (string mode in new[] { "revoke", "retire", "cancel" })
            {
                await Interrupt(target, mode, tabs: false);
                await Interrupt(target, mode, tabs: true);
            }
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit isolated grid, 503 slots, 500 rows, temporary lease, field/grid/field, synthetic tabs, strict checkpoints, six malformed requests, wrong reader and blocked worker termination");
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit isolated tabs, two fresh sets per request, synthetic PNG recognition, field/tab/grid/tab/field, six malformed requests, wrong reader and blocked worker termination");
        }
    }
}

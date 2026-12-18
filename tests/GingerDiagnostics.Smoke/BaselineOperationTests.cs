using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text.Json;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineOperationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    internal sealed class Scenario : IGingerReadAuthority, IGingerBaselinePlatform, IDisposable
    {
        private readonly DirectoryInfo locks = Directory.CreateTempSubdirectory("unix-op-lock-");
        private readonly Guid id = Guid.NewGuid();
        private readonly GingerObservedTarget target;
        private readonly HashSet<GingerProbe> probes = [];
        private Guid lease;
        private GingerProbeBudget? previous;
        private TimeSpan remaining = Limit;
        internal readonly DirectoryInfo Root;
        internal readonly CancellationTokenSource Revocation = new();
        internal readonly BaselineIsolatedGridTests.Platform Platform;
        internal readonly GingerBaselineOperation Operation;
        internal string LockPath => Path.Combine(locks.FullName, "ginger-desktop.lock");
        internal int Calls, Bindings;
        internal DateTimeOffset Expires = DateTimeOffset.UtcNow.Add(Limit);
        internal Func<GingerReadDecision, GingerReadDecision?> Decide = decision => decision;
        internal Action? OnBind;
        internal Func<GingerProbeBudget, GingerProcessSample?>? DuringRead;
        internal int WatchSamples, Sampling;
        private GingerProbeBudget? watchBudget;

        internal Scenario(bool x86, string prefix = "unix-op-")
        {
            Root = Directory.CreateTempSubdirectory(prefix);
            target = new(5, 123, 42, 43, x86);
            Platform = new(target);
            Operation = new(Root.FullName, locks.FullName, id,
                new(5, 123, 42, 43, "500", "Тест 🌸", 500), x86, this, Bind);
        }

        public GingerProcessSample? ProcessSample(int pid, GingerProbeBudget budget)
        {
            // The main read uses the already-bound capture budget. Observation
            // three starts with a new, unbound budget before its fifth decision.
            if (Volatile.Read(ref Calls) != 4 || budget.Revoked != Revocation.Token)
                return Platform.ProcessSample(pid, budget);

            if (Interlocked.Increment(ref Sampling) != 1 || pid != target.ProcessId ||
                (watchBudget ??= budget) != budget || budget == previous || Platform.Windows != 34)
                throw new Exception("Overlapping, rebound or misplaced process probe");
            try
            {
                budget.Remaining();
                Interlocked.Increment(ref WatchSamples);
                var sample = Volatile.Read(ref DuringRead);
                return sample is null ? Platform.Process : sample(budget);
            }
            finally { Interlocked.Decrement(ref Sampling); }
        }

        public GingerWindowSample? WindowSample(GingerProcessSample process, long table, GingerProbeBudget budget)
        {
            if (Volatile.Read(ref Sampling) != 0 || budget == watchBudget)
                throw new Exception("Window access from or during the process watch");
            return Platform.WindowSample(process, table, budget);
        }

        private IGingerReadAuthority Bind(Guid key)
        {
            if (++Bindings != 1 || key == Guid.Empty) throw new Exception("Repeated or missing lease binding");
            BaselineLeaseTests.MustBeExclusive(LockPath);
            lease = key;
            OnBind?.Invoke();
            return this;
        }

        public GingerReadDecision? Inspect(GingerProbe challenge)
        {
            int call = Interlocked.Increment(ref Calls);
            BaselineLeaseTests.MustBeExclusive(LockPath);
            bool before = call % 2 == 1;
            // Each view has two outer measurements and three per worker
            // (start, package verification and reply) for five fresh workers.
            int expected = (call / 2) * 17 + (before ? 1 : 0);
            var left = challenge.Budget.Remaining();
            if (Bindings != 1 || !probes.Add(challenge) || call > 14 || left >= remaining ||
                (previous == challenge.Budget) == before || Platform.Processes != expected ||
                Platform.Windows != expected) throw new Exception("Incorrect grant or observation sequence");
            previous = challenge.Budget;
            remaining = left;
            return Decide(new(challenge, lease, id, target, true, false, false, Expires, Revocation.Token));
        }

        internal async Task RefuseReplay()
        {
            var counts = (Bindings, Calls, Platform.Processes, Platform.Windows, WatchSamples);
            try { await Operation.RunAsync(Limit, default); throw new Exception("Reused operation"); }
            catch (InvalidDataException) { }
            if (Volatile.Read(ref Sampling) != 0 ||
                (Bindings, Calls, Platform.Processes, Platform.Windows, WatchSamples) != counts)
                throw new Exception("Replay reached the authority or platform");
        }

        internal void Unlocked()
        {
            using var next = File.Open(LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        internal MemoryMappedFile CreatePacketTrace() =>
            MemoryMappedFile.CreateNew(@"Local\" + Root.Name + "-trace", 40);

        internal void VerifyPacketTrace(MemoryMappedViewAccessor trace, bool x86, int mode)
        {
            // Mode, opens, child PID, bitness, passes, last row, value reads,
            // encode, disposal and release. A failed second pass issues nothing.
            int pid = trace.ReadInt32(8);
            bool interrupted = mode is 1 or 2;
            int issued = mode == 0 ? 1 : 0;
            if (trace.ReadInt32(0) != mode || trace.ReadInt32(4) != 1 || pid <= 0 || pid == Environment.ProcessId ||
                trace.ReadInt32(12) != (x86 ? 32 : 64) || trace.ReadInt32(16) != 2 ||
                trace.ReadInt32(20) != (interrupted ? 325 : 500) ||
                trace.ReadInt32(24) != (interrupted ? (500 + 324) * 3 : 500 * 6) ||
                trace.ReadInt32(28) != issued || trace.ReadInt32(32) != 1 || trace.ReadInt32(36) != issued)
                throw new Exception($"Unexpected packet reader trace for mode {mode}");
            Process child;
            try { child = Process.GetProcessById(pid); }
            catch (ArgumentException) { return; } // Already removed from the process list.
            using (child)
                if (!child.HasExited) throw new Exception("Packet reader still running after operation");
        }

        public void Dispose()
        {
            Revocation.Dispose();
            Root.Delete(true);
            locks.Delete(true);
        }
    }

    internal static void VerifyReason(Exception error, GingerReadFailure expected)
    {
        var code = error.Data[nameof(GingerReadFailure)];
        if (error.InnerException is not null || error.Data.Count != (expected == GingerReadFailure.Unknown ? 0 : 1) ||
            (code ?? GingerReadFailure.Unknown) is not GingerReadFailure reason || reason != expected ||
            error.Message != GingerReadFailures.Rejected(expected).Message ||
            error.Message.Contains("0x80010100") != (expected == GingerReadFailure.AccessibilityRpc))
            throw new Exception($"Missing or misclassified read failure: {expected}");
    }

    private static async Task Reject(Scenario scenario, int calls, int windows, int bindings = 1,
        GingerReadFailure reason = GingerReadFailure.Unknown)
    {
        try { await scenario.Operation.RunAsync(Limit, default); throw new Exception("Refused operation succeeded"); }
        catch (InvalidDataException ex) when (ex.InnerException is null && !ex.Message.Contains("private"))
        {
            VerifyReason(ex, reason);
        }
        await scenario.RefuseReplay();
        if (scenario.Bindings != bindings || scenario.Calls != calls || scenario.Platform.Windows != windows ||
            File.Exists(Path.Combine(scenario.Root.FullName, "bounds.local.json")))
            throw new Exception("Refusal reached a later stage");
        if (bindings != 0) scenario.Unlocked();
    }

    private static async Task Guards()
    {
        foreach (string marker in new[] { "STOP", "bounds.pending", "bounds.local.json" })
        {
            using var s = new Scenario(true);
            var file = Path.Combine(s.Root.FullName, marker);
            File.WriteAllText(file, "preserve");
            try { await s.Operation.RunAsync(Limit, default); throw new Exception("Reopened a spent directory"); }
            catch (InvalidDataException) { }
            await s.RefuseReplay();
            if (s.Bindings != 0 || s.Platform.Processes != 0 || File.Exists(s.LockPath) ||
                s.Root.EnumerateFileSystemInfos().Count() != 1 || File.ReadAllText(file) != "preserve")
                throw new Exception("Touched a stopped or spent session");
        }
        using (var s = new Scenario(true))
        {
            using var held = File.Open(s.LockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            await Reject(s, 0, 0, 0);
        }
        foreach (long mib in new long[] { 1977, 1792, 0, -1 })
        {
            using var s = new Scenario(true);
            s.Platform.Process = s.Platform.Process with { VirtualBytes = mib * 1024 * 1024 };
            await Reject(s, 0, 0, reason: mib <= 0 ? GingerReadFailure.MetricsUnavailable : GingerReadFailure.AddressSpace);
            if (s.Platform.Processes != 1 || s.Root.EnumerateFileSystemInfos().Any())
                throw new Exception("High memory did not stop at the first process sample");
        }
        foreach (bool x86 in new[] { true, false })
        {
            using var s = new Scenario(x86);
            s.Platform.Process = s.Platform.Process with { Started = 124, VirtualBytes = 1977L * 1024 * 1024 };
            await Reject(s, 0, 0, reason: GingerReadFailure.ProcessChanged);
        }
        using (var s = new Scenario(true))
        {
            s.Platform.Process = s.Platform.Process with { ImageName = "unknown", VirtualBytes = 0 };
            await Reject(s, 0, 0);
        }
        using (var s = new Scenario(false))
        {
            s.Platform.Process = s.Platform.Process with { VirtualBytes = 0 };
            s.Decide = _ => throw new System.Runtime.InteropServices.COMException("private", unchecked((int)0x80010100));
            await Reject(s, 1, 1); // Not an exception from the main reader.
        }
        foreach (var deny in new Func<GingerReadDecision, GingerReadDecision?>[] {
            _ => null, d => d with { CanRead = false }, d => d with { CanWrite = true },
            d => d with { CanMatch = true }, d => d with { LeaseId = Guid.NewGuid() },
            d => d with { OperationId = Guid.NewGuid() }, d => d with { Revoked = default },
            d => d with { ExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(-1) }
        })
        {
            using var s = new Scenario(true);
            s.Decide = deny;
            await Reject(s, 1, 1);
        }
        using (var s = new Scenario(false))
        {
            s.OnBind = () => throw new IOException("private");
            await Reject(s, 0, 0);
        }
        using (var s = new Scenario(true))
        {
            using var caller = new CancellationTokenSource();
            s.OnBind = caller.Cancel;
            try { await s.Operation.RunAsync(Limit, caller.Token); throw new Exception("Ignored cancellation"); }
            catch (OperationCanceledException ex) when (ex.CancellationToken == caller.Token) { }
            await s.RefuseReplay();
            if (s.Bindings != 1 || s.Platform.Processes != 0) throw new Exception("Late lock cancellation");
            s.Unlocked();
        }
        using (var s = new Scenario(false))
        {
            s.OnBind = () => Thread.Sleep(250);
            try { await s.Operation.RunAsync(TimeSpan.FromMilliseconds(150), default); throw new Exception("Late bind"); }
            catch (TimeoutException) { }
            await s.RefuseReplay();
            if (s.Platform.Processes != 0 || s.Calls != 0) throw new Exception("Binding reset the deadline");
            if (s.Bindings > 0) s.Unlocked();
        }
        using (var s = new Scenario(true))
        {
            s.Decide = decision =>
            {
                if (s.Calls == 2) s.Platform.Process = s.Platform.Process with { Started = 124 };
                return decision;
            };
            await Reject(s, 2, 17, reason: GingerReadFailure.ProcessChanged);
            if (s.Platform.Processes != 18) throw new Exception("Replacement process reached a window");
        }
        var outer = new GingerProbeBudget(Limit, default);
        var inner = new GingerProbeBudget(Limit, default, outer);
        inner.Report(GingerReadFailure.Unknown);
        inner.Report((GingerReadFailure)999);
        inner.Report(GingerReadFailure.MetricsUnavailable);
        outer.Report(GingerReadFailure.ProcessChanged);
        if (outer.Failure != GingerReadFailure.MetricsUnavailable || inner.Failure != outer.Failure)
            throw new Exception("Confirmed cause was replaced");
        Console.WriteLine("PASS: first confirmed failure, process identity before x86 capacity, missing metrics and unknown causes");
        Console.WriteLine("PASS: spent roots, lock contention, x86 1977 MiB before window access, process swap, " +
            "denied grants, shared deadline, cancellation and no replay");
    }

    internal static async Task Run()
    {
        await Guards();
        foreach (bool x86 in new[] { false, true })
        {
            using var s = new Scenario(x86, "unix-op-packet-" + Guid.NewGuid().ToString("N") + "-");
            using var map = s.CreatePacketTrace();
            using var trace = map.CreateViewAccessor(0, 40);
            trace.Write(0, 0);
            var pending = s.Operation.RunAsync(Limit, default);
            // The first task can advance while this concurrent call is rejected.
            try { await s.Operation.RunAsync(Limit, default); throw new Exception("Concurrent read"); }
            catch (InvalidDataException) { }
            var (table, baseline) = await pending;
            var rows = table.GetProperty("rows");
            if (s.Calls != 14 || s.Bindings != 1 || rows.GetArrayLength() != 500 ||
                baseline.GetProperty("row_count").GetInt32() != 500 ||
                !rows[250].GetProperty("Selected").GetBoolean() ||
                !JsonElement.DeepEquals(rows[250].GetProperty("Observation"), baseline.GetProperty("source")) ||
                !File.Exists(Path.Combine(s.Root.FullName, "bounds.local.json")) ||
                File.Exists(Path.Combine(s.Root.FullName, "bounds.pending")))
                throw new Exception("Incomplete operation");
            await s.RefuseReplay();
            s.VerifyPacketTrace(trace, x86, 0);
            s.Unlocked();
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit read operation, one binding, 7 observations, " +
                "35 workers, 14 fresh checks, 500 verified rows and exclusive lifetime");
        }
    }
}

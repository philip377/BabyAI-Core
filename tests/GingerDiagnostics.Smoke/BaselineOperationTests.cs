using System.Runtime.Versioning;
using System.Text.Json;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineOperationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    internal sealed class Scenario : IGingerReadAuthority, IDisposable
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

        internal Scenario(bool x86, string prefix = "unix-op-")
        {
            Root = Directory.CreateTempSubdirectory(prefix);
            target = new(5, 123, 42, 43, x86);
            Platform = new(target);
            Operation = new(Root.FullName, locks.FullName, id,
                new(5, 123, 42, 43, "500", "Тест 🌸", 500), x86, Platform, Bind);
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
            var counts = (Bindings, Calls, Platform.Processes, Platform.Windows);
            try { await Operation.RunAsync(Limit, default); throw new Exception("Reused operation"); }
            catch (InvalidDataException) { }
            if ((Bindings, Calls, Platform.Processes, Platform.Windows) != counts)
                throw new Exception("Replay reached the authority or platform");
        }

        internal void Unlocked()
        {
            using var next = File.Open(LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        public void Dispose()
        {
            Revocation.Dispose();
            Root.Delete(true);
            locks.Delete(true);
        }
    }

    private static async Task Reject(Scenario scenario, int calls, int windows, int bindings = 1)
    {
        try { await scenario.Operation.RunAsync(Limit, default); throw new Exception("Refused operation succeeded"); }
        catch (InvalidDataException ex) when (ex.InnerException is null && !ex.Message.Contains("private")) { }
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
        using (var s = new Scenario(true))
        {
            s.Platform.Process = s.Platform.Process with { VirtualBytes = 1977L * 1024 * 1024 };
            await Reject(s, 0, 0);
            if (s.Platform.Processes != 1 || s.Root.EnumerateFileSystemInfos().Any())
                throw new Exception("High memory did not stop at the first process sample");
        }
        using (var s = new Scenario(false))
        {
            s.Platform.Process = s.Platform.Process with { Started = 124 };
            await Reject(s, 0, 0);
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
            await Reject(s, 2, 17);
            if (s.Platform.Processes != 18) throw new Exception("Replacement process reached a window");
        }
        Console.WriteLine("PASS: spent roots, lock contention, x86 1977 MiB before window access, process swap, " +
            "denied grants, shared deadline, cancellation and no replay");
    }

    internal static async Task Run()
    {
        await Guards();
        foreach (bool x86 in new[] { false, true })
        {
            using var s = new Scenario(x86);
            var pending = s.Operation.RunAsync(Limit, default);
            // The first task can advance while this concurrent call is rejected.
            try { await s.Operation.RunAsync(Limit, default); throw new Exception("Concurrent read"); }
            catch (InvalidDataException) { }
            var (table, baseline) = await pending;
            var rows = table.GetProperty("rows");
            if (s.Calls != 14 || s.Bindings != 1 || rows.GetArrayLength() != 500 ||
                baseline.GetProperty("row_count").GetInt32() != 500 ||
                !JsonElement.DeepEquals(rows[250].GetProperty("Observation"), baseline.GetProperty("source")) ||
                !File.Exists(Path.Combine(s.Root.FullName, "bounds.local.json")) ||
                File.Exists(Path.Combine(s.Root.FullName, "bounds.pending")))
                throw new Exception("Incomplete operation");
            s.Unlocked();
            await s.RefuseReplay();
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit read operation, one binding, 7 observations, " +
                "35 workers, 14 fresh checks, 500 verified rows and exclusive lifetime");
        }
    }
}

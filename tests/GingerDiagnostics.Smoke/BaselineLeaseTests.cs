using BabyAI.Desktop;
using System.Runtime.InteropServices;

// All files, targets and decisions used here belong to disposable test fixtures.
// In particular, do not construct a production session to exercise its lock.
internal static class BaselineLeaseTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static GingerProbeBudget Budget() => new(Limit, default);
    private static GingerProbe Next() => new(Budget());

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    internal sealed class Fixture : IGingerReadAuthority, IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("unix-lease-test-");
        internal readonly CancellationTokenSource Revocation = new();
        internal readonly Guid Operation = Guid.NewGuid();
        internal readonly GingerObservedTarget Target;
        internal readonly GingerBaselineLease Lease;
        internal DateTimeOffset Expires = DateTimeOffset.UtcNow.AddMinutes(3);
        internal Func<GingerReadDecision, GingerReadDecision?> Decide = d => d;
        internal string PathName => Path.Combine(root.FullName, "ginger-desktop.lock");
        internal int Calls;

        internal Fixture(bool x86 = true, long started = 123)
        {
            Target = new(5, started, 42, 43, x86);
            try { Lease = GingerBaselineLease.Acquire(root.FullName, Operation, Target, _ => this, Budget()); }
            catch { Revocation.Dispose(); root.Delete(true); throw; }
        }

        public GingerReadDecision? Inspect(GingerProbe challenge)
        {
            Interlocked.Increment(ref Calls);
            challenge.Budget.Remaining();
            return Decide(new(challenge, Lease.Id, Operation, Target, true, false, false, Expires, Revocation.Token));
        }

        internal GingerBaselineObserver Observe(BaselineObserverTests.Source source) =>
            new(source.Binding, source, new GingerBaselineProofs(Lease, source.ReadView));

        internal void Refused(GingerProbe? probe = null)
        {
            if (Lease.ReadAccess(probe ?? Next()) is not null) throw new Exception("Unsafe access proof");
            int calls = Calls;
            Decide = d => d;
            if (Lease.ReadAccess(Next()) is not null || Calls != calls) throw new Exception("Revived failed lease");
        }

        public void Dispose()
        {
            Lease.Dispose();
            Revocation.Dispose();
            root.Delete(true);
        }
    }

    private static void RejectOpen(string root)
    {
        try { using var other = GingerBaselineFileLock.Acquire(root, Budget()); }
        catch (InvalidDataException ex) when (ex.InnerException is null && !ex.Message.Contains(root)) { return; }
        throw new Exception("Lock acquired without exclusive ownership");
    }

    internal static void MustBeExclusive(string path)
    {
        foreach (var access in new[] { FileAccess.Read, FileAccess.Write })
        {
            try
            {
                using var second = File.Open(path, FileMode.Open, access, FileShare.ReadWrite | FileShare.Delete);
                throw new Exception("Lock allowed another access");
            }
            catch (IOException ex) when ((uint)ex.HResult == 0x80070020u) { }
        }
        try { File.Move(path, path + ".replacement"); throw new Exception("Lock allowed rename"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Ownership()
    {
        var root = Directory.CreateTempSubdirectory("unix-lock-owner-");
        try
        {
            var name = Path.Combine(root.FullName, "ginger-desktop.lock");
            File.WriteAllText(name, "existing");
            using (var foreign = File.Open(name, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                RejectOpen(root.FullName);
            using var first = GingerBaselineFileLock.Acquire(root.FullName, Budget());
            if (!first.IsHeld(Budget())) throw new Exception("Unverifiable first lock");
            MustBeExclusive(name);
            RejectOpen(root.FullName);
            first.Dispose();
            if (first.IsHeld(Budget()) || File.ReadAllText(name) != "existing")
                throw new Exception("Released lock retained authority or modified data");

            File.Move(name, name + ".old");
            using (var fresh = GingerBaselineFileLock.Acquire(root.FullName, Budget()))
                if (!fresh.IsHeld(Budget()) || first.IsHeld(Budget())) throw new Exception("Reused owner after replacement");
            if (!CreateHardLinkW(name + ".alias", name, IntPtr.Zero)) throw new Exception("Cannot create test alias");
            RejectOpen(root.FullName);
            File.Delete(name + ".alias");
            File.Delete(name);
            Directory.CreateDirectory(name);
            RejectOpen(root.FullName);
            Directory.Delete(name);
            RejectOpen(Path.Combine(root.FullName, "absent"));
            RejectOpen(Path.Combine(root.FullName, "child", ".."));
            if (File.Exists(name)) throw new Exception("Unexpected creation during rejected acquisition");
            // A link may be unavailable on machines without the Windows developer privilege.
            try { File.CreateSymbolicLink(name, name + ".old"); }
            catch (UnauthorizedAccessException) { return; }
            catch (IOException e) when ((e.HResult & 0xffff) == 1314) { return; }
            RejectOpen(root.FullName);
            if (File.ReadAllText(name + ".old") != "existing") throw new Exception("Followed a link");
        }
        finally { root.Delete(true); }
    }

    private static void Decisions()
    {
        using (var f = new Fixture())
        {
            var probe = Next();
            f.Decide = d => d.Challenge != probe && d.Challenge.Budget == probe.Budget ? d : null;
            var actual = f.Lease.ReadAccess(probe);
            if (actual != new GingerAccessSample(probe, f.Target, f.Lease.Id, true, true, false, false) ||
                f.Lease.Id == Guid.Empty) throw new Exception("Missing bound proof");
            f.Refused(probe);
            if (f.Calls != 1) throw new Exception("Replayed probe reached authority");
            MustBeExclusive(f.PathName);
        }
        foreach (var change in new Func<GingerReadDecision, GingerReadDecision?>[] {
            _ => null, d => d with { CanRead = false }, d => d with { CanRead = null },
            d => d with { CanMatch = true }, d => d with { CanMatch = null },
            d => d with { CanWrite = true }, d => d with { CanWrite = null },
            d => d with { OperationId = Guid.NewGuid() }, d => d with { LeaseId = Guid.NewGuid() },
            d => d with { Target = d.Target with { Started = 124 } },
            d => d with { Target = d.Target with { Table = 99 } },
            d => d with { Target = d.Target with { Is32Bit = false } },
            d => d with { Revoked = default }, d => d with { Revoked = new(true) },
            d => d with { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1) },
            d => d with { Challenge = Next() }, _ => throw new IOException("private"),
            _ => throw new OperationCanceledException(new CancellationToken(true))
        })
        {
            using var f = new Fixture { Decide = change };
            f.Refused();
            if (f.Calls != 1) throw new Exception("Rejected without examining current policy");
        }

        using var alternate = new CancellationTokenSource();
        foreach (string fault in new[] { "revoke", "token", "expiry", "stale", "dispose" })
        {
            using var f = new Fixture();
            GingerReadDecision? old = null;
            f.Decide = d => old = d;
            if (f.Lease.ReadAccess(Next()) is null) throw new Exception("Missing first decision");
            switch (fault)
            {
                case "revoke": f.Revocation.Cancel(); break;
                case "token": f.Decide = d => d with { Revoked = alternate.Token }; break;
                case "expiry": f.Expires = f.Expires.AddMinutes(1); break;
                case "stale": f.Decide = _ => old; break;
                case "dispose": f.Lease.Dispose(); break;
            }
            f.Refused();
            if (f.Calls != (fault is "revoke" or "dispose" ? 1 : 2)) throw new Exception("Wrong policy lifetime");
        }
    }

    private static async Task Races()
    {
        foreach (string fault in new[] { "dispose", "revoke", "overlap", "cancel" })
        {
            using var f = new Fixture();
            using var cancel = new CancellationTokenSource();
            using var resume = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Decide = d =>
            {
                entered.TrySetResult();
                if (!resume.Wait(d.Challenge.Budget.Remaining())) throw new TimeoutException();
                return d;
            };
            var pending = Task.Run(() => f.Lease.ReadAccess(new(new(Limit + Limit, cancel.Token))));
            try
            {
                await entered.Task.WaitAsync(Limit);
                switch (fault)
                {
                    case "dispose": f.Lease.Dispose(); break;
                    case "revoke": f.Revocation.Cancel(); break;
                    case "overlap": f.Refused(); break;
                    case "cancel": cancel.Cancel(); break;
                }
                MustBeExclusive(f.PathName);
            }
            finally { resume.Set(); }
            try
            {
                if (await pending.WaitAsync(Limit) is not null || fault == "cancel")
                    throw new Exception("Accepted a racing result");
            }
            catch (OperationCanceledException ex) when (fault == "cancel" && ex.CancellationToken == cancel.Token) { }
            f.Refused();
            if (f.Calls != 1) throw new Exception("Concurrent access reached policy twice");
            if (fault == "dispose")
            {
                using var next = File.Open(f.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            else MustBeExclusive(f.PathName);
        }
    }

    private static async Task ViewLifetime()
    {
        using (var grant = new Fixture())
        {
            var budget = Budget();
            void Outside()
            {
                try { budget.RequireLease(grant.Target); }
                catch (InvalidDataException) { return; }
                throw new Exception("View grant escaped its callback");
            }
            if (grant.Lease.ReadAccess(new(budget)) is null) throw new Exception("Missing first grant");
            Outside();
            if (grant.Lease.ReadView(new(budget), p =>
            {
                p.Budget.ClaimDocument(grant.Target);
                return new(p, grant.Target, "500", "Test", 500, true, true, "Grid");
            }) is null) throw new Exception("Cannot use active view grant");
            Outside();
            if (grant.Lease.ReadAccess(new(budget)) is null) throw new Exception("Missing final grant");
            Outside();
        }
        foreach (string fault in new[] { "unapproved", "revoked", "disposed", "wrong-budget", "replayed", "postcheck" })
        {
            using var f = new Fixture();
            int calls = 0;
            var budget = Budget();
            var proofs = new GingerBaselineProofs(f.Lease, p =>
            {
                calls++;
                return new(p, f.Target, "500", "Test", 500, true, true, "Grid");
            });
            if (fault != "unapproved" && proofs.ReadAccess(new(budget)) is null)
                throw new Exception("Missing access before view");
            switch (fault)
            {
                case "revoked": f.Revocation.Cancel(); break;
                case "disposed": f.Lease.Dispose(); break;
                case "wrong-budget": budget = Budget(); break;
                case "replayed":
                case "postcheck":
                    if (proofs.ReadView(new(budget)) is null) throw new Exception("First view missing");
                    if (fault == "postcheck" && proofs.ReadAccess(new(budget)) is null)
                        throw new Exception("Missing access after view");
                    break;
            }
            int previous = calls;
            if (proofs.ReadView(new(budget)) is not null || calls != previous)
                throw new Exception("View ran without fresh access");
            f.Refused();
        }

        using var owner = new Fixture();
        using var resume = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new BaselineObserverTests.Source();
        source.View = v =>
        {
            entered.TrySetResult();
            if (!resume.Wait(v.Probe.Budget.Remaining())) throw new TimeoutException();
            return v;
        };
        var pending = Task.Run(() => owner.Observe(source).Inspect(Limit + Limit, default));
        try
        {
            await entered.Task.WaitAsync(Limit);
            owner.Lease.Dispose();
            MustBeExclusive(owner.PathName);
        }
        finally { resume.Set(); }
        if (await pending.WaitAsync(Limit) is not null || owner.Calls != 1 || source.Steps != "PWV")
            throw new Exception("Accepted view after disposal");
        using var reopened = File.Open(owner.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private static void Observer()
    {
        foreach (bool close in new[] { true, false })
        foreach (string step in new[] { "D", "DT", "DTG", "DTGT", "DTGTD" })
        {
            using var f = new Fixture();
            var platform = new BaselineObserverTests.Source();
            var fields = new BaselineViewTests.Source(f.Target);
            fields.OnStep = (at, _) =>
            {
                if (at != step) return;
                if (close) f.Lease.Dispose();
                else f.Revocation.Cancel();
            };
            var reader = new GingerBaselineView(f.Target, fields);
            var observer = new GingerBaselineObserver(f.Target, platform, new GingerBaselineProofs(f.Lease, reader.ReadView));
            if (observer.Inspect(Limit, default) is not null || fields.Steps != step || f.Calls != 1)
                throw new Exception("View continued after access ended");
            f.Refused();
        }
        using (var f = new Fixture())
        {
            var source = new BaselineObserverTests.Source();
            source.View = v => { f.Revocation.Cancel(); return v; };
            if (f.Observe(source).Inspect(Limit, default) is not null || source.Steps != "PWV" || f.Calls != 1)
                throw new Exception("Lost access inside a view probe");
        }
        using (var f = new Fixture())
        {
            var source = new BaselineObserverTests.Source(false);
            if (f.Observe(source).Inspect(Limit, default) is not null || source.Steps != "PW")
                throw new Exception("Read a view for another target");
        }
        using (var f = new Fixture())
        {
            f.Decide = d => { f.Lease.Dispose(); return d; };
            f.Refused();
        }
        using (var f = new Fixture())
        {
            f.Decide = d => { Thread.Sleep(250); return d; };
            try
            {
                f.Lease.ReadAccess(new(new(TimeSpan.FromMilliseconds(200), default)));
                throw new Exception("Accepted a late policy result");
            }
            catch (TimeoutException) { }
            f.Refused();
        }
    }

    internal static async Task Run()
    {
        Ownership();
        Decisions();
        await Races();
        await ViewLifetime();
        Observer();
        Console.WriteLine("PASS: private temporary lock, identity, lifetime, access policy, revocation, contention, disposal, cancellation and timeout");
    }
}

using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineOperationFaultTests
{
    private enum Fault { None, Revoke, Rpc, AtLimit, AboveLimit, NoMetrics, NewPid, NewStart, Missing, Error, Stop, Cancel }

    private static async Task Interrupt(bool x86, Fault fault)
    {
        using var scenario = new BaselineOperationTests.Scenario(x86, "unix-op-fault-" + Guid.NewGuid().ToString("N") + "-");
        string key = @"Local\" + scenario.Root.Name;
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-ready", out bool ownReady);
        using var release = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-release", out bool ownRelease);
        if (!ownReady || !ownRelease) throw new Exception("Test worker signal already in use");
        using var map = MemoryMappedFile.CreateNew(key + "-state", 24);
        using var state = map.CreateViewAccessor(0, 24);
        // Mode, first-read checkpoint count, PID, position, bitness, HRESULT.
        bool rpc = fault == Fault.Rpc;
        state.Write(0, rpc ? 1 : 0);
        using var finishSample = new ManualResetEventSlim();
        string pending = Path.Combine(scenario.Root.FullName, "bounds.pending");
        using var caller = new CancellationTokenSource();
        var limit = TimeSpan.FromSeconds(60);
        var read = scenario.Operation.RunAsync(limit, caller.Token);
        try
        {
            if (WaitHandle.WaitAny([ready, ((IAsyncResult)read).AsyncWaitHandle], limit) != 0 ||
                read.IsCompleted || state.ReadInt32(4) != 1 || state.ReadInt32(12) != 325 ||
                state.ReadInt32(16) != (x86 ? 32 : 64) || state.ReadInt32(20) != 0 || scenario.Calls != 4)
                throw new Exception("Main reader did not reach the first partial read after two complete observations");
            using var child = Process.GetProcessById(state.ReadInt32(8));
            if (child.Id == Environment.ProcessId || child.SafeHandle.IsInvalid || child.HasExited)
                throw new Exception("Synthetic baseline host is not running");
            BaselineLeaseTests.MustBeExclusive(scenario.LockPath);
            BaselineLeaseTests.MustBeExclusive(pending);
            var samples = (scenario.Platform.Processes, scenario.Platform.Windows);
            if (samples != (34, 34)) throw new Exception("Incomplete independent observations");
            // Do not release the blocked child to report the new state. First prove
            // that a sample just under the limit (or above it on x64) was accepted.
            const long limitBytes = 1792L * 1024 * 1024;
            var valid = scenario.Platform.Process with { VirtualBytes = x86 ? limitBytes - 1 : limitBytes + 1 };
            int probes = 0;
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            GingerProcessSample? Sample(GingerProbeBudget budget)
            {
                if (Interlocked.Increment(ref probes) == 1) return valid;
                changed.TrySetResult();
                if (fault == Fault.Stop && !finishSample.Wait(TimeSpan.FromSeconds(10)))
                    throw new Exception("Sample gate timed out");
                return fault switch
                {
                    Fault.AtLimit => valid with { VirtualBytes = limitBytes },
                    Fault.AboveLimit => valid with { VirtualBytes = limitBytes + 1 },
                    Fault.NoMetrics => valid with { VirtualBytes = 0 },
                    Fault.NewPid => valid with { ProcessId = 6, VirtualBytes = limitBytes },
                    Fault.NewStart => valid with { Started = 124, VirtualBytes = limitBytes },
                    Fault.Missing => null,
                    Fault.Error => throw new TimeoutException("synthetic-secret 0x80010100"),
                    _ => valid
                };
            }
            Volatile.Write(ref scenario.DuringRead, Sample);
            await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (fault == Fault.Revoke) scenario.Revocation.Cancel();
            if (fault == Fault.Cancel) caller.Cancel();
            if (rpc) release.Set();
            if (fault == Fault.Stop)
            {
                // STOP must kill the child independently of a slow process sample.
                File.WriteAllText(Path.Combine(scenario.Root.FullName, "STOP"), "test");
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                if (read.IsCompleted || scenario.Sampling != 1) throw new Exception("Detached process watch");
                BaselineLeaseTests.MustBeExclusive(scenario.LockPath);
                BaselineLeaseTests.MustBeExclusive(pending);
                finishSample.Set();
            }
            try
            {
                await read.WaitAsync(TimeSpan.FromSeconds(5));
                throw new Exception("A partial first read yielded a result");
            }
            catch (OperationCanceledException ex) when (fault == Fault.Cancel && ex.CancellationToken == caller.Token) { }
            catch (Exception ex) when (fault != Fault.Cancel && ex is (InvalidDataException or InvalidOperationException))
            {
                BaselineOperationTests.VerifyReason(ex, fault switch
                {
                    Fault.Revoke => GingerReadFailure.PermissionRevoked,
                    Fault.Rpc => GingerReadFailure.AccessibilityRpc,
                    Fault.AtLimit or Fault.AboveLimit => GingerReadFailure.AddressSpace,
                    Fault.NoMetrics => GingerReadFailure.MetricsUnavailable,
                    Fault.NewPid or Fault.NewStart => GingerReadFailure.ProcessChanged,
                    _ => GingerReadFailure.Unknown
                });
                if (ex.InnerException != null || ex.ToString().Contains("synthetic-secret") ||
                    ex.ToString().Contains(scenario.Root.FullName))
                    throw new Exception("Main worker failure exposed private data");
            }
            if (!child.HasExited || caller.IsCancellationRequested != (fault == Fault.Cancel) ||
                scenario.Revocation.IsCancellationRequested != (fault == Fault.Revoke) ||
                state.ReadInt32(20) != (rpc ? unchecked((int)0x80010100) : 0) ||
                (!rpc && release.WaitOne(0)) || scenario.Sampling != 0 || scenario.WatchSamples < 2)
                throw new Exception("Unexpected host failure, cancellation or lifetime");
            await scenario.RefuseReplay();
            if (state.ReadInt32(4) != 1 || scenario.Calls != 4 ||
                (scenario.Platform.Processes, scenario.Platform.Windows) != samples ||
                scenario.Root.EnumerateFiles().Where(f => fault != Fault.Stop || f.Name != "STOP").Single().FullName != pending ||
                (fault == Fault.Stop && !File.Exists(Path.Combine(scenario.Root.FullName, "STOP"))) ||
                scenario.Root.EnumerateDirectories().Single().EnumerateFileSystemInfos().Any())
                throw new Exception("Failed first read was repeated or published data");
            using var unlocked = File.Open(scenario.LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var reservation = File.Open(pending, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (reservation.Length != 0) throw new Exception("A failed read filled its reservation");
        }
        finally
        {
            finishSample.Set();
            caller.Cancel();
            release.Set();
            try { await read; } catch { /* The original fault or failed assertion is reported above. */ }
        }
    }

    private static async Task RejectSecondRead(bool x86, int mode)
    {
        using var s = new BaselineOperationTests.Scenario(x86, "unix-op-packet-" + Guid.NewGuid().ToString("N") + "-");
        using var map = s.CreatePacketTrace();
        using var trace = map.CreateViewAccessor(0, 40);
        trace.Write(0, mode);
        try
        {
            await s.Operation.RunAsync(TimeSpan.FromMinutes(3), default);
            throw new Exception($"Accepted second snapshot after packet fault {mode}");
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            if (mode == 1) BaselineOperationTests.VerifyReason(ex, GingerReadFailure.AccessibilityRpc);
            else if (ex is not InvalidOperationException || ex.Data.Count != 0 ||
                ex.Message != "Считыватель Ginger не подтвердил снимок.")
                throw new Exception("Incorrect refusal for spare slot or changed selection");
            string error = ex.ToString();
            if (ex.InnerException != null || error.Contains("synthetic-secret") ||
                error.Contains(s.Root.FullName) || error.Contains("Тест 🌸"))
                throw new Exception("Packet failure disclosed private details");
        }
        await s.RefuseReplay();
        s.VerifyPacketTrace(trace, x86, mode);
        string pending = Path.Combine(s.Root.FullName, "bounds.pending");
        if (s.Bindings != 1 || s.Calls != 4 || s.Revocation.IsCancellationRequested ||
            s.Platform.Processes != 34 || s.Platform.Windows != 34 ||
            s.Root.EnumerateFiles().Single().FullName != pending ||
            s.Root.EnumerateDirectories().Single().EnumerateFileSystemInfos().Any())
            throw new Exception("Rejected second read advanced or published data");
        s.Unlocked();
        using var reservation = File.Open(pending, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (reservation.Length != 0) throw new Exception("Rejected second read filled its reservation");
    }

    // The child exits successfully *before* the original process sample returns.
    // The handoff must remain pending without another view or a released lease.
    private static async Task LateSample(bool x86, Fault fault)
    {
        using var s = new BaselineOperationTests.Scenario(x86, "unix-op-packet-late-");
        using var map = s.CreatePacketTrace();
        using var trace = map.CreateViewAccessor(0, 40);
        trace.Write(0, 0);
        string key = @"Local\" + s.Root.Name + "-trace";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-ready", out bool ownReady);
        using var start = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-start", out bool ownStart);
        if (!ownReady || !ownStart) throw new Exception("Test gate already in use");
        using var finish = new ManualResetEventSlim();
        using var caller = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string pending = Path.Combine(s.Root.FullName, "bounds.pending");
        var limit = TimeSpan.FromSeconds(60);
        var read = s.Operation.RunAsync(limit, caller.Token);
        try
        {
            if (WaitHandle.WaitAny([ready, ((IAsyncResult)read).AsyncWaitHandle], limit) != 0 ||
                read.IsCompleted || trace.ReadInt32(4) != 1 || trace.ReadInt32(12) != (x86 ? 32 : 64))
                throw new Exception("Missing packet handshake");
            using var child = Process.GetProcessById(trace.ReadInt32(8));
            if (child.Id == Environment.ProcessId || child.SafeHandle.IsInvalid || child.HasExited)
                throw new Exception("Wrong packet worker");

            var original = s.Platform.Process;
            Volatile.Write(ref s.DuringRead, _ =>
            {
                entered.TrySetResult();
                if (!finish.Wait(TimeSpan.FromSeconds(20))) throw new Exception("Late sample was not released");
                return fault switch
                {
                    Fault.AtLimit => original with { VirtualBytes = 1792L * 1024 * 1024 },
                    Fault.NoMetrics => original with { VirtualBytes = 0 },
                    Fault.NewStart => original with { Started = original.Started + 1 },
                    _ => original
                };
            });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            start.Set();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (child.ExitCode != 0) throw new Exception("Expected a complete, successful packet");
            s.VerifyPacketTrace(trace, x86, 0);
            void CheckPending()
            {
                var file = s.Root.EnumerateFiles().Single();
                if (s.Bindings != 1 || s.Calls != 4 || s.Platform.Processes != 34 || s.Platform.Windows != 34 ||
                    file.FullName != pending || file.Length != 0 ||
                    s.Root.EnumerateDirectories().Single().EnumerateFileSystemInfos().Any())
                    throw new Exception("Packet advanced without a valid sample");
            }
            CheckPending();
            BaselineLeaseTests.MustBeExclusive(s.LockPath);
            BaselineLeaseTests.MustBeExclusive(pending);
            if (read.IsCompleted || Volatile.Read(ref s.Sampling) != 1)
                throw new Exception("Packet did not await the active sample");

            if (fault == Fault.Cancel) caller.Cancel();
            finish.Set();
            if (fault == Fault.None)
            {
                var (table, baseline) = await read;
                if (s.Calls != 14 || s.Bindings != 1 || table.GetProperty("rows").GetArrayLength() != 500 ||
                    baseline.GetProperty("row_count").GetInt32() != 500 ||
                    !File.Exists(Path.Combine(s.Root.FullName, "bounds.local.json")) || File.Exists(pending))
                    throw new Exception("Valid delayed sample did not allow the remaining observations");
            }
            else
            {
                try { await read; throw new Exception("Accepted a packet after late refusal"); }
                catch (OperationCanceledException ex) when (fault == Fault.Cancel && ex.CancellationToken == caller.Token) { }
                catch (InvalidDataException ex) when (fault != Fault.Cancel)
                {
                    BaselineOperationTests.VerifyReason(ex, fault switch
                    {
                        Fault.AtLimit => GingerReadFailure.AddressSpace,
                        Fault.NoMetrics => GingerReadFailure.MetricsUnavailable,
                        Fault.NewStart => GingerReadFailure.ProcessChanged,
                        _ => throw new Exception("Unexpected late refusal")
                    });
                }
                CheckPending();
                using var reservation = File.Open(pending, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                if (reservation.Length != 0) throw new Exception("Late refusal wrote a reservation");
            }
            await s.RefuseReplay();
            s.VerifyPacketTrace(trace, x86, 0);
            s.Unlocked();
        }
        finally
        {
            finish.Set();
            start.Set();
            caller.Cancel();
            try { await read; } catch { /* Preserve the original assertion. */ }
        }
    }

    internal static async Task LateSamples()
    {
        foreach (var (x86, fault) in new[] { (true, Fault.None), (true, Fault.AtLimit),
                     (true, Fault.NoMetrics), (false, Fault.NewStart), (false, Fault.Cancel) })
        {
            await LateSample(x86, fault);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit completed packet held until process sample, {fault}");
        }
    }

    internal static async Task Run()
    {
        foreach (bool x86 in new[] { false, true })
        {
            await Interrupt(x86, Fault.Revoke);
            await Interrupt(x86, Fault.Rpc);
            await Interrupt(x86, Fault.NewStart);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit blocked main reader, fresh process checks and reused PID");
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit distinct revocation and numeric RPC causes in the complete operation");
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit main reader at synthetic row 325, grant revoked while blocked and 0x80010100, no retry or publication");
            await RejectSecondRead(x86, 1); // Numeric RPC failure at row 325.
            await RejectSecondRead(x86, 2); // Occupied spare slot despite the reported count.
            await RejectSecondRead(x86, 3); // Complete second read with a different selection.
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit production packet algorithm");
        }
        await LateSamples();
        foreach (var fault in new[] { Fault.AtLimit, Fault.AboveLimit, Fault.NoMetrics, Fault.NewPid,
                     Fault.Missing, Fault.Error, Fault.Stop, Fault.Cancel })
            await Interrupt(true, fault);
        Console.WriteLine("PASS: blocked x86 reader at threshold and adjacent bytes, unavailable metrics, " +
            "new PID, absent and throwing process source, independent STOP and caller cancellation");
    }
}

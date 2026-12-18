using BabyAI.Desktop;
using System.Text.Json;

// Run only after BaselineHostTests has verified the inert navigation fixture.
internal static class BaselineCaptureTests
{
    private static readonly GingerBaselineOwner Owner = new(5, 123, 42, 43, "500", "Тест 🌸", 500);
    private static readonly GingerBaselineObservation Ready = new(Owner, true, true, true, true, false, false);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private sealed class Attempt : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("unix-baseline-test-");
        internal readonly GingerBaselineCapture Capture;
        internal Func<int, GingerBaselineObservation?> Inspect = _ => Ready;
        internal Action<int, CancellationToken>? DuringInspection;
        internal int Calls;
        internal string Bounds => Path.Combine(root.FullName, "bounds.local.json");
        internal string Pending => Path.Combine(root.FullName, "bounds.pending");
        internal string Stop => Path.Combine(root.FullName, "STOP");

        internal Attempt(bool x86 = false, string mode = "500", GingerBaselineObserver? observer = null)
        {
            var expected = Owner with { Document = mode, Total = mode == "stall" ? 1 : 500 };
            Inspect = _ => Ready with { Owner = expected };
            Capture = new(root.FullName, expected, x86, (remaining, token) =>
            {
                if (remaining <= TimeSpan.Zero || remaining > Limit || token.IsCancellationRequested)
                    throw new Exception("Invalid inspection budget");
                int call = Interlocked.Increment(ref Calls);
                DuringInspection?.Invoke(call, token);
                return observer is null ? Inspect(call) : observer.Inspect(remaining, token);
            });
        }

        internal async Task Spent()
        {
            int calls = Calls;
            await Reject<InvalidDataException>(() => Capture.RunAsync(Limit, default));
            if (Calls != calls) throw new Exception("Repeated capture reached inspection");
        }

        internal void Unreserved()
        {
            if (root.EnumerateFileSystemInfos().Any(entry => entry.Name != "STOP"))
                throw new Exception("Rejected capture created a reservation or data");
        }

        public void Dispose() => root.Delete(recursive: true);
    }

    private static async Task Reject<T>(Func<Task> run, bool allowIo = false) where T : Exception
    {
        try { await run(); }
        catch (Exception ex) when (ex is T || (allowIo && ex is IOException)) { return; }
        throw new Exception($"Expected capture failure: {typeof(T).Name}");
    }

    private static async Task InitialChecks()
    {
        // All observed fields are individually valid. A different document,
        // supplier or count must still disagree with the controller's request.
        foreach (var change in new Func<GingerViewSample, GingerViewSample>[] {
            v => v with { Document = "Other" }, v => v with { Supplier = "Other" }, v => v with { Total = 499 }
        })
        {
            var source = new BaselineObserverTests.Source(false) { View = change };
            using var mismatch = new Attempt(observer: source.Create());
            await Reject<InvalidDataException>(() => mismatch.Capture.RunAsync(Limit, default));
            if (source.Steps != "PWAVPWA") throw new Exception("Missed the independent view");
            mismatch.Unreserved();
            await mismatch.Spent();
        }
        foreach (var observation in new GingerBaselineObservation?[]
        {
            null, Ready with { Foreground = false }, Ready with { NewMatchingTabSelected = false },
            Ready with { SessionLockHeld = false }, Ready with { HasReadCapacity = false },
            Ready with { CanMatch = true }, Ready with { CanWrite = true },
            Ready with { Owner = Owner with { ProcessId = 6 } },
            Ready with { Owner = Owner with { Started = 124 } },
            Ready with { Owner = Owner with { MainHandle = 44 } },
            Ready with { Owner = Owner with { TableHandle = 45 } },
            Ready with { Owner = Owner with { Document = "501" } },
            Ready with { Owner = Owner with { Supplier = "Другой" } },
            Ready with { Owner = Owner with { Total = 499 } }
        })
        {
            using var a = new Attempt { Inspect = _ => observation };
            await Reject<InvalidDataException>(() => a.Capture.RunAsync(Limit, default));
            if (a.Calls != 1) throw new Exception("Unexpected initial inspection count");
            await a.Spent();
            a.Unreserved();
        }
        using (var a = new Attempt())
        {
            a.Inspect = _ => throw new IOException("synthetic-secret " + a.Pending);
            try { await a.Capture.RunAsync(Limit, default); throw new Exception("Observer failure ignored"); }
            catch (InvalidDataException ex) when (ex.InnerException is null &&
                !ex.ToString().Contains("synthetic-secret") && !ex.ToString().Contains(a.Pending)) { }
            await a.Spent();
            a.Unreserved();
        }
        using (var a = new Attempt())
        {
            File.WriteAllText(a.Stop, "stop");
            await Reject<InvalidDataException>(() => a.Capture.RunAsync(Limit, default), allowIo: true);
            if (a.Calls != 0 || File.ReadAllText(a.Stop) != "stop") throw new Exception("Ignored initial STOP");
            await a.Spent();
            a.Unreserved();
        }
        using (var a = new Attempt())
        {
            await Reject<OperationCanceledException>(() => a.Capture.RunAsync(Limit, new(true)));
            if (a.Calls != 0) throw new Exception("Cancelled capture inspected the window");
            await a.Spent();
            a.Unreserved();
        }
        using (var a = new Attempt())
        {
            await Reject<TimeoutException>(() => a.Capture.RunAsync(TimeSpan.Zero, default));
            if (a.Calls != 0) throw new Exception("Expired capture inspected the window");
            await a.Spent();
            a.Unreserved();
        }
        using (var a = new Attempt())
        {
            a.Inspect = _ => { Thread.Sleep(2100); return Ready; };
            await Reject<TimeoutException>(() => a.Capture.RunAsync(TimeSpan.FromSeconds(2), default));
            if (a.Calls != 1) throw new Exception("Expired inspection was not exercised exactly once");
            await a.Spent();
            a.Unreserved();
        }
    }

    private static async Task ConcurrentAttempt()
    {
        using var a = new Attempt();
        using var cancel = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bound = TimeSpan.FromSeconds(10);
        a.Inspect = _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(bound + bound)) throw new Exception("Inspection did not yield to caller");
            return Ready;
        };
        // Keep the initiating thread separate. Its outer task must return the
        // pending capture even while inspection is blocked on the worker.
        var dispatch = Task.Factory.StartNew(() => a.Capture.RunAsync(Limit, cancel.Token),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var first = await dispatch.WaitAsync(bound);
            await entered.Task.WaitAsync(bound);
            if (first.IsCompleted) throw new Exception("Returned a result before inspection finished");
            await a.Spent().WaitAsync(bound);
        }
        finally
        {
            cancel.Cancel();
            release.Set();
        }
        await Reject<OperationCanceledException>(() => dispatch.Unwrap());
        if (a.Calls != 1) throw new Exception("Concurrent capture or cancellation repeated inspection");
        await a.Spent();
        a.Unreserved();
    }

    private static async Task InterruptInspection()
    {
        var bound = TimeSpan.FromSeconds(5);
        // Cover both sides of the reservation, the host response, the rename
        // and both readback checks. No external process or UI supplies STOP.
        for (int step = 1; step <= 7; step++)
        {
            using var a = new Attempt();
            bool revoked = false;
            a.DuringInspection = (call, token) =>
            {
                if (call != step) return;
                File.WriteAllText(a.Stop, "stop");
                if (!token.WaitHandle.WaitOne(bound)) return;
                revoked = true;
                // A late success must still be rejected if the marker has
                // disappeared by the time the final callback returns.
                if (step == 7) File.Move(a.Stop, a.Stop + ".observed");
            };
            await Reject<InvalidDataException>(() => a.Capture.RunAsync(Limit, default));
            if (!revoked || a.Calls != step || File.Exists(a.Pending) != (step is >= 2 and <= 4) ||
                File.Exists(a.Bounds) != (step >= 5) ||
                File.ReadAllText(step == 7 ? a.Stop + ".observed" : a.Stop) != "stop")
                throw new Exception($"STOP did not interrupt inspection {step} at the expected boundary");
            if (step == 1) a.Unreserved();
            await a.Spent();
        }

        foreach (bool expire in new[] { false, true })
        {
            using var a = new Attempt();
            using var caller = new CancellationTokenSource();
            bool interrupted = false;
            a.DuringInspection = (_, token) =>
            {
                if (!expire) caller.Cancel();
                interrupted = token.WaitHandle.WaitOne(bound);
            };
            try
            {
                await a.Capture.RunAsync(expire ? TimeSpan.FromSeconds(1) : Limit, caller.Token);
                throw new Exception("Interrupted inspection returned a result");
            }
            catch (OperationCanceledException ex) when (!expire && ex.CancellationToken == caller.Token) { }
            catch (TimeoutException) when (expire) { }
            if (!interrupted || a.Calls != 1 || caller.IsCancellationRequested == expire)
                throw new Exception("Observer did not receive caller cancellation or its deadline");
            a.Unreserved();
            await a.Spent();
        }
        Console.WriteLine("PASS: STOP during all 7 observations, latched readback failure, caller token and deadline");
    }

    private static async Task LateChecks()
    {
        foreach (string fault in new[] { "stop", "focus", "collision", "readback" })
        {
            using var a = new Attempt(fault is "focus" or "readback");
            int publishedChecks = 0;
            bool triggered = false;
            a.Inspect = call =>
            {
                if (File.Exists(a.Bounds)) publishedChecks++;
                if (call == 3 && fault is "stop" or "focus")
                {
                    if (!File.Exists(a.Pending) || File.Exists(a.Bounds))
                        throw new Exception("Missing reservation after host response");
                    triggered = true;
                    if (fault == "focus") return Ready with { Foreground = false, NewMatchingTabSelected = false };
                    File.WriteAllText(a.Stop, "stop");
                }
                if (call == 4 && fault == "collision")
                {
                    using var marker = new FileStream(a.Bounds, FileMode.CreateNew, FileAccess.Write);
                    marker.Write("existing"u8);
                    triggered = true;
                }
                // One check after rename, then two during verified readback.
                if (fault == "readback" && publishedChecks == 3)
                {
                    triggered = true;
                    return Ready with { Owner = Owner with { MainHandle = 44 } };
                }
                return Ready;
            };
            await Reject<InvalidDataException>(() => a.Capture.RunAsync(Limit, default),
                allowIo: fault is "stop" or "collision");
            if (!triggered) throw new Exception($"Missed late guard: {fault}");
            await a.Spent();
            if (fault == "readback")
            {
                if (!File.Exists(a.Bounds) || File.Exists(a.Pending) || publishedChecks != 3)
                    throw new Exception("Readback failure lost the marker or triggered another inspection");
                continue;
            }
            if (!File.Exists(a.Pending) || (fault == "collision" ? File.ReadAllText(a.Bounds) != "existing"
                    : File.Exists(a.Bounds)) || (fault == "stop" && File.ReadAllText(a.Stop) != "stop"))
                throw new Exception($"Unexpected publication after {fault}");
        }
    }

    private static async Task HostRoundTrip(bool x86)
    {
        var source = new BaselineObserverTests.Source(x86);
        var readings = new BaselineViewTests.Source(source.Binding);
        var view = new GingerBaselineView(source.Binding, readings);
        using (var access = new BaselineLeaseTests.Fixture(x86))
        using (var a = new Attempt(x86, observer: new GingerBaselineObserver(source.Binding, source,
            new GingerBaselineProofs(access.Lease, view.ReadView))))
        {
            var (before, baseline) = await a.Capture.RunAsync(Limit, default);
            var actual = before.GetProperty("rows");
            if (actual.GetArrayLength() != 500 || !File.Exists(a.Bounds) || File.Exists(a.Pending) ||
                !JsonElement.DeepEquals(actual[250].GetProperty("Observation"), baseline.GetProperty("source")) ||
                actual.EnumerateArray().Where((row, i) =>
                    row.GetProperty("Observation").GetProperty("Title").GetString() != $"Тест 🌸-{i + 1}" ||
                    row.GetProperty("Selected").GetBoolean() != (i == 250)).Any())
                throw new Exception("Async host changed the snapshot or selection");
            if (a.Calls != 7 || access.Calls != 14 || readings.TabReads != 14 ||
                readings.Steps != string.Concat(Enumerable.Repeat("DTGTD", 7)) ||
                source.Steps != string.Concat(Enumerable.Repeat("PWPW", 7)))
                throw new Exception("Missed an independent inspection or readback");
            await a.Spent();
        }
        foreach (var mode in new[] { "changed", "switched", "stall" })
        {
            using var a = new Attempt(x86, mode);
            if (mode == "stall")
                await Reject<TimeoutException>(() => a.Capture.RunAsync(TimeSpan.FromSeconds(3), default));
            else
                await Reject<InvalidOperationException>(() => a.Capture.RunAsync(Limit, default));
            if (a.Calls != 2 || !File.Exists(a.Pending) || File.Exists(a.Bounds))
                throw new Exception("Unexpected publication or retry after " + mode);
            await a.Spent();
        }
        Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit async capture, two synthetic 500-row reads, selected row 251, changed row, changed selection and stalled child");
    }

    private static async Task StopStalledChild(bool stopFile)
    {
        using var access = new BaselineLeaseTests.Fixture(stopFile);
        var source = new BaselineObserverTests.Source(stopFile) {
            View = view => view with { Document = "stall", Total = 1 }
        };
        using var a = new Attempt(x86: stopFile, mode: "stall", observer: access.Observe(source));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(access.Revocation.Token);
        var bound = TimeSpan.FromSeconds(15);
        var running = a.Capture.RunAsync(Limit, cancel.Token);
        try
        {
            using var waiting = new CancellationTokenSource(bound);
            while (Volatile.Read(ref a.Calls) < 2 && !running.IsCompleted)
                await Task.Delay(25, waiting.Token);
            await Task.Delay(500, waiting.Token);
            if (running.IsCompleted || !File.Exists(a.Pending))
                throw new Exception("Missing in-flight synthetic read");
            BaselineLeaseTests.MustBeExclusive(access.PathName);
            try
            {
                using var second = File.Open(a.Pending, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                throw new Exception("Reservation was released during the read");
            }
            catch (IOException) { }
            if (stopFile)
            {
                File.WriteAllText(a.Stop, "stop");
                await Reject<InvalidDataException>(() => running.WaitAsync(bound));
            }
            else
            {
                access.Revocation.Cancel();
                await Reject<OperationCanceledException>(() => running.WaitAsync(bound));
            }
            if (a.Calls != 2 || access.Calls != 4 || File.Exists(a.Bounds))
                throw new Exception("Read resumed after stop");
            BaselineLeaseTests.MustBeExclusive(access.PathName);
            using var released = File.Open(a.Pending, FileMode.Open, FileAccess.Read, FileShare.None);
            await a.Spent();
            access.Lease.Dispose();
            using var nextOwner = File.Open(access.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            cancel.Cancel();
            try { await running; } catch { }
        }
    }

    internal static async Task Run()
    {
        await InitialChecks();
        await InterruptInspection();
        await ConcurrentAttempt();
        await StopStalledChild(true);
        await StopStalledChild(false);
        await HostRoundTrip(false);
        await HostRoundTrip(true);
        await LateChecks();
        Console.WriteLine("PASS: async capture identity, focus, tab, STOP, deadline, cancellation, concurrency, publication and readback guards");
    }
}

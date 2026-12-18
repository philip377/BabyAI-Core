using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineStopWorkerTests
{
    private const string Order = "DTGTD";

    // Each run blocks one child during the first observation, before the
    // capture has a session directory, reservation or snapshot to protect.
    private static async Task<long> Interrupt(bool x86, int step, DirectoryInfo root)
    {
        using var grant = new BaselineLeaseTests.Fixture(x86, DateTime.UtcNow.Ticks);
        var target = grant.Target;
        var platform = new BaselineIsolatedGridTests.Platform(target);
        var source = new BaselineIsolatedGridTests.TestView(target, platform);
        var view = new GingerBaselineView(target, source);
        var observer = new GingerBaselineObserver(target, platform, new GingerBaselineProofs(grant.Lease, view.ReadView));
        var owner = new GingerBaselineOwner(target.ProcessId, target.Started, target.Main, target.Table, "500", "Тест 🌸", 500);
        int observations = 0;
        CancellationToken observed = default;
        var capture = new GingerBaselineCapture(root.FullName, owner, x86, (remaining, token) =>
        {
            observations++;
            observed = token;
            return observer.Inspect(remaining, token);
        });

        string key = @"Local\unix-test-stop-" + target.Started.ToString(CultureInfo.InvariantCulture);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-ready", out bool created);
        if (!created) throw new Exception("Test worker signal already in use");
        using var map = MemoryMappedFile.CreateNew(key + "-state", 12);
        using var state = map.CreateViewAccessor(0, 12);
        state.Write(0, step);
        using var caller = new CancellationTokenSource();
        var limit = TimeSpan.FromSeconds(60);
        var read = capture.RunAsync(limit, caller.Token);
        try
        {
            if (WaitHandle.WaitAny([ready, ((IAsyncResult)read).AsyncWaitHandle], limit) != 0 ||
                state.ReadInt32(4) != step || read.IsCompleted)
                throw new Exception($"Missing blocked worker at step {step}");
            using var child = Process.GetProcessById(state.ReadInt32(8));
            if (child.Id == Environment.ProcessId || child.SafeHandle.IsInvalid || child.HasExited)
                throw new Exception($"No live synthetic child at step {step}");
            BaselineLeaseTests.MustBeExclusive(grant.PathName);
            string stop = Path.Combine(root.FullName, "STOP");
            var elapsed = Stopwatch.StartNew();
            File.WriteAllText(stop, "stop");
            try
            {
                await read.WaitAsync(TimeSpan.FromSeconds(5));
                throw new Exception($"STOP accepted a blocked observation at step {step}");
            }
            catch (InvalidDataException) { }
            elapsed.Stop();
            if (!child.HasExited || !observed.IsCancellationRequested || caller.IsCancellationRequested ||
                grant.Revocation.IsCancellationRequested || observations != 1 || grant.Calls != 1 ||
                source.Steps != Order[..step] || state.ReadInt32(4) != step)
                throw new Exception($"STOP missed cancellation, cleanup or the worker sequence at step {step}");
            if (File.ReadAllText(stop) != "stop" || root.EnumerateFileSystemInfos().Any(f => f.Name != "STOP"))
                throw new Exception($"Stopped observation modified the session at step {step}");
            BaselineLeaseTests.MustBeExclusive(grant.PathName);
            grant.Refused();
            grant.Lease.Dispose();
            using var next = File.Open(grant.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return elapsed.ElapsedMilliseconds;
        }
        finally
        {
            caller.Cancel();
            try { await read; } catch { /* The original failure is reported above. */ }
        }
    }

    internal static async Task Run()
    {
        foreach (bool x86 in new[] { false, true })
        {
            var times = new List<long>();
            for (int step = 1; step <= Order.Length; step++)
            {
                var root = Directory.CreateTempSubdirectory("unix-stop-test-");
                try { times.Add(await Interrupt(x86, step, root)); }
                finally { root.Delete(recursive: true); }
            }
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit STOP during {Order}, all 5 blocked synthetic workers exited under lease, no publication, elapsed ms [{string.Join(", ", times)}]");
        }
    }
}

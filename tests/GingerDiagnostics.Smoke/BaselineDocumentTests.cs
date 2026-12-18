using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineDocumentTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    // No OS-backed platform. Only the test worker's own PID is inspected below.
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

    private static GingerProbe Probe(GingerObservedTarget target, CancellationToken revoke, CancellationToken token = default,
        TimeSpan? limit = null)
    {
        var budget = new GingerProbeBudget(limit ?? Limit, token);
        if (!budget.Bind(new GingerReadLifetime(revoke, DateTimeOffset.UtcNow.Add(Limit + Limit), target)))
            throw new Exception("Test lease was not bound");
        budget.OpenView();
        return new(budget);
    }

    private static void Reject(GingerBaselineDocument source, GingerProbe probe, string scenario)
    {
        if (source.ReadDocument(probe) is not null)
            throw new Exception("Unexpected document evidence: " + scenario);
    }

    private static void Guards(GingerObservedTarget target)
    {
        using var lease = new CancellationTokenSource();
        GingerBaselineDocument Source() => new(target, new Platform(target));
        Reject(Source(), new GingerProbe(new(Limit, default)), "unbound");
        var revoked = Probe(target, lease.Token);
        lease.Cancel();
        Reject(Source(), revoked, "revoked");

        using var active = new CancellationTokenSource();
        foreach (var bad in new[] {
            target with { ProcessId = 0 }, target with { Started = 0 }, target with { Started = long.MaxValue },
            target with { Main = 0 }, target with { Table = 0 }, target with { Main = target.Table }
        })
            Reject(new(bad, new Platform(bad)), Probe(bad, active.Token), "target");

        var outside = new Platform(target);
        var other = Probe(target with { Table = 77 }, active.Token);
        Reject(new(target, outside), other, "lease for another grid");
        var closed = Probe(target, active.Token);
        closed.Budget.CloseView();
        Reject(new(target, outside), closed, "lease outside the view");
        if (outside.Processes != 0) throw new Exception("Target inspected without an active view grant");
        var wrong = new Platform(target);
        wrong.Process = wrong.Process with { Started = target.Started + 1 };
        Reject(new(target, wrong), Probe(target, active.Token), "different process");
        var window = new Platform(target);
        window.Window = window.Window with { Foreground = 0 };
        Reject(new(target, window), Probe(target, active.Token), "foreground");
        if (target.Is32Bit)
        {
            var full = new Platform(target);
            full.Process = full.Process with { VirtualBytes = 1792L * 1024 * 1024 };
            Reject(new(target, full), Probe(target, active.Token), "x86 capacity");
        }
        using var stop = new CancellationTokenSource();
        var cancelled = Probe(target, active.Token, stop.Token);
        stop.Cancel();
        try { Source().ReadDocument(cancelled); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException ex) when (ex.CancellationToken == stop.Token) { }
        var expired = Probe(target, active.Token, limit: TimeSpan.FromMilliseconds(80));
        Thread.Sleep(100);
        try { Source().ReadDocument(expired); throw new Exception("Ignored expiry"); }
        catch (TimeoutException) { }
    }

    private static void Fields(GingerObservedTarget target)
    {
        var platform = new Platform(target);
        var source = new GingerBaselineDocument(target, platform);
        using var lease = new CancellationTokenSource();
        var first = Probe(target, lease.Token);
        // A second observation must require a distinct challenge even with the same budget.
        foreach (var challenge in new[] { first, new GingerProbe(first.Budget) })
        {
            int beforeP = platform.Processes, beforeW = platform.Windows;
            var reply = source.ReadDocument(challenge);
            if (reply is not { Complete: true, WindowCount: 8 } || reply.Probe != challenge ||
                reply.Target != target || reply.Fields.Length != 2 ||
                platform.Processes < beforeP + 2 || platform.Windows < beforeW + 2)
                throw new Exception("Unverified synthetic document response");
            foreach (var (handle, label, value) in new[] { (51, "Номер", "500"), (52, "Поставщик", "Тест 🌸") })
            {
                var site = new GingerControlSite(handle, target.Main, target.ProcessId, true, true);
                var field = reply.Fields.Single(f => f.Before == site);
                if (field.After != site || field.Role != 42 || field.Value != value ||
                    !field.Label.Equals(label, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Changed document field");
            }
        }
        int measured = platform.Processes;
        Reject(source, first, "repeated challenge");
        Reject(source, new GingerProbe(first.Budget), "third field probe");
        if (measured != platform.Processes) throw new Exception("Excessive field observations");
        foreach (int table in new[] { 44, 45, 46, 47 })
        {
            var scenario = target with { Table = table };
            Reject(new(scenario, new Platform(scenario)), Probe(scenario, lease.Token), "owner/label/incomplete/secret");
        }
    }

    private static async Task RejectInput(GingerObservedTarget target, string fault)
    {
        using var package = GingerBaselineHost.OpenDocumentPackage();
        using var lease = new CancellationTokenSource();
        var request = GingerDocumentRequest.Create(Probe(target, lease.Token), target, Limit);
        using var buffer = new MemoryStream();
        request.Claim(Limit);
        await request.SendAsync(new StreamWriter(buffer, new UTF8Encoding(false, true)), default);
        byte[] frame = buffer.ToArray();
        switch (fault)
        {
            case "stale-parent": frame[65] ^= 1; break;
            case "architecture": frame[52] ^= 1; break;
            case "empty-nonce": Array.Clear(frame, 8, 16); break;
            case "checksum": frame[^1] ^= 1; break;
            case "truncated": frame = frame[..^1]; break;
            case "trailing": frame = [.. frame, 0]; break;
        }
        if (fault is "stale-parent" or "architecture" or "empty-nonce")
            SHA256.HashData(frame.AsSpan(0, 73)).CopyTo(frame, 73);
        var info = GingerBaselineHost.DocumentStartInfo(target.Is32Bit);
        if (info.ArgumentList.Count != 7 || !info.ArgumentList[^1].EndsWith("ginger-document-host.ps1",
                StringComparison.Ordinal) || info.UseShellExecute || !info.CreateNoWindow)
            throw new Exception("Document launch is not fixed and private");
        using var child = Process.Start(info) ?? throw new Exception("Worker did not start");
        using var limit = new CancellationTokenSource(Limit);
        try
        {
            var output = child.StandardOutput.ReadToEndAsync(limit.Token);
            var error = child.StandardError.ReadToEndAsync(limit.Token);
            await child.StandardInput.BaseStream.WriteAsync(frame, limit.Token);
            child.StandardInput.Close();
            await child.WaitForExitAsync(limit.Token);
            if (child.ExitCode != 1 || (await output).Length != 0 || await error != "Ginger document read failed")
                throw new Exception("Unexpected child response to " + fault);
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
        }
    }

    private static async Task RevokeBlocked(GingerObservedTarget target, string mode)
    {
        // The child's own signal establishes that the potentially blocking call
        // really started. Hold its process handle across revocation to rule out PID reuse.
        var blocked = target with { Table = 48, Started = DateTime.UtcNow.Ticks };
        string key = @"Local\unix-test-document-" + blocked.Started.ToString(CultureInfo.InvariantCulture);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-ready", out bool created);
        if (!created) throw new Exception("Test signal already in use");
        using var map = MemoryMappedFile.CreateNew(key + "-pid", 4);
        using var view = map.CreateViewAccessor(0, 4);
        using var lease = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var lifetime = new GingerReadLifetime(lease.Token, DateTimeOffset.UtcNow.Add(Limit + Limit), blocked);
        var source = new GingerBaselineDocument(blocked, new Platform(blocked));
        var read = Task.Factory.StartNew(() =>
        {
            var budget = new GingerProbeBudget(Limit, caller.Token);
            if (!budget.Bind(lifetime)) throw new Exception("Test lease unavailable");
            budget.OpenView();
            try { return source.ReadDocument(new(budget)); }
            finally { budget.CloseView(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            if (WaitHandle.WaitAny([ready, ((IAsyncResult)read).AsyncWaitHandle], Limit) != 0)
                throw new Exception("Test worker never signalled readiness");
            using var child = Process.GetProcessById(view.ReadInt32(0));
            if (child.Id == Environment.ProcessId || child.HasExited || child.SafeHandle.IsInvalid)
                throw new Exception("Expected a live isolated test child");
            if (mode == "retire") lifetime.Retire();
            else if (mode == "cancel") caller.Cancel();
            else lease.Cancel();
            try
            {
                if (await read.WaitAsync(TimeSpan.FromSeconds(5)) is not null || mode == "cancel")
                    throw new Exception("Aborted document accepted or caller cancellation lost");
            }
            catch (OperationCanceledException ex) when (mode == "cancel" && ex.CancellationToken == caller.Token) { }
            if (!child.HasExited) throw new Exception("Aborted document left a worker running");
        }
        finally { lease.Cancel(); }
    }

    internal static async Task Run()
    {
        using (GingerBaselineHost.OpenDocumentPackage())
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Ginger", "ginger-document-source.cs");
            string provider = File.ReadAllText(path);
            string platform = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Ginger", "ginger-evidence-windows.cs"));
            if (!platform.Contains("synthetic-platform-only") || platform.Contains("DllImport"))
                throw new Exception("Only a synthetic platform is allowed");
            if (!provider.Contains("synthetic-document-secret") || provider.Contains("DllImport") ||
                provider.Contains("Accessibility")) throw new Exception("Only a synthetic document source is allowed");
        }
        foreach (bool x86 in new[] { false, true })
        {
            var target = new GingerObservedTarget(5, 123, 42, 43, x86);
            Guards(target);
            Fields(target);
            foreach (string fault in new[] { "stale-parent", "architecture", "empty-nonce", "checksum", "truncated", "trailing" })
                await RejectInput(target, fault);
            foreach (string mode in new[] { "revoke", "retire", "cancel" })
                await RevokeBlocked(target, mode);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit synthetic document, exact fields, six malformed requests, revocation, retirement and cancellation of blocked child");
        }
    }
}

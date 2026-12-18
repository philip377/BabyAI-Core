using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using BabyAI.Desktop;

[SupportedOSPlatform("windows")]
internal static class BaselineOperationFaultTests
{
    private static async Task Interrupt(bool x86, bool revoke)
    {
        using var scenario = new BaselineOperationTests.Scenario(x86, "unix-op-fault-" + Guid.NewGuid().ToString("N") + "-");
        string key = @"Local\" + scenario.Root.Name;
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-ready", out bool ownReady);
        using var release = new EventWaitHandle(false, EventResetMode.ManualReset, key + "-release", out bool ownRelease);
        if (!ownReady || !ownRelease) throw new Exception("Test worker signal already in use");
        using var map = MemoryMappedFile.CreateNew(key + "-state", 24);
        using var state = map.CreateViewAccessor(0, 24);
        // Mode, first-read checkpoint count, PID, position, bitness, HRESULT.
        state.Write(0, revoke ? 0 : 1);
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
            if (revoke) scenario.Revocation.Cancel();
            else release.Set();
            try
            {
                await read.WaitAsync(TimeSpan.FromSeconds(5));
                throw new Exception("A partial first read yielded a result");
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                BaselineOperationTests.VerifyReason(ex, revoke
                    ? GingerReadFailure.PermissionRevoked : GingerReadFailure.AccessibilityRpc);
                if (ex.InnerException != null || ex.ToString().Contains("synthetic-secret") ||
                    ex.ToString().Contains(scenario.Root.FullName))
                    throw new Exception("Main worker failure exposed private data");
            }
            if (!child.HasExited || caller.IsCancellationRequested || scenario.Revocation.IsCancellationRequested != revoke ||
                state.ReadInt32(20) != (revoke ? 0 : unchecked((int)0x80010100)))
                throw new Exception("Unexpected host failure, cancellation or lifetime");
            await scenario.RefuseReplay();
            if (state.ReadInt32(4) != 1 || scenario.Calls != 4 ||
                (scenario.Platform.Processes, scenario.Platform.Windows) != samples ||
                scenario.Root.EnumerateFiles().Single().FullName != pending ||
                scenario.Root.EnumerateDirectories().Single().EnumerateFileSystemInfos().Any())
                throw new Exception("Failed first read was repeated or published data");
            using var unlocked = File.Open(scenario.LockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var reservation = File.Open(pending, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (reservation.Length != 0) throw new Exception("A failed read filled its reservation");
        }
        finally
        {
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

    internal static async Task Run()
    {
        foreach (bool x86 in new[] { false, true })
        {
            await Interrupt(x86, revoke: true);
            await Interrupt(x86, revoke: false);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit distinct revocation and numeric RPC causes in the complete operation");
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit main reader at synthetic row 325, grant revoked while blocked and 0x80010100, no retry or publication");
            await RejectSecondRead(x86, 1); // Numeric RPC failure at row 325.
            await RejectSecondRead(x86, 2); // Occupied spare slot despite the reported count.
            await RejectSecondRead(x86, 3); // Complete second read with a different selection.
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit production packet algorithm");
        }
    }
}

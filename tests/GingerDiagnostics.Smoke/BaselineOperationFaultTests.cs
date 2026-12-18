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

    internal static async Task Run()
    {
        foreach (bool x86 in new[] { false, true })
        {
            await Interrupt(x86, revoke: true);
            await Interrupt(x86, revoke: false);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit distinct revocation and numeric RPC causes in the complete operation");
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit main reader at synthetic row 325, grant revoked while blocked and 0x80010100, no retry or publication");
        }
    }
}

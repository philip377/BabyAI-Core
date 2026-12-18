using System.Diagnostics;
using System.Text;
using BabyAI.Desktop;

internal static class BaselineHostTests
{
    private const string Label = "Тест 🌸";
    private static readonly byte[] Expected = Encoding.UTF8.GetBytes("{\"ok\":\"" + Label + "\"}");
    private static readonly byte[] Failure = "Ginger baseline read failed"u8.ToArray();
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Ginger");

    private static GingerBaselineRequest New(string mode) => new(Guid.NewGuid(), @"X:\fixture",
        new GingerBaselineOwner(5, 123, 42, 43, mode, Label, 1), DateTime.UtcNow.Add(Limit).Ticks);

    private static void Spent(GingerBaselineRequest request)
    {
        try { request.Claim(Limit); }
        catch (InvalidDataException) { return; }
        throw new Exception("Repeated host request accepted");
    }

    private static async Task Reject<T>(GingerBaselineRequest request, bool x86,
        TimeSpan? timeout = null, CancellationToken token = default) where T : Exception
    {
        try { await GingerBaselineHost.RunAsync(request, x86, timeout ?? Limit, token); }
        catch (T ex) when (!ex.ToString().Contains(Label) && !ex.ToString().Contains("synthetic-secret"))
        {
            if ((ex is GingerBaselineRequest.RpcRefusal) != (typeof(T) == typeof(GingerBaselineRequest.RpcRefusal)))
                throw new Exception("Unconfirmed numeric rejection");
            Spent(request);
            return;
        }
        throw new Exception("Unexpected host success");
    }

    // Check both streams as bytes, independently of any StreamReader or JSON parser.
    private static async Task ReadPipes(bool x86, string mode)
    {
        using var package = GingerBaselineHost.OpenVerifiedPackage();
        var info = GingerBaselineHost.StartInfo(x86);
        if (info.UseShellExecute || !info.CreateNoWindow ||
            info.ArgumentList[^1] != Path.Combine(Folder, "ginger-baseline-host.ps1") ||
            !info.ArgumentList.Contains("-NoProfile") || !info.ArgumentList.Contains("-NonInteractive") ||
            !info.FileName.EndsWith((x86 ? @"\SysWOW64" : @"\System32") + @"\WindowsPowerShell\v1.0\powershell.exe",
                StringComparison.OrdinalIgnoreCase)) throw new Exception("Unexpected host launch");
        if (mode == "args") info.ArgumentList.Add("synthetic-secret");
        using var stop = new CancellationTokenSource(Limit);
        using var child = Process.Start(info) ?? throw new Exception("Host did not start");
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        try
        {
            var output = child.StandardOutput.BaseStream.CopyToAsync(stdout, stop.Token);
            var errors = child.StandardError.BaseStream.CopyToAsync(stderr, stop.Token);
            if (mode is "args" or "empty") child.StandardInput.Close();
            else
            {
                var request = New(mode);
                request.Claim(Limit);
                await request.SendAsync(child.StandardInput, stop.Token).WaitAsync(stop.Token);
                Spent(request);
            }
            await Task.WhenAll(output, errors, child.WaitForExitAsync(stop.Token)).WaitAsync(stop.Token);
            bool success = mode == "ok";
            bool rpc = mode is "rpc" or "rpc-status";
            if (child.ExitCode != (success ? 0 : rpc ? GingerBaselineRequest.RpcExit : 1) ||
                !stdout.ToArray().SequenceEqual(success ? Expected : Array.Empty<byte>()) ||
                !stderr.ToArray().SequenceEqual(success || rpc ? Array.Empty<byte>() : Failure))
                throw new Exception($"Host framing failed for {mode}, x86={x86}, exit={child.ExitCode}, " +
                    $"stdout={stdout.Length}, stderr={stderr.Length}");
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
        }
    }

    private static async Task PackageChecks()
    {
        string script = Path.Combine(Folder, "ginger-navigation.ps1");
        // Fail closed before any child can start, even with a misconfigured project.
        string source = File.ReadAllText(script);
        if (!source.StartsWith("# The host must load only", StringComparison.Ordinal) ||
            !source.Contains("throw 'fixture trap'") || source.Contains("DllImport"))
            throw new Exception("Missing inert navigation fixture");
        string[] shared = ["ginger-evidence-windows.cs", "ginger-evidence-channel.cs"];
        BaselineReaderPackageTests.Run();
        foreach (var reader in new[] { "baseline", "document", "grid", "tabs" })
        {
            using var package = reader switch
            {
                "grid" => GingerBaselineHost.OpenGridPackage(),
                "tabs" => GingerBaselineHost.OpenTabsPackage(),
                "document" => GingerBaselineHost.OpenDocumentPackage(),
                _ => GingerBaselineHost.OpenVerifiedPackage()
            };
            string[] files = reader switch
            {
                "baseline" => ["ginger-baseline-host.ps1", "ginger-navigation.ps1", "ginger-baseline-input.ps1",
                    "ginger-baseline-window.ps1", "ginger-baseline-reader.ps1", "ginger-tab-imaging.ps1", "ginger-tab-ocr.ps1"],
                "document" => ["ginger-document-host.cs", "ginger-document-source.cs", .. shared,
                    .. BaselineReaderPackageTests.Document.Images],
                "grid" => ["ginger-grid-host.cs", "ginger-grid-source.cs", .. shared,
                    .. BaselineReaderPackageTests.Grid.Images],
                "tabs" => ["ginger-tabs-host.cs", "ginger-tabs-source.cs", .. shared,
                    "ginger-tab-imaging.ps1", "ginger-tab-ocr.ps1", .. BaselineReaderPackageTests.Tabs.Images],
                _ => throw new Exception("Unknown synthetic reader")
            };
            foreach (var name in files)
            {
                string path = Path.Combine(Folder, name);
                try { using var file = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read); }
                catch (IOException ex) when ((uint)ex.HResult == 0x80070020u) { continue; }
                throw new Exception("Verified file could be changed during use");
            }
        }

        // Exercise an absent file and a same-length corruption only on the built
        // test copy. Do not edit the source or a possible hard link to it.
        string saved = script + "." + Guid.NewGuid().ToString("N");
        File.Move(script, saved);
        try
        {
            await Reject<InvalidDataException>(New("ok"), false);
            var changed = File.ReadAllBytes(saved);
            changed[0] ^= 1;
            using (var altered = new FileStream(script, FileMode.CreateNew, FileAccess.Write)) altered.Write(changed);
            await Reject<InvalidDataException>(New("ok"), true);
        }
        finally
        {
            File.Move(saved, script, overwrite: true);
        }
    }

    internal static async Task Run()
    {
        await PackageChecks();
        var shortBudget = New("ok");
        try
        {
            await GingerDiagnostics.RunBaselineAsync(GingerBaselineHost.StartInfo(false),
                TimeSpan.FromMilliseconds(10), default, shortBudget, verifyPackage: () =>
                {
                    Thread.Sleep(40);
                    return GingerBaselineHost.OpenVerifiedPackage();
                });
            throw new Exception("Verification time was not charged to the deadline");
        }
        catch (TimeoutException) { Spent(shortBudget); }
        foreach (bool x86 in new[] { false, true })
        {
            foreach (var mode in new[] { "ok", "args", "empty", "noise", "warning", "failed", "dispose", "unicode",
                "rpc", "rpc-status", "rpc-text" })
                await ReadPipes(x86, mode);
            var request = New("ok");
            var result = await GingerBaselineHost.RunAsync(request, x86, Limit, default);
            if (!result.SequenceEqual(Expected)) throw new Exception("Host changed the packet");
            await Reject<InvalidDataException>(request, x86);
            await Reject<OperationCanceledException>(New("ok"), x86, token: new(true));
            await Reject<InvalidOperationException>(New("failed"), x86);
            await Reject<GingerBaselineRequest.RpcRefusal>(New("rpc-status"), x86);
            await Reject<InvalidOperationException>(New("rpc-stdout"), x86);
            await Reject<InvalidOperationException>(New("rpc-stderr"), x86);
            Console.WriteLine($"PASS: {(x86 ? 32 : 64)}-bit numeric HRESULT and native status, text and contaminated pipes rejected");
            await Reject<TimeoutException>(New("stall"), x86, TimeSpan.FromSeconds(3));
            Console.WriteLine($"PASS: isolated {(x86 ? 32 : 64)}-bit host, verified scripts, synthetic declarations, exact pipes, disposal, cancellation and timeout");
        }
    }
}

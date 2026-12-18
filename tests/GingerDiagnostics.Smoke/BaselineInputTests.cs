using System.Diagnostics;
using System.Text;
using BabyAI.Desktop;

internal static class BaselineInputTests
{
    private static readonly Guid Id = new("112233445566778899aabbccddeeff00");
    private const string Secret = "synthetic-hidden-Я🌸";
    // Deliberately larger than a typical 4 KiB anonymous pipe. No path is opened.
    private static readonly string Root = @"X:\" + string.Concat(Enumerable.Repeat(new string('一', 204) + "\\", 4))
        + new string('一', 201);
    private static readonly GingerBaselineOwner Owner = new(5, 123, 42, 43,
        Secret.PadRight(512, '一'), new string('一', 512), 1);

    internal static ProcessStartInfo Child(string system, string scenario)
    {
        var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../ginger-baseline-input-child.ps1"));
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                system, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                     "-File", fixture, "-Scenario", scenario, "-ExpectedBits", system == "SysWOW64" ? "32" : "64" })
            start.ArgumentList.Add(arg);
        return start;
    }

    private static GingerBaselineRequest New(int seconds = 30) =>
        new(Id, Root, Owner, DateTime.UtcNow.AddSeconds(seconds).Ticks);

    private static void Redacted(Exception failure)
    {
        if (failure.ToString().Contains(Secret) || failure.ToString().Contains(Owner.Supplier) ||
            failure.ToString().Contains(Root) || failure.GetBaseException() is EncoderFallbackException)
            throw new Exception("Leaked baseline input");
    }

    private static void Refuse(Action action)
    {
        try { action(); }
        catch (InvalidDataException ex) { Redacted(ex); return; }
        throw new Exception("Invalid baseline request accepted");
    }

    private static void Validate()
    {
        long deadline = DateTime.UtcNow.AddMinutes(1).Ticks;
        foreach (var invalid in new[]
        {
            Owner with { ProcessId = 0 }, Owner with { Started = -1 }, Owner with { Started = deadline },
            Owner with { MainHandle = 0 }, Owner with { TableHandle = -2 }, Owner with { MainHandle = 43 },
            Owner with { Total = 0 }, Owner with { Total = 501 }, Owner with { Document = " " },
            Owner with { Document = "\uFEFF" + Secret }, Owner with { Supplier = Secret + "\u2029" },
            Owner with { Document = Secret + "\0" }, Owner with { Supplier = Secret + "\uD800" },
            Owner with { Document = Owner.Document + "x" }, Owner with { Supplier = " (Null) " }
        }) Refuse(() => new GingerBaselineRequest(Id, Root, invalid, deadline));
        foreach (string root in new[] { "", Root + "x", "relative", @"\\host\share", @"\\?\C:\temp",
            @"X:\", @"X:\\folder", @"X:\a\..\b", @"X:\a\.", @"X:\a\b ", @"X:\nul.txt", @"X:\com1",
            @"X:\aux .test", @"X:\a:L", @"X:/a", @"1:\other", "X:\\folder\r" })
            Refuse(() => new GingerBaselineRequest(Id, root, Owner, deadline));
        Refuse(() => new GingerBaselineRequest(Guid.Empty, Root, Owner, deadline));
        Refuse(() => new GingerBaselineRequest(Id, Root, Owner, DateTime.UtcNow.Ticks));
        Refuse(() => new GingerBaselineRequest(Id, Root, Owner, long.MaxValue));
    }

    private static async Task CheckSpent(GingerBaselineRequest request)
    {
        Refuse(() => request.Claim(TimeSpan.FromMinutes(1)));
        using var buffer = new MemoryStream();
        using var output = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true);
        try { await request.SendAsync(output, CancellationToken.None); }
        catch (InvalidDataException) when (buffer.Length == 0) { return; }
        throw new Exception("Abandoned input could still be sent");
    }

    private static async Task Reject<T>(ProcessStartInfo start, GingerBaselineRequest request,
        int seconds = 15, CancellationToken token = default) where T : Exception
    {
        var timer = Stopwatch.StartNew();
        try
        {
            await GingerDiagnostics.RunBaselineAsync(start, TimeSpan.FromSeconds(seconds), token, request);
        }
        catch (Exception ex) when (ex is T)
        {
            if (ex is GingerBaselineRequest.RpcRefusal)
                throw new Exception("An unverified worker supplied a diagnostic code");
            Redacted(ex);
            if (timer.Elapsed > TimeSpan.FromSeconds(12)) throw new Exception("Unbounded stdin shutdown");
            await CheckSpent(request);
            return;
        }
        throw new Exception("Failed stdin attempt was accepted: " + start.ArgumentList[^3]);
    }

    internal static async Task Run()
    {
        Validate();
        var noTime = New();
        Refuse(() => noTime.Claim(TimeSpan.Zero));
        await CheckSpent(noTime);
        foreach (string system in new[] { "System32", "SysWOW64" })
        {
            foreach (var scenario in new[] { "Parser", "Guards" })
            {
                var test = await GingerDiagnostics.RunAsync(Child(system, scenario), TimeSpan.FromSeconds(30), default);
                if (!test.StartsWith("PASS:")) throw new Exception("Input checks did not finish: " + scenario);
                Console.WriteLine(test.Trim());
            }
            var start = Child(system, "Unicode");
            var arguments = start.ArgumentList.ToArray();
            var environment = start.Environment.ToArray();
            var request = New();
            var result = await GingerDiagnostics.RunBaselineAsync(start, TimeSpan.FromSeconds(20), default, request);
            if (Encoding.UTF8.GetString(result) != "received" || !arguments.SequenceEqual(start.ArgumentList) ||
                !environment.SequenceEqual(start.Environment) || start.Arguments.Length != 0)
                throw new Exception("Changed stdin delivery or exposed request in the process configuration");
            await Reject<InvalidDataException>(start, request);
            var untrusted = Child(system, "Unicode");
            untrusted.CreateNoWindow = false;
            await Reject<InvalidDataException>(untrusted, New());
            var missing = Child(system, "Unicode");
            missing.FileName = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe");
            await Reject<System.ComponentModel.Win32Exception>(missing, New());
            await Reject<OperationCanceledException>(Child(system, "Unicode"), New(), token: new(true));
            await Reject<InvalidOperationException>(Child(system, "Error"), New());
            await Reject<InvalidOperationException>(Child(system, "Whitespace"), New());
            await Reject<InvalidOperationException>(Child(system, "UnverifiedExit"), New());
            // A broken pipe or a completed write followed by a failed process are both fatal.
            var early = New();
            try { await Reject<InvalidOperationException>(Child(system, "EarlyExit"), early); }
            catch (InvalidDataException error) { Redacted(error); await CheckSpent(early); }
            await Reject<TimeoutException>(Child(system, "Stall"), New(), 2);
            await Reject<TimeoutException>(Child(system, "Stall"), New(2));
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await Reject<OperationCanceledException>(Child(system, "Stall"), New(), token: cancel.Token);
            await Reject<TimeoutException>(Child(system, "Partial"), New(), 3);
            Console.WriteLine($"PASS: {system} private stdin, exact EOF, no reuse, cancellation and stalled pipes");
        }
    }
}

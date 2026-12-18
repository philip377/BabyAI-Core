using System.Diagnostics;
using System.Text;
using BabyAI.Desktop;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 2 && args[0] == "--reports")
{
    var reports = new List<GingerProbeResult>();
    foreach (var probe in GingerDiagnostics.Probes)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(args[1], Path.GetFileNameWithoutExtension(probe) + ".json")));
        reports.Add(GingerReadiness.Parse(probe, doc.RootElement));
    }
    Console.WriteLine(JsonSerializer.Serialize(GingerReadiness.Assess(reports)));
    return;
}

// Read-only row review finalization with a bounded hidden subprocess.
if(args.Length >= 1 && args[0] == "--finish-row-review")
{
    if(args.Length != 3)throw new InvalidOperationException("Row journal and preparation directory required");
    var script=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../scripts/windows/ginger-row-step.ps1"));
    var start=new ProcessStartInfo {
        FileName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe"),
        UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
        StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
    };
    foreach(var argument in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-Operation","FinishReview","-QueueDirectory",Path.GetFullPath(args[1]),"-PreparationDirectory",Path.GetFullPath(args[2])})
        start.ArgumentList.Add(argument);
    Console.WriteLine(await GingerDiagnostics.RunAsync(start,TimeSpan.FromSeconds(120),CancellationToken.None));
    return;
}

// Bounded persistent filter controller; no default CI input.
if(args.Length >= 1 && args[0] == "--filter-controller")
{
    if(args.Length is < 3 or > 4 || args[1] is not ("Step" or "Observe" or "Status") ||
       (args[1] == "Step" && (args.Length != 4 || args[3] != "--confirm-navigation")) ||
       (args[1] != "Step" && args.Length != 3))
        throw new InvalidOperationException("Explicit filter controller arguments required");
    var script=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../scripts/windows/ginger-filter-step.ps1"));
    var start=new ProcessStartInfo {
        FileName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe"),
        UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
        StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
    };
    foreach(var argument in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-Operation",args[1],"-PlanDirectory",Path.GetFullPath(args[2])})
        start.ArgumentList.Add(argument);
    if(args[1] == "Step")start.ArgumentList.Add("-ConfirmNavigation");
    Console.WriteLine(await GingerDiagnostics.RunAsync(start,TimeSpan.FromSeconds(120),CancellationToken.None));
    return;
}

// Single, explicitly confirmed search filter trial. No default CI input.
if (args.Length >= 1 && (args[0] == "--enable-search-word" || args[0] == "--disable-search-word"))
{
    if(args.Length != 4 || args[3] != "--confirm-navigation")
        throw new InvalidOperationException("Explicit filter confirmation required");
    var script=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../scripts/windows/ginger-search-star.ps1"));
    var start=new ProcessStartInfo {
        FileName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe"),
        UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
        StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
    };
    foreach(var argument in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-Word",args[1],"-ReceiptDirectory",Path.GetFullPath(args[2]),"-ConfirmNavigation"})
        start.ArgumentList.Add(argument);
    if(args[0] == "--disable-search-word") start.ArgumentList.Add("-Disable");
    Console.WriteLine(await GingerDiagnostics.RunAsync(start,TimeSpan.FromSeconds(120),CancellationToken.None));
    return;
}

// Explicit row receipt trial. Default CI never invokes this branch.
if (args.Length >= 1 && args[0] == "--row-controller")
{
    if (args.Length is < 3 or > 4 || args[1] is not ("Initialize" or "Step" or "Recover" or "Observe" or "Read" or "InspectSearch" or "InspectQuery" or "InspectSelection" or "PrepareFilters" or "NextReviewed" or "Status") ||
        (args[1] is "Step" or "Recover" or "NextReviewed" && (args.Length != 4 || args[3] != "--confirm-navigation")) ||
        (args[1] is not ("Step" or "Recover" or "NextReviewed") && args.Length != 3))
        throw new InvalidOperationException("Explicit row operation and navigation confirmation required");
    var script = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../../scripts/windows/ginger-row-step.ps1"));
    var start = new ProcessStartInfo {
        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
        "-File", script, "-Operation", args[1], "-QueueDirectory", Path.GetFullPath(args[2]) })
        start.ArgumentList.Add(argument);
    if (args[1] is "Step" or "Recover" or "NextReviewed") start.ArgumentList.Add("-ConfirmNavigation");
    Console.WriteLine(await GingerDiagnostics.RunAsync(start, TimeSpan.FromSeconds(60), CancellationToken.None));
    return;
}

// Explicit manual integration trial only. Default CI never drives a live application.
if (args.Length >= 1 && args[0] == "--queue-controller")
{
    if (args.Length is < 3 or > 4 || args[1] is not ("Initialize" or "Step" or "ReadCurrent" or "Status") ||
        (args[1] is "Step" or "ReadCurrent" && (args.Length != 4 || args[3] != "--confirm-navigation")) ||
        (args[1] is not ("Step" or "ReadCurrent") && args.Length != 3))
        throw new InvalidOperationException("Explicit queue operation and navigation confirmation required");
    var script = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../../scripts/windows/ginger-queue-step.ps1"));
    if (!File.Exists(script)) throw new FileNotFoundException("Queue controller checkout missing");
    var start = new ProcessStartInfo {
        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
        "-File", script, "-Operation", args[1], "-QueueDirectory", Path.GetFullPath(args[2]) })
        start.ArgumentList.Add(argument);
    if (args[1] is "Step" or "ReadCurrent") start.ArgumentList.Add("-ConfirmNavigation");
    Console.WriteLine(await GingerDiagnostics.RunAsync(start, TimeSpan.FromSeconds(60), CancellationToken.None));
    return;
}

if (args.Length == 1 && args[0] == "--live-candidates")
{
    if (!await GingerCandidateReader.TryReadAsync(Console.WriteLine, CancellationToken.None))
        throw new InvalidOperationException("Live candidate inspection unavailable");
    return;
}

CandidateReaderTests.Run();
BaselineProcessImageTests.Run();
BaselineObserverTests.Run();
BaselineTabProofTests.Run();
BaselineGridTests.Run();
BaselineViewTests.Run();
await BaselineDocumentWireTests.Run();
await BaselineGridWireTests.Run();
await BaselineTabWireTests.Run();
if (OperatingSystem.IsWindows())
{
    await BaselineLeaseTests.Run();
    await BaselineHostTests.Run();
    await BaselineDocumentTests.Run();
    await BaselineIsolatedGridTests.Run();
    await BaselineCaptureTests.Run();
    await BaselineInputTests.Run();
}
BaselineStoreTests.Run();
ReadinessTests.Run();
NativeSelectionTests.Run();

static ProcessStartInfo Command(string command)
{
    var info = new ProcessStartInfo
    {
        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", command })
        info.ArgumentList.Add(arg);
    return info;
}

var output = await GingerDiagnostics.RunAsync(Command("[Console]::Out.Write('ok')"),
    TimeSpan.FromSeconds(10), CancellationToken.None);
if (output != "ok") throw new Exception("Output was not captured");

static async Task TestBaselineTransport()
{
    static string Emit(byte[] bytes) =>
        $"$b=[Convert]::FromBase64String('{Convert.ToBase64String(bytes)}'); " +
        "$s=[Console]::OpenStandardOutput(); $s.Write($b,0,$b.Length); $s.Flush(); ";

    static async Task Reject<T>(string command, TimeSpan? timeout = null, CancellationToken token = default) where T : Exception
    {
        try { await GingerDiagnostics.RunBaselineAsync(Command(command), timeout ?? TimeSpan.FromSeconds(10), token); }
        catch (Exception ex) when (ex is T)
        {
            if (ex.ToString().Contains("synthetic-packet") || ex.GetBaseException() is DecoderFallbackException)
                throw new Exception("Baseline error exposed child output");
            return;
        }
        throw new Exception("Accepted failed baseline transport");
    }

    var valid = Encoding.UTF8.GetBytes("{\"sample\":\"synthetic-packet Я 🚀\"}\r\n");
    var packet = await GingerDiagnostics.RunBaselineAsync(Command(Emit(valid)), TimeSpan.FromSeconds(10), CancellationToken.None);
    if (!packet.SequenceEqual(valid)) throw new Exception("Baseline bytes changed");
    await Reject<InvalidDataException>(Emit([.. valid, 0xC0, 0x80]));
    await Reject<InvalidDataException>(Emit([.. valid, 0xE2, 0x82]));
    await Reject<InvalidDataException>(Emit([0xEF, 0xBB, 0xBF, .. valid]));
    foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
    {
        var utf16 = encoding.GetBytes("{}");
        await Reject<InvalidDataException>(Emit([.. encoding.GetPreamble(), .. utf16]));
        await Reject<InvalidDataException>(Emit(utf16));
    }
    await Reject<InvalidOperationException>(Emit(valid) + "[Console]::Error.Write('synthetic-packet'); exit 7");
    await Reject<InvalidOperationException>(Emit(valid) + "[Console]::Error.Write('synthetic-packet'); exit 0");
    await Reject<InvalidDataException>("exit 0");
    var partial = Emit(valid) + "Start-Sleep -Seconds 60";
    await Reject<TimeoutException>(partial, TimeSpan.FromSeconds(2));
    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
    await Reject<OperationCanceledException>(partial, token: cancel.Token);

    const string boundary = "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); " +
        "[Console]::Out.Write(([string][char]0x42F * 3999998) + [Environment]::NewLine); ";
    var exact = await GingerDiagnostics.RunBaselineAsync(Command(boundary), TimeSpan.FromSeconds(10), CancellationToken.None);
    if (exact.Length != 7_999_998 || exact[^2] != 13 || exact[^1] != 10)
        throw new Exception("Baseline character limit or CRLF changed");
    await Reject<InvalidDataException>(boundary + "[Console]::Out.Write('x')");
    Console.WriteLine("PASS: strict UTF-8 baseline output, character bound, nonzero exit, timeout and cancellation");
}

await TestBaselineTransport();

async Task MustFail(string command, TimeSpan timeout, CancellationToken token)
{
    var failed = false;
    var watch = Stopwatch.StartNew();
    try { await GingerDiagnostics.RunAsync(Command(command), timeout, token); }
    catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or OperationCanceledException or TimeoutException)
    { failed = true; }
    if (!failed) throw new Exception("Expected failure");
    if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new Exception("Process cleanup hung");
}

await MustFail("exit 7", TimeSpan.FromSeconds(10), CancellationToken.None);
var failureFolder = Path.Combine(Path.GetTempPath(), "ginger-error-test-" + Guid.NewGuid().ToString("N"));
try
{
    try
    {
        await GingerDiagnostics.RunAsync(Command("[Console]::Error.Write('synthetic-driver-reason'); exit 7"),
            TimeSpan.FromSeconds(10), CancellationToken.None, failureFolder);
        throw new Exception("Failed subprocess accepted");
    }
    catch (InvalidOperationException ex)
    {
        if (!ex.Message.Contains("Драйвер Ginger завершился с кодом 7"))
            throw new Exception("Unrecognized failures lost the generic exit diagnostic", ex);
        var reports = Directory.GetFiles(failureFolder, "subprocess-failure-*.json");
        if (reports.Length != 1) throw new Exception("Missing failure report");
        using var report = JsonDocument.Parse(File.ReadAllText(reports[0]));
        if (report.RootElement.GetProperty("exit_code").GetInt32() != 7 ||
            report.RootElement.GetProperty("stderr").GetString() != "synthetic-driver-reason")
            throw new Exception("Original diagnostic lost");
    }
}
finally { if (Directory.Exists(failureFolder)) Directory.Delete(failureFolder, true); }
Console.WriteLine("PASS: original subprocess error and exit code retained locally");

// Same PowerShell method-invocation wrapper and mid-word break as the installed
// initial ReadProductRows failure; only the machine-specific path is replaced.
var tableError = "C:\\fixture\\app\\Ginger\\ging\r\n" +
    "er-desktop-step.ps1 : Исключение при вызове \"ReadProductRows\" с \"2\" аргументами: \"Supplier price document table not ver\r\n" +
    "ified\"\r\n" +
    "    + CategoryInfo          : NotSpecified: (:) [ginger-desktop-step.ps1], MethodInvocationException\r\n" +
    "    + FullyQualifiedErrorId : InvalidOperationException,ginger-desktop-step.ps1\r\n \r\n";
var temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
var tableFailureFolder = Path.Combine(temporaryRoot, "ginger-table-error-test-" + Guid.NewGuid().ToString("N"));
try
{
    async Task CheckTableFailure(string command, string caseName, string? exactError = null, int? expectedTableCount = null)
    {
        var folder = Path.Combine(tableFailureFolder, caseName);
        try
        {
            await GingerDiagnostics.RunAsync(Command("[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); " + command),
                TimeSpan.FromSeconds(10), CancellationToken.None, folder);
            throw new Exception("Unverified supplier table accepted");
        }
        catch (InvalidOperationException ex)
        {
            if (!ex.Message.StartsWith("Не удалось подтвердить единственную таблицу товаров открытого прайса Ginger.", StringComparison.Ordinal) ||
                !ex.Message.Contains("дождись загрузки и повтори чтение") ||
                ex.Message.Contains("прайс закрыт") || ex.Message.Contains("действий не было"))
                throw new Exception("Supplier-table diagnostic is missing or overstates the cause/outcome", ex);
            var reports = Directory.GetFiles(folder, "subprocess-failure-*.json");
            if (reports.Length != 1) throw new Exception("Supplier-table failure did not save exactly one report");
            using var report = JsonDocument.Parse(File.ReadAllText(reports[0]));
            var original = report.RootElement.GetProperty("stderr").GetString()!;
            var unwrapped = original.Replace("\r", "").Replace("\n", "");
            if (report.RootElement.GetProperty("exit_code").GetInt32() != 1 ||
                (exactError is not null && original != exactError) ||
                !unwrapped.Contains("Supplier price document table not verified") ||
                (expectedTableCount.HasValue && !unwrapped.Contains("matching_tables=" + expectedTableCount)) ||
                !original.Contains("MethodInvocationException") ||
                report.RootElement.GetProperty("stdout").GetString() != "")
                throw new Exception("Original supplier-table PowerShell failure was altered or lost");
        }
    }

    var encodedError = Convert.ToBase64String(Encoding.UTF8.GetBytes(tableError));
    await CheckTableFailure($"[Console]::Error.Write([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encodedError}'))); exit 1",
        "wrapped-initial-read", tableError);

    // Both diagnostic counts must retain the same cautious message. The native
    // table-count predicate itself is covered by ginger-navigation-smoke.ps1.
    foreach (var count in new[] { 0, 2 })
    {
        var countedError = tableError.Replace("Supplier price document table not ver\r\nified",
            $"matching_tables={count}; Supplier price document table not verified; header_groups={count}; headers=[]");
        var encodedCountedError = Convert.ToBase64String(Encoding.UTF8.GetBytes(countedError));
        await CheckTableFailure($"[Console]::Error.Write([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encodedCountedError}'))); exit 1",
            "table-count-" + count, countedError, count);
    }
}
finally
{
    var cleanup = Path.GetFullPath(tableFailureFolder);
    if (Path.GetDirectoryName(cleanup) != temporaryRoot || !Path.GetFileName(cleanup).StartsWith("ginger-table-error-test-", StringComparison.Ordinal))
        throw new Exception("Unexpected table-error fixture cleanup path");
    if (Directory.Exists(cleanup))
    {
        if ((File.GetAttributes(cleanup) & FileAttributes.ReparsePoint) != 0)
            throw new Exception("Unexpected table-error fixture reparse point");
        Directory.Delete(cleanup, true);
    }
}
Console.WriteLine("PASS: wrapped PowerShell table error, zero/ambiguous count diagnostics, original failure reports");

foreach (var (diagnostic, expected) in new[] {
    ("Matching input deadline expired before dispatch; no matching input sent", "перед сопоставлением. Двойной щелчок не отправлен"),
    ("Matching authorization expired before preparation; no matching input sent", "Истёк срок разрешения"),
    ("Matching authorization expired before dispatch; no matching input sent", "Истёк срок разрешения"),
    ("Incomplete matching double click; outcome unknown, no retry", "Не удалось подтвердить результат ввода"),
    ("Matching dispatched once; result unresolved", "Не удалось подтвердить результат ввода"),
    ("Matching dispatched once; result\r\n    unre\r\nsolved", "Не удалось подтвердить результат ввода"),
    ("Incomplete matching double\r\nclick", "Не удалось подтвердить результат ввода"),
    ("Matching input dead\r\nline\r\nexpired", "Двойной щелчок не отправлен"),
    ("Matching stopped before dispatch; no matching input sent", "Получена команда «Стоп»"),
    ("Matching stop signal unavailable before dispatch", "Связь с UNIX для проверки команды «Стоп» недоступна"),
    ("Ginger x86 address bud\r\n   get exhausted (virtual_mib=1960, limit_mib=1792)", "запас виртуальной памяти"),
    ("Ginger process metrics unavailable", "Не удалось проверить запас памяти"),
    ("Ginger accessibility state una\r\n vailable", "не может надёжно проверить выделение"),
    ("Ginger product colum\r\nns changed", "подтвердить столбцы названия, цены и товара"),
    ("Ginger header wi\r\n dth changed", "число столбцов в заголовке"),
    ("Product rows cha\r\nnged", "число строк в прайсе"),
    ("Product row width changed or cells unavailable", "состав ячеек в строке"),
    ("Unexpected product row structure", "состав ячеек в строке"),
    ("Matching dispatched once; result unresolved. Product rows changed", "Не удалось подтвердить результат ввода"),
    ("Matching dispatched once; result unresolved. Ginger accessibility state unavailable", "Не удалось подтвердить результат ввода"),
    ("Ginger process changed during product read", "Окно или процесс Ginger изменился"),
    ("Ginger accessibility call failed (0x8001\r\n0100)", "Список не подтверждён"),
    ("Matching dispatched once; result unresolved. Ginger x86 address budget exhausted", "Не удалось подтвердить результат ввода"),
    ("Product selection changed", "Выделение товара в Ginger изменилось"),
    ("Selected positi\r\n on changed", "Выделение товара в Ginger изменилось"),
    ("Selected product changed between obser\r\n vations", "Данные строки прайса не совпали"),
    ("Exactly one selected pro\r\nduct required", "выделение одной исходной строки"),
    ("Expected filter query does not describe source", "не менял фильтры"),
    ("Invalid candidate child identi\r\n fier", "повтор или неверный идентификатор"),
    ("Ambiguous matching pan\r\nel", "однозначно определить панели"),
    ("Ambiguous candidate panels", "однозначно определить панели"),
    ("Duplicate matching panels", "однозначно определить панели"),
    ("Search and product panels must be distinct", "однозначно определить панели"),
    ("Unsupported candidate list", "структуру панели"),
    ("Unsupported candidate role", "структуру панели"),
    ("Unexpected candidate child role: 17", "структуру панели"),
    ("Candidate list changed or incom\r\n plete", "изменился либо прочитан не полностью"),
    ("Candidate count unavailable", "изменился либо прочитан не полностью"),
    ("Candidate panel changed", "изменился либо прочитан не полностью"),
    ("Candidate rows changed between observations", "изменился либо прочитан не полностью"),
    ("Matching dispatched once; result unresolved. Invalid candidate child identifier", "Не удалось подтвердить результат ввода"),
    ("Matching dispatched once; result unresolved. Selected product changed between observations", "Не удалось подтвердить результат ввода"),
    ("Document identity unavailable", "Не удалось однозначно прочитать номер и поставщика"),
    ("Document identity field unavailable", "Не удалось однозначно прочитать номер и поставщика"),
    ("Ambiguous document supplier", "Не удалось однозначно прочитать номер и поставщика"),
    ("Local Windows OCR timed out during recognize-text; shared budget 15000ms exhausted; no retry", "Распознавание вкладки Ginger не завершилось вовремя"),
    ("Exact new matching tab label not uniquely recognized; no click", "Не удалось однозначно распознать вкладку"),
    ("Tab pixels changed after OCR; no click", "Во время проверки изображение вкладок Ginger изменилось"),
    ("Selected-tab appearance not verified; no retry", "Не удалось подтвердить, что вкладка"),
    ("Supplier price document changed after tab selection; no retry", "Документ Ginger изменился или результат подготовки"),
    ("New matching tab returned a different context; no further input", "Документ Ginger изменился или результат подготовки"),
    ("Search query differs from source after one additional observation; no input retry", "после повторного чтения"),
    ("Ginger UI is not responding; further input blocked", "Интерфейс Ginger не ответил вовремя") })
{
    try
    {
        await GingerDiagnostics.RunAsync(Command($"[Console]::Error.Write('{diagnostic}'); exit 1"),
            TimeSpan.FromSeconds(10), CancellationToken.None);
        throw new Exception("Failed driver accepted");
    }
    catch (OperationCanceledException ex) when (diagnostic.StartsWith("Matching stopped", StringComparison.Ordinal))
    {
        if (!ex.Message.Contains(expected)) throw new Exception("Stop was not explained", ex);
    }
    catch (InvalidOperationException ex)
    {
        if (diagnostic.StartsWith("Matching stopped", StringComparison.Ordinal) || !ex.Message.Contains(expected))
            throw new Exception("Specific driver reason lost", ex);
    }
}

static void TestReadTimeoutProgress(string session, TimeoutException original)
{
    const string timestamp = "2026-01-02T03:04:05.1234567Z";
    static string Stage(string code) => JsonSerializer.Serialize(new { stage = code, elapsed_ms = 1234, time_utc = timestamp });
    var step = Directory.CreateDirectory(Path.Combine(session, "synthetic-step")).FullName;
    var path = Path.Combine(step, "read-progress.jsonl");
    File.WriteAllText(Path.Combine(session, "read-progress.jsonl"), Stage("product_1_table"));
    void ExpectOriginal()
    {
        if (GingerProductReadTimeout.FromStep(step, original) is not null)
            throw new Exception("Stale or malformed progress changed the timeout");
    }
    ExpectOriginal(); // No journal in this step. Do not use the session's journal.
    var distinct = new HashSet<string>();
    var codes = from pass in new[] { 1, 2 }
                from part in new[] { "document", "table", "rows", "cells", "recheck" }
                select $"product_{pass}_{part}";
    foreach (var code in codes.Append("product_compare"))
    {
        File.WriteAllText(path, Stage(code) + "\r\n", Encoding.UTF8); // Windows PowerShell BOM
        var result = GingerProductReadTimeout.FromStep(step, original);
        if (result is null || result.InnerException != original || !result.Message.StartsWith(original.Message, StringComparison.Ordinal) ||
            !result.Message.Contains("Последний начатый этап") || result.Message.Contains("product_") ||
            result.Message.Contains(timestamp) || result.Message.Contains("1234") || !distinct.Add(result.Message))
            throw new Exception("Missing or unsafe product read stage");
    }
    var prior = Stage("product_1_cells") + "\n";
    var last = Stage("product_2_rows");
    File.WriteAllText(path, prior + last + "\n");
    if (GingerProductReadTimeout.FromStep(step, original)?.Message.Contains("второе чтение — получение строк") != true)
        throw new Exception("Did not report the last stage of this step");
    foreach (var tail in new[] {
        Stage("product_done"), Stage("search_pair"), Stage("PRODUCT_2_ROWS"), Stage("product_2_rows private"),
        last[..^3], "[]", "null", "", last.Replace(timestamp, "bad"), last.Replace("Z", "+03:00"),
        last.Replace("1234", "-1"), last.Replace("1234", "1.5"), last.Replace("1234", "null"),
        last.Replace("}", ",\"stage\":\"product_1_table\"}"), last.Replace("}", ",\"extra\":\"private\"}"),
        new string(' ', 513) + last })
    {
        File.WriteAllText(path, prior + tail + "\n");
        ExpectOriginal();
    }
    File.WriteAllText(path, new string(' ', 65536) + "\n" + last);
    ExpectOriginal();
    Console.WriteLine("PASS: bounded step-local timeout diagnostics, 11 stages and malformed data");
}

var timeoutFolder = Path.Combine(Path.GetTempPath(), "ginger-timeout-test-" + Guid.NewGuid().ToString("N"));
try
{
    try
    {
        await GingerDiagnostics.RunAsync(Command("Start-Sleep -Seconds 60"),
            TimeSpan.FromMilliseconds(500), CancellationToken.None, timeoutFolder);
        throw new Exception("Deadline accepted as completed output");
    }
    catch (TimeoutException ex)
    {
        if (!ex.Message.Contains("Результат не подтверждён")) throw new Exception("Missing unknown-outcome warning", ex);
        var reports = Directory.GetFiles(timeoutFolder, "subprocess-failure-*.json");
        if (reports.Length != 1) throw new Exception("Missing deadline diagnostic");
        using var report = JsonDocument.Parse(File.ReadAllText(reports[0]));
        if (report.RootElement.GetProperty("status").GetString() != "timeout" ||
            report.RootElement.GetProperty("timeout_ms").GetDouble() != 500)
            throw new Exception("Deadline diagnostic is incorrect");
        try
        {
            using var child = Process.GetProcessById(report.RootElement.GetProperty("process_id").GetInt32());
            if (!child.HasExited) throw new Exception("Timed-out child survived cleanup");
        }
        catch (ArgumentException) { } // The child no longer exists, as required.
        TestReadTimeoutProgress(timeoutFolder, ex);
    }
    using var cancel = new CancellationTokenSource(500);
    try
    {
        await GingerDiagnostics.RunAsync(Command("Start-Sleep -Seconds 60"),
            TimeSpan.FromSeconds(30), cancel.Token, timeoutFolder);
        throw new Exception("User cancellation accepted as completed output");
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    if (Directory.GetFiles(timeoutFolder, "subprocess-failure-*.json").Length != 1)
        throw new Exception("User Stop incorrectly reported as a timeout");
}
finally { if (Directory.Exists(timeoutFolder)) Directory.Delete(timeoutFolder, true); }
await MustFail("[Console]::Out.Write(('x' * 4100000)); Start-Sleep -Seconds 60",
    TimeSpan.FromSeconds(10), CancellationToken.None);
await MustFail("[Console]::Error.Write(('x' * 4100000)); Start-Sleep -Seconds 60",
    TimeSpan.FromSeconds(10), CancellationToken.None);
Console.WriteLine("PASS: output, exit failure, timeout, cancellation, stdout/stderr limits");

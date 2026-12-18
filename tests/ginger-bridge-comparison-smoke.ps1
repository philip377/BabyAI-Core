# Compile the two actual production bridge methods against an in-memory fake
# transport. No worker, model, UI, native driver or application data is used.
# This tests their serialization/routing boundary, not the real transport.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$sourcePath = Join-Path $PSScriptRoot '../desktop/BabyAI.Desktop/BabyAIBridgeClient.cs'
$source = [IO.File]::ReadAllText($sourcePath)
$methods = @()
foreach ($name in @('PreviewGingerLessonAsync', 'CompareGingerCandidatesAsync', 'PreviewFocusedGingerLessonAsync', 'PreviewFocusedGingerSourceLessonAsync')) {
    # Only the complete, ordinary method at class indentation is copied. A
    # changed signature/shape fails extraction or compilation instead of using
    # a handwritten replacement that could conceal a production regression.
    $pattern = '(?ms)^    (?:public|internal) async Task<JsonElement> ' + [regex]::Escape($name) + '\([^\{]*\)\s*\{.*?^    \}'
    $found = [regex]::Matches($source, $pattern)
    if ($found.Count -ne 1) { throw "Missing/ambiguous production bridge method: $name" }
    $methods += $found[0].Value
}

$template = @'
using System.Collections;
using System.Text.Json;

namespace BabyAI.Desktop;

internal sealed class BridgeFixture
{
    internal sealed record Call(string Command, string Payload, CancellationToken Token);
    internal readonly List<Call> Calls = [];
    internal Func<CancellationToken, Task<string>> Reply = _ => Task.FromResult("{}");
    private Task<string> ExecuteAsync(string command, string payload, CancellationToken token)
    {
        Calls.Add(new(command, payload, token));
        return Reply(token);
    }

__ACTUAL_PRODUCTION_METHODS__
}

internal static class Program
{
    private static int _checks;
    private const string Supplier = "Поставщик \"Новый\" ` $(never_run)\r\nстрока 2";
    private const string Source = "Товар / EXPLORER 100ml; \"цитата\"";
    private const string Lesson = "1. K7 означает тестер.\r\n2. Полное название сохраняется: ` $().";
    private const string Response = "{\"ok\":true,\"candidate\":null,\"understanding\":\"Точный ответ\",\"explanation\":\"manual\",\"audit\":{\"can_match\":false,\"items\":[1,2,3]}}";

    private static void Check(bool value, string message)
    {
        _checks++;
        if (!value) throw new Exception(message);
    }

    private static Task<JsonElement> Invoke(BridgeFixture fixture, bool compare, string lesson,
        IEnumerable<string> candidates, CancellationToken token) => compare
        ? fixture.CompareGingerCandidatesAsync(Supplier, Source, lesson, candidates, token)
        : fixture.PreviewGingerLessonAsync(Supplier, Source, lesson, candidates, token);

    private static void Payload(BridgeFixture fixture, bool compare, string lesson, string[] candidates,
        CancellationToken token)
    {
        Check(fixture.Calls.Count == 1, "A bridge method must issue exactly one transport call.");
        var call = fixture.Calls.Single();
        Check(call.Token == token, "Caller cancellation token was changed/dropped.");
        Check(call.Command == (string.IsNullOrWhiteSpace(lesson) ? "ginger.recognize.preview" : "ginger.teach.preview"),
            "Wrong endpoint for the supplied lesson.");
        using var json = JsonDocument.Parse(call.Payload);
        var payload = json.RootElement;
        var fields = payload.EnumerateObject().Select(field => field.Name).ToArray();
        string[] expected = compare
            ? ["supplier", "source", "lesson", "candidates", "identity_first"]
            : ["supplier", "source", "lesson", "candidates"];
        Check(fields.Length == expected.Length && fields.ToHashSet(StringComparer.Ordinal).SetEquals(expected),
            "Request schema changed, contains a duplicate, or leaked the comparison flag into manual preview.");
        Check(payload.GetProperty("supplier").GetString() == Supplier, "Supplier characters changed.");
        Check(payload.GetProperty("source").GetString() == Source, "Source characters changed.");
        Check(payload.GetProperty("lesson").GetString() == lesson, "Lesson was trimmed/dropped/rewritten.");
        var names = payload.GetProperty("candidates").EnumerateArray().Select(value => value.GetString()).ToArray();
        Check(names.SequenceEqual(candidates, StringComparer.Ordinal), "Candidate scope/order was truncated or changed.");
        if (compare) Check(payload.GetProperty("identity_first").ValueKind == JsonValueKind.True,
            "Comparison must explicitly opt in with a JSON boolean true.");
        else Check(!payload.TryGetProperty("identity_first", out _), "Manual preview acquired comparison behavior.");
    }

    private static async Task<T> Fails<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T error) { _checks++; return error; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static async Task Main()
    {
        foreach (var sourceOnly in new[] { false, true })
        {
            const string focus = "POUR FEMME = (L), optional supplier wording.";
            var fixture = new BridgeFixture { Reply = _ => Task.FromResult(Response) };
            using var cancellation = new CancellationTokenSource();
            var result = sourceOnly
                ? await fixture.PreviewFocusedGingerSourceLessonAsync(Supplier, Source, Lesson + focus, focus, [], cancellation.Token)
                : await fixture.PreviewFocusedGingerLessonAsync(Supplier, Source, Lesson + focus, focus, ["A", "B"], cancellation.Token);
            var call = fixture.Calls.Single();
            Check(call.Command == (sourceOnly ? "ginger.teach.source.preview" : "ginger.teach.preview"), "Wrong focused route");
            Check(call.Token == cancellation.Token, "Focused preview lost cancellation");
            using var json = JsonDocument.Parse(call.Payload);
            Check(json.RootElement.GetProperty("focus_lesson").GetString() == focus, "Focused explanation was dropped/rewritten");
            Check(json.RootElement.GetProperty("lesson").GetString() == Lesson + focus, "Old lesson context was dropped");
            Check(!json.RootElement.TryGetProperty("identity_first", out _), "Teaching gained automatic comparison authority");
            Check(json.RootElement.TryGetProperty("candidates", out var candidates) != sourceOnly, "Candidate scope leaked into source-only mode");
            if (!sourceOnly) Check(candidates.GetArrayLength() == 2, "Frozen candidates changed");
            Check(result.GetProperty("candidate").ValueKind == JsonValueKind.Null, "Focused response was rewritten");
        }
        {
            var fixture = new BridgeFixture();
            await Fails<InvalidDataException>(() => fixture.PreviewFocusedGingerSourceLessonAsync(Supplier, Source,
                Lesson, Lesson, ["forbidden"], default));
            Check(fixture.Calls.Count == 0, "Invalid source-only candidates reached transport");
        }
        foreach (var compare in new[] { false, true })
        {
            foreach (var lesson in new[] { "", " \r\n\t", Lesson })
            {
                // Preserve the manual preview's historical 100-candidate scope.
                var count = compare ? 3 : 100;
                var candidates = Enumerable.Range(0, count).Select(index => $"Кандидат {index}: \"literal\" ` $()\r\n").ToArray();
                var once = new OnceEnumerable(candidates);
                using var cancellation = new CancellationTokenSource();
                var fixture = new BridgeFixture { Reply = _ => Task.FromResult(Response) };
                var result = await Invoke(fixture, compare, lesson, once, cancellation.Token);
                Payload(fixture, compare, lesson, candidates, cancellation.Token);
                Check(once.Enumerations == 1, "Candidates must be enumerated exactly once by serialization.");
                using var expected = JsonDocument.Parse(Response);
                Check(JsonElement.DeepEquals(result, expected.RootElement), "Response was filtered or rewritten.");
                Check(result.GetProperty("audit").GetProperty("items").GetArrayLength() == 3,
                    "Returned JsonElement must remain valid after the method disposes its JsonDocument.");
            }

            var names = new[] { "A", "B" };
            using (var cancellation = new CancellationTokenSource())
            {
                var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var fixture = new BridgeFixture { Reply = _ => pending.Task };
                var call = Invoke(fixture, compare, Lesson, names, cancellation.Token);
                Check(!call.IsCompleted && fixture.Calls.Count == 1, "Method did not await the transport response.");
                pending.SetResult(Response);
                var result = await call;
                Payload(fixture, compare, Lesson, names, cancellation.Token);
                Check(result.GetProperty("understanding").GetString() == "Точный ответ", "Async response changed.");
            }

            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                var fixture = new BridgeFixture { Reply = token => Task.FromCanceled<string>(token) };
                var error = await Fails<OperationCanceledException>(async () =>
                    await Invoke(fixture, compare, Lesson, names, cancellation.Token));
                Check(error.CancellationToken == cancellation.Token, "Pre-cancelled token did not propagate.");
                Check(fixture.Calls.Count == 1, "Cancelled transport was retried.");
            }

            using (var cancellation = new CancellationTokenSource())
            {
                var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var fixture = new BridgeFixture { Reply = _ => pending.Task };
                var call = Invoke(fixture, compare, Lesson, names, cancellation.Token);
                Check(!call.IsCompleted, "Cancellation case did not reach an asynchronous wait.");
                cancellation.Cancel();
                pending.SetCanceled(cancellation.Token);
                var error = await Fails<OperationCanceledException>(async () => await call);
                Check(error.CancellationToken == cancellation.Token, "Late cancellation changed identity.");
                Check(fixture.Calls.Count == 1, "Late cancellation caused a retry.");
            }

            var failure = new IOException("Synthetic transport failure");
            var failed = new BridgeFixture { Reply = _ => Task.FromException<string>(failure) };
            var actualFailure = await Fails<IOException>(async () =>
                await Invoke(failed, compare, Lesson, names, CancellationToken.None));
            Check(ReferenceEquals(failure, actualFailure), "Transport failure was swallowed/replaced.");
            Check(failed.Calls.Count == 1, "Transport failure caused a retry.");

            var malformed = new BridgeFixture { Reply = _ => Task.FromResult("{not json") };
            await Fails<JsonException>(async () =>
                await Invoke(malformed, compare, Lesson, names, CancellationToken.None));
            Check(malformed.Calls.Count == 1, "Malformed response caused a retry or a fabricated result.");

            var enumeration = new IOException("Synthetic enumeration failure");
            var noSend = new BridgeFixture();
            actualFailure = await Fails<IOException>(async () =>
                await Invoke(noSend, compare, Lesson, new FailingEnumerable(enumeration), CancellationToken.None));
            Check(ReferenceEquals(enumeration, actualFailure), "Candidate serialization failure was swallowed.");
            Check(noSend.Calls.Count == 0, "Partial candidate list reached transport after enumeration failed.");
        }
        Console.WriteLine($"PASS: {_checks} actual bridge routing/JSON/cancellation checks; no worker, model, UI or user data.");
    }

    private sealed class OnceEnumerable(string[] values) : IEnumerable<string>
    {
        internal int Enumerations;
        public IEnumerator<string> GetEnumerator()
        {
            if (++Enumerations != 1) throw new InvalidOperationException("Repeated enumeration");
            return ((IEnumerable<string>)values).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class FailingEnumerable(Exception failure) : IEnumerable<string>
    {
        public IEnumerator<string> GetEnumerator()
        {
            yield return "partial";
            throw failure;
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
'@

$tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
$tempName = 'ginger-bridge-comparison-' + [Guid]::NewGuid().ToString('N')
$tempRoot = [IO.Path]::GetFullPath((Join-Path $tempParent $tempName))
if (-not $tempRoot.StartsWith($tempParent, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $tempRoot)) {
    throw 'Unsafe/existing synthetic fixture directory'
}
$utf8 = [Text.UTF8Encoding]::new($false)
try {
    $null = New-Item -ItemType Directory -Path $tempRoot
    [IO.File]::WriteAllText((Join-Path $tempRoot 'Program.cs'), $template.Replace('__ACTUAL_PRODUCTION_METHODS__', ($methods -join "`n`n")), $utf8)
    [IO.File]::WriteAllText((Join-Path $tempRoot 'Fixture.csproj'), '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>', $utf8)
    [IO.File]::WriteAllText((Join-Path $tempRoot 'NuGet.Config'), '<configuration><packageSources><clear /></packageSources></configuration>', $utf8)
    & dotnet run --project (Join-Path $tempRoot 'Fixture.csproj') --configuration Release --no-launch-profile --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw "Synthetic bridge harness failed: $LASTEXITCODE" }
}
finally {
    if (Test-Path -LiteralPath $tempRoot) {
        $resolved = (Get-Item -LiteralPath $tempRoot -Force).FullName
        if (-not $resolved.Equals($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
            -not $resolved.StartsWith($tempParent, [StringComparison]::OrdinalIgnoreCase) -or
            (Split-Path -Leaf $resolved) -cne $tempName -or $tempName -notmatch '^ginger-bridge-comparison-[a-f0-9]{32}$') {
            throw 'Refusing cleanup outside the unique synthetic fixture'
        }
        $pending = [Collections.Generic.Queue[string]]::new()
        $pending.Enqueue($resolved)
        while ($pending.Count) {
            $directory = Get-Item -LiteralPath $pending.Dequeue() -Force
            if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing reparse-point cleanup' }
            foreach ($entry in @(Get-ChildItem -LiteralPath $directory.FullName -Force)) {
                if (-not $entry.FullName.StartsWith($resolved + '\', [StringComparison]::OrdinalIgnoreCase) -or
                    ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe synthetic cleanup entry' }
                if ($entry.PSIsContainer) { $pending.Enqueue($entry.FullName) }
            }
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

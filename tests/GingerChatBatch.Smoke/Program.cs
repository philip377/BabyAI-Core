using System.Text.Json;
using System.Text.Json.Nodes;
using BabyAI.Desktop;

await Tests.Run();

static class Tests
{
    private static int _checks;
    internal static void Check(bool value, string message)
    { _checks++; if (!value) throw new Exception(message); }
    private static async Task Reject(Func<Task> action, string message)
    {
        try { await action(); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or OperationCanceledException or JsonException)
        { _checks++; return; }
        throw new Exception("Accepted: " + message);
    }
    private static Task Reject(Action action, string message) => Reject(() => { action(); return Task.CompletedTask; }, message);

    internal static async Task Run()
    {
        await CheckContinuation();
        var now = new DateTimeOffset(2026, 1, 1, 3, 9, 25, TimeSpan.Zero);
        var frequency = System.Diagnostics.Stopwatch.Frequency;
        long start = 100 * frequency;
        foreach (var (permitSeconds, expectedSeconds) in new[] { (48 * 60, 720), (180, 180), (1, 1) })
        {
            var budget = GingerMatchBudget.Create(start, now, now.AddSeconds(permitSeconds));
            Check(budget.InputDeadlineTimestamp == start + expectedSeconds * frequency, "Incorrect input cutoff");
            Check(budget.ProcessTimeout >= TimeSpan.FromSeconds(expectedSeconds + GingerMatchBudget.ReconciliationSeconds),
                "Input consumed part of the reconciliation budget");
        }
        try { GingerMatchBudget.Create(start, now, now); throw new Exception("Expired authorization accepted"); }
        catch (TimeoutException) { _checks++; }
        var manualBudget = GingerMatchBudget.Create(start, now, null);
        Check(manualBudget.InputDeadlineTimestamp == start + 720 * frequency, "Unbounded manual preparation");
        using (var s = new Scenario(40, 10, start: 5, control: true))
        {
            s.Linked.Add(6); s.Empty.Add(10); s.Manual.Add(14);
            var result = await s.Run();
            Check(result.ReachedRowLimit && !result.ReachedEnd && result.MatchedCount == 7 &&
                result.DeferredCount == 2 && result.AlreadyLinkedCount == 1, "Visited limit must include every disposition");
            Check(result.Row.Item.Position == 14 && s.Nexts == 9, "Advanced outside the ten authorized rows");
            await Reject(() => s.Permit!.Reserve(s.Row(15), "Candidate 15"), "reservation after control range");
            await Reject(() => s.Permit!.Reserve(s.Row(4), "Candidate 4"), "reservation before control range");
        }
        using (var s = new Scenario(4, 10, start: 3, control: true))
        {
            var result = await s.Run();
            Check(result.ReachedEnd && !result.ReachedRowLimit && s.Nexts == 1 && result.MatchedCount == 2,
                "Short remaining document incorrectly reported a complete ten-row range");
        }
        using (var s = new Scenario(3, 1, control: true))
        {
            var result = await s.Run();
            Check(result.ReachedRowLimit && result.MatchedCount == 1 && s.Nexts == 0,
                "Single-row control run advanced after a verified match");
        }
        using (var s = new Scenario(40, 30))
        {
            s.Linked.Add(1); s.Manual.Add(2); s.Empty.Add(3);
            var result = await s.Run();
            Check(result.MatchedCount == 30 && result.ReachedLimit && !result.ReachedEnd && result.Row.Item.Position == 33, "Limit did not count only thirty new pairs");
            Check(result.AlreadyLinkedCount == 1 && result.DeferredCount == 2 && s.Matches == 30 && s.Nexts == 32, "Linked/deferred rows consumed success allowance or navigation exceeded limit");
            Check(Directory.GetFiles(s.Permit!.DirectoryPath, "verified-*.json").Length == 30, "Success count was not durable");
            Check(!s.Events.Any(e => e == "next:33"), "Input after thirtieth success");
            Check(s.Stages[^1] == GingerChatStage.Completed && s.Stages.Count(stage => stage == GingerChatStage.Completed) == 1,
                "Limit completion left the progress card/orb running or completed early");
        }
        using (var s = new Scenario(3, 30))
        {
            s.Empty.Add(2); s.Manual.Add(3);
            var result = await s.Run();
            Check(result.ReachedEnd && !result.ReachedLimit && result.MatchedCount == 1 && result.DeferredCount == 2, "End/wrap or empty/manual handling changed");
        }
        using (var s = new Scenario(1, 30))
        {
            var result = await s.Run();
            Check(result.ReachedEnd && result.MatchedCount == 1 && s.Nexts == 0,
                "PowerShell single-row object receipt was rejected or advanced");
        }
        using (var s = new Scenario(2, 1))
        {
            s.CallbackRecords = false;
            var result = await s.Run();
            Check(result.MatchedCount == 1 && s.Permit!.VerifiedCount == 1, "Flow did not validate and record returned receipt");
            var original = s.Row(1) with { Item = s.Row(1).Item with { Linked = false } };
            s.Permit!.RecordVerified(original, "Candidate 1", s.LastReceipt!);
            Check(s.Permit.VerifiedCount == 1, "Same receipt counted twice");
            await Reject(() => s.Permit.RecordVerified(original with { Item = original.Item with { Title = "Other" } }, "Candidate 1", s.LastReceipt!), "idempotence for different source");
            await Reject(() => s.Permit.RecordVerified(original, "Candidate 1", Path.Combine(s.Root, "other-receipt")), "different receipt for same pair");
        }
        using (var s = new Scenario(2, 2))
        {
            s.AfterVerified = () => throw new IOException("extra Observe failed after writer result");
            await Reject(() => s.Run(), "late read error");
            Check(s.Permit!.VerifiedCount == 1 && s.Matches == 1 && s.Nexts == 0, "Late read lost verified success or continued");
        }
        using (var s = new Scenario(2, 2))
        using (var stop = new CancellationTokenSource())
        {
            s.AfterVerified = stop.Cancel;
            await Reject(() => s.Run(stop.Token), "stop after dispatch");
            Check(s.Permit!.VerifiedCount == 1 && s.Nexts == 0, "Stop erased reconciliation or advanced");
            Check(s.Reports[^1].StartsWith("Проход прерван.", StringComparison.Ordinal) &&
                !s.Reports[^1].Contains("пользовател", StringComparison.OrdinalIgnoreCase),
                "Batch cancellation guessed who stopped the run");
        }
        using (var s = new Scenario(2, 2))
        {
            s.AfterVerified = () => s.Now = s.Now.AddHours(2);
            await Reject(() => s.Run(), "deadline after verified input");
            Check(s.Permit!.VerifiedCount == 1 && s.Nexts == 0, "Deadline lost completed pair or sent next input");
        }
        foreach (var kind in new[] { "input", "candidate", "position", "document", "count", "linked" })
        using (var s = new Scenario(2, 2))
        {
            s.MatchChange = kind;
            await Reject(() => s.Run(), kind);
            Check(s.Matches == 1 && s.Nexts == 0 && s.Defers == 0, "Unsafe match was retried/deferred/advanced: " + kind);
            if (kind == "input")
            {
                Check(s.Permit!.VerifiedCount == 0, "Unresolved input counted");
                await Reject(() => s.Permit.Reserve(s.Row(1), "Candidate 1"), "retry unresolved pair");
                await Reject(() => s.Permit.RequireCurrent("chat", "run", s.Row(2)), "continue with pending pair");
            }
        }
        foreach (var kind in new[] { "status", "duplicate", "extra", "candidate", "position", "closed", "verified", "missing_after", "other_link", "source", "price", "supplier", "selected", "candidates", "table_count", "process" })
        using (var s = new Scenario(2, 2))
        {
            s.Corruption = kind;
            await Reject(() => s.Run(), "receipt " + kind);
            Check(s.Permit!.VerifiedCount == 0 && s.Nexts == 0 && s.Matches == 1, "Invalid receipt counted or continued: " + kind);
        }
        foreach (var stage in new[] { "reserve", "verified" })
        using (var s = new Scenario(2, 2))
        {
            s.FailSave = stage;
            await Reject(() => s.Run(), "durable " + stage + " write");
            Check(s.Permit!.VerifiedCount == 0 && s.Nexts == 0 && s.Matches == (stage == "reserve" ? 0 : 1), "Persistence failure crossed input boundary");
        }
        using (var s = new Scenario(2, 2))
        {
            s.CompareFails = true;
            await Reject(() => s.Run(), "model failure");
            Check(s.Matches == 0 && s.Defers == 0 && s.Nexts == 0 && s.Permit!.VerifiedCount == 0, "Model failure became skip/input");
        }
        using (var s = new Scenario(2, 2))
        {
            var result = await s.Run(preview: true);
            Check(result.Proposal is not null && result.MatchedCount == 0 && !result.ReachedLimit && s.Permit is null && s.Matches == 0 && s.Nexts == 0, "Default preview gained authority");
        }
        using (var s = new Scenario(2, 2))
        {
            s.Authorize(); var p = s.Permit!;
            await Reject(() => p.RequireCurrent("foreign", "run", s.Row(1)), "foreign chat");
            await Reject(() => p.RequireCurrent("chat", "other", s.Row(1)), "foreign run");
            foreach (var changed in new[] { s.Row(1) with { ProcessId = 8 }, s.Row(1) with { TableHandle = 8 }, s.Row(1) with { Count = 3 },
                s.Row(1) with { Item = s.Row(1).Item with { Supplier = "other" } }, s.Row(1) with { Item = s.Row(1).Item with { Document = "other" } } })
                await Reject(() => p.Reserve(changed, "Candidate 1"), "different scope");
            await Reject(() => GingerBatchPermit.Create(p.DirectoryPath, "chat", "run", s.Row(1), 2, s.Now.AddHours(1), () => s.Now), "restart/reuse existing grant");
            foreach (var limit in new[] { 0, 31 })
                await Reject(() => GingerBatchPermit.Create(Path.Combine(s.Root, "bad" + limit), "chat", "run", s.Row(1), limit, s.Now.AddHours(1), () => s.Now), "bad limit");
            foreach (var deadline in new[] { s.Now, s.Now.AddMinutes(-1), s.Now.AddHours(5) })
                await Reject(() => GingerBatchPermit.Create(Path.Combine(s.Root, Guid.NewGuid().ToString("N")), "chat", "run", s.Row(1), 2, deadline, () => s.Now), "bad deadline");
            await Reject(() => p.RequireReserved("chat", "run", s.Row(1), "Candidate 1"), "unreserved writer");
            p.Reserve(s.Row(1), "Candidate 1");
            p.RequireReserved("chat", "run", s.Row(1), "Candidate 1");
            Check(p.VerifiedCount == 0, "Reservation counted as success");
            await Reject(() => p.RequireCurrent("chat", "run", s.Row(2)), "navigation while pending");
            await Reject(() => p.RequireReserved("wrong", "run", s.Row(1), "Candidate 1"), "reserved foreign chat");
            await Reject(() => p.RequireReserved("chat", "wrong", s.Row(1), "Candidate 1"), "reserved foreign run");
            await Reject(() => p.RequireReserved("chat", "run", s.Row(2), "Candidate 1"), "reserved other row");
            await Reject(() => p.RequireReserved("chat", "run", s.Row(1), "wrong"), "reserved other candidate");
            s.Now = s.Now.AddHours(1);
            await Reject(() => p.Reserve(s.Row(1), "Candidate 1"), "expired grant");
            await Reject(() => p.RequireReserved("chat", "run", s.Row(1), "Candidate 1"), "expired reserved writer");
        }
        // The callback is on the real session's verified-result path, before the
        // fallible follow-up read. Core late-read/stop tests above execute that order.
        var sessionSource = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../desktop/BabyAI.Desktop/GingerDesktopSession.cs")));
        var receiptCheck = sessionSource.IndexOf("GingerBatchPermit.RequireWriterReceipt(", StringComparison.Ordinal);
        var callback = sessionSource.IndexOf("MatchVerified?.Invoke(", StringComparison.Ordinal);
        var fullTableCheck = sessionSource.IndexOf("GingerBatchPermit.VerifyReceipt(", receiptCheck, StringComparison.Ordinal);
        Check(receiptCheck >= 0 && fullTableCheck > receiptCheck && callback > fullTableCheck &&
            !sessionSource[callback..].Contains("ObserveAsync(", StringComparison.Ordinal),
            "The verified writer outcome must depend on both receipt tables and not on a later cursor read");
        Console.WriteLine($"Ginger batch: {_checks} checks PASS; pure flow/real receipt validation, temporary files only, no UI/model/driver.");
    }

    private static async Task CheckContinuation()
    {
        using var s = new Scenario(3, 1);
        var before = s.Row(2);
        var candidate = before.Item.Candidates.Single();
        var receipt = s.WriteReceipt(before, candidate);
        GingerBatchPermit.VerifyReceipt(before, candidate, receipt, "100.00");
        await Reject(() => GingerBatchPermit.VerifyReceipt(before, candidate, receipt, "different"),
            "receipt disagrees with source price");

        var afterPath = Path.Combine(receipt, "after.json");
        var after = JsonNode.Parse(File.ReadAllText(afterPath))!.AsArray();
        foreach (var position in new[] { 2, 3 })
        {
            var fresh = s.Row(position);
            fresh = fresh with { Item = fresh.Item with { Linked = position == before.Item.Position } };
            foreach (var r in after) r!["Selected"] = false;
            after[position - 1]!["Selected"] = true;
            File.WriteAllText(afterPath, after.ToJsonString());
            Directory.CreateDirectory(fresh.ObservationDirectory);
            var path = Path.Combine(fresh.ObservationDirectory, "before.json");
            var observation = new JsonObject { ["process_id"] = fresh.ProcessId, ["rows"] = after.DeepClone() };
            File.WriteAllText(path, observation.ToJsonString());
            var link = position == before.Item.Position ? candidate : "<не указано>";
            GingerBatchPermit.RequireContinuation(before, receipt, fresh, "100.00", link);
            await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt, fresh, "wrong", link), "changed fresh source price");
            await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt, fresh, "100.00", "wrong"), "changed fresh source link");
            await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt,
                fresh with { Item = fresh.Item with { Title = "Other" } }), "changed fresh source title");
            await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt,
                fresh with { Item = fresh.Item with { Linked = !fresh.Item.Linked } }), "changed fresh link state");
            if (position == 2) continue;

            var wrongBase = s.Row(1);
            await Reject(() => GingerBatchPermit.RequireContinuation(wrongBase, receipt, fresh), "jump across two positions");
            await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt, s.Row(1)), "backwards navigation");
            foreach (var (field, replacement) in new (string, JsonNode)[] { ("ObservedRowPosition", 2),
                ("TableHandle", 93), ("DocumentNumber", "other"), ("Supplier", "other"),
                ("Title", "other"), ("PriceText", "other"), ("LinkedProductText", "other") })
            {
                var corrupted = observation.DeepClone();
                corrupted["rows"]![0]!["Observation"]![field] = replacement;
                File.WriteAllText(path, corrupted.ToJsonString());
                await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt, fresh), "fresh other row: " + field);
            }
            foreach (var changed in new[] { "process", "short", "extra selected", "no selected" })
            {
                var corrupted = observation.DeepClone();
                if (changed == "process") corrupted["process_id"] = 91;
                if (changed == "short") corrupted["rows"]!.AsArray().RemoveAt(0);
                if (changed == "extra selected") corrupted["rows"]![0]!["Selected"] = true;
                if (changed == "no selected") corrupted["rows"]![position - 1]!["Selected"] = false;
                File.WriteAllText(path, corrupted.ToJsonString());
                await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt, fresh), "fresh " + changed);
            }
            File.WriteAllText(path, observation.ToJsonString().Insert(1, "\"process_id\":17,"));
            await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt, fresh), "duplicate observation field");
            File.WriteAllText(path, observation.ToJsonString());
            after[0]!["Selected"] = true;
            File.WriteAllText(afterPath, after.ToJsonString());
            await Reject(() => GingerBatchPermit.RequireContinuation(before, receipt, fresh), "extra writer selection");
        }
    }

    private sealed class Scenario(int count, int limit, int start = 1, bool control = false) : IDisposable
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "BabyAI-Batch-" + Guid.NewGuid().ToString("N"));
        internal DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
        internal readonly HashSet<int> Linked = [], Empty = [], Manual = [];
        internal readonly List<string> Events = [];
        internal readonly List<GingerChatStage> Stages = [];
        internal readonly List<string> Reports = [];
        internal int Matches, Nexts, Defers;
        internal GingerBatchPermit? Permit;
        internal bool CallbackRecords = true, CompareFails;
        internal string? LastReceipt, MatchChange, Corruption, FailSave;
        internal Action? AfterVerified;
        internal GingerChatScanRow Row(int position) => new(new("Supplier", "Doc", position, "Product " + position,
            Linked.Contains(position), Empty.Contains(position) ? [] : ["Candidate " + position]), count, 17, 23,
            Path.Combine(Root, "observation-" + position));
        internal GingerBatchPermit Authorize()
        {
            Permit = GingerBatchPermit.Create(Path.Combine(Root, "permit"), "chat", "run", Row(start), limit, Now.AddHours(1), () => Now, control);
            if (FailSave == "reserve") Directory.CreateDirectory(Path.Combine(Permit.DirectoryPath, "attempt-0001.json"));
            return Permit;
        }
        internal Task<GingerChatScanResult> Run(CancellationToken token = default, bool preview = false)
            => new GingerChatScanFlow(_ => Task.FromResult(Row(start)), (row, _) => Task.FromResult(row),
                (row, _) =>
                {
                    Nexts++; Events.Add("next:" + row.Item.Position);
                    Check(row.Item.Position < count, "Wrapped navigation");
                    Check(row.Item.Linked || File.Exists(Path.Combine(Root, "deferred-" + row.Item.Position)), "Next before durable deferral");
                    if (row.Item.Linked && !Linked.Contains(row.Item.Position))
                        Check(Permit!.VerifiedCount > 0, "Next before verified record");
                    return Task.FromResult(Row(row.Item.Position + 1));
                }, (row, _) =>
                {
                    Defers++; Directory.CreateDirectory(Root);
                    File.WriteAllText(Path.Combine(Root, "deferred-" + row.Item.Position), row.Item.Title);
                    return Task.CompletedTask;
                }, (item, _) =>
                {
                    if (CompareFails) throw new InvalidDataException("invalid model answer");
                    return Task.FromResult(new GingerChatComparison("Complete proposal", Manual.Contains(item.Position) ? null : item.Candidates[0]));
                }, (stage, text) => { Stages.Add(stage); Reports.Add(text); }, preview ? null : new(_ => Authorize(), Match)).RunAsync(token);

        private Task<GingerChatBatchMatchResult> Match(GingerChatScanRow row, string candidate, CancellationToken _)
        {
            Matches++; Events.Add("match:" + row.Item.Position);
            if (MatchChange == "input") throw new IOException("writer input outcome unknown");
            LastReceipt = WriteReceipt(row, candidate);
            if (FailSave == "verified") Directory.CreateDirectory(Path.Combine(Permit!.DirectoryPath, "verified-0001.json"));
            if (CallbackRecords) Permit!.RecordVerified(row, candidate, LastReceipt);
            AfterVerified?.Invoke();
            var after = row with { Item = row.Item with { Linked = true } };
            after = MatchChange switch
            {
                "position" => after with { Item = after.Item with { Position = 2 } },
                "document" => after with { Item = after.Item with { Document = "Other" } },
                "count" => after with { Count = count + 1 },
                "linked" => after with { Item = after.Item with { Linked = false } }, _ => after
            };
            return Task.FromResult(new GingerChatBatchMatchResult(after, MatchChange == "candidate" ? "Wrong" : candidate, LastReceipt));
        }

        internal string WriteReceipt(GingerChatScanRow row, string candidate)
        {
            var directory = Path.Combine(Root, "receipt-" + row.Item.Position); Directory.CreateDirectory(directory);
            var oldRows = new JsonArray();
            for (var i = 1; i <= count; i++) oldRows.Add(new JsonObject
            {
                ["Selected"] = i == row.Item.Position, ["Observation"] = new JsonObject
                {
                    ["TableHandle"] = row.TableHandle, ["ObservedRowPosition"] = i,
                    ["DocumentNumber"] = row.Item.Document, ["Supplier"] = row.Item.Supplier,
                    ["Title"] = "Product " + i, ["PriceText"] = "100.00",
                    ["LinkedProductText"] = Linked.Contains(i) ? "Existing " + i : "<не указано>"
                }
            });
            var newRows = (JsonArray)oldRows.DeepClone();
            newRows[row.Item.Position - 1]!["Observation"]!["LinkedProductText"] = candidate;
            var before = new JsonObject { ["process_id"] = row.ProcessId, ["rows"] = oldRows,
                ["context"] = new JsonObject { ["Products"] = new JsonObject {
                    ["Candidates"] = new JsonArray(row.Item.Candidates.Select(c => (JsonNode)new JsonObject { ["Title"] = c }).ToArray()) } } };
            var result = new JsonObject { ["status"] = "matched_verified", ["source_position"] = row.Item.Position,
                ["candidate"] = candidate, ["verified_in_ginger"] = true, ["document_closed"] = false };
            switch (Corruption)
            {
                case "status": result["status"] = "reserved_no_retry"; break;
                case "extra": result["automatic"] = true; break;
                case "candidate": result["candidate"] = "Wrong"; break;
                case "position": result["source_position"] = 2; break;
                case "closed": result["document_closed"] = true; break;
                case "verified": result["verified_in_ginger"] = "true"; break;
                case "other_link": newRows[1]!["Observation"]!["LinkedProductText"] = "Wrong"; break;
                case "source": newRows[0]!["Observation"]!["Title"] = "Wrong"; break;
                case "price": newRows[0]!["Observation"]!["PriceText"] = "2"; break;
                case "supplier": oldRows[1]!["Observation"]!["Supplier"] = "Other"; break;
                case "selected": oldRows[1]!["Selected"] = true; break;
                case "candidates": before["context"]!["Products"]!["Candidates"]![0]!["Title"] = "Wrong"; break;
                case "table_count": newRows.RemoveAt(1); break;
                case "process": before["process_id"] = 99; break;
            }
            File.WriteAllText(Path.Combine(directory, "before.json"), before.ToJsonString());
            if (Corruption != "missing_after") File.WriteAllText(Path.Combine(directory, "after.json"),
                (count == 1 ? newRows[0]! : newRows).ToJsonString());
            var resultText = result.ToJsonString();
            if (Corruption == "duplicate") resultText = resultText.Insert(1, "\"candidate\":\"wrong\",");
            File.WriteAllText(Path.Combine(directory, "result.json"), resultText, new System.Text.UTF8Encoding(true));
            return directory;
        }
        public void Dispose()
        {
            var full = Path.GetFullPath(Root);
            Check(Path.GetDirectoryName(full) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
                Path.GetFileName(full).StartsWith("BabyAI-Batch-", StringComparison.Ordinal), "Unsafe cleanup path");
            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        }
    }
}

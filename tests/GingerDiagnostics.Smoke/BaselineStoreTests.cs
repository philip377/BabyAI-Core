using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BabyAI.Desktop;

internal static class BaselineStoreTests
{
    private sealed class Attempt : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("unix-baseline-test-");
        internal readonly GingerBaselineOwner Owner;
        internal readonly GingerBaselineStore Store;
        internal Func<GingerBaselineOwner?> Inspect;
        internal int Reads;
        internal Guid Session;
        internal string Root => root.FullName;
        internal string Folder => Path.Combine(Root, Session.ToString("N"));
        internal string Before => Path.Combine(Folder, "before.json");
        internal string Baseline => Path.Combine(Folder, "baseline.json");
        internal string Bounds => Path.Combine(Root, "bounds.local.json");
        internal string Stop => Path.Combine(Root, "STOP");

        internal Attempt(int total = 2)
        {
            Owner = new(7, 9_000_000_001, 41, 42, "00001", "Тестовый поставщик", total);
            Inspect = () => Owner;
            Store = Reopen();
        }

        internal GingerBaselineStore Reopen() => new(Root, Owner, () => Inspect());

        internal byte[] Read(Guid session)
        {
            Reads++;
            Session = session;
            var rows = Enumerable.Range(1, Owner.Total).Select(i => new
            {
                Observation = new
                {
                    Owner.TableHandle, ObservedRowPosition = i, DocumentNumber = Owner.Document, Owner.Supplier,
                    Title = $"Товар «{i}»", PriceText = $"{i},00", LinkedProductText = $"Связь {i}",
                    IdentityVerified = false, CanMatch = false
                },
                Selected = i == (Owner.Total == 2 ? 2 : 1)
            }).ToArray();
            return JsonSerializer.SerializeToUtf8Bytes(new
            {
                sessionId = session.ToString("N"), processId = Owner.ProcessId, started = Owner.Started,
                mainHandle = Owner.MainHandle,
                snapshot = new { Rows = rows, Source = rows.Single(r => r.Selected).Observation, CanMatch = false, CanWrite = false }
            });
        }

        public void Dispose() => root.Delete(true);
    }

    internal static void Run()
    {
        foreach (var total in new[] { 1, 2, 500 }) RoundTrip(total);
        InvalidSnapshots();
        InterruptedAttempts();
        PublicationGuards();
        ReadbackGuards();
        LateChanges();
        if (OperatingSystem.IsWindows()) DriverPackets();
        Console.WriteLine("PASS: baseline format, single-use attempts, owner and STOP checks, incomplete or altered files");
    }

    private static void DriverPackets()
    {
        foreach (var system in new[] { "System32", "SysWOW64" })
        {
            using (var host = new Attempt())
            {
                var expected = new GingerBaselineOwner(5, 123, 42, 43, "500", "Тест 🌸", 500);
                var sink = new GingerBaselineStore(host.Root, expected, () => expected);
                sink.Publish(id => GingerBaselineHost.RunAsync(
                    new GingerBaselineRequest(id, host.Root, expected, DateTime.UtcNow.AddSeconds(60).Ticks),
                    system == "SysWOW64", TimeSpan.FromSeconds(60), default).GetAwaiter().GetResult());
                var (before, baseline) = sink.ReadVerified();
                var actual = before.GetProperty("rows");
                if (actual.GetArrayLength() != 500 ||
                    !JsonElement.DeepEquals(actual[250].GetProperty("Observation"), baseline.GetProperty("source")) ||
                    actual.EnumerateArray().Where((row, i) =>
                        row.GetProperty("Observation").GetProperty("Title").GetString() != $"Тест 🌸-{i + 1}").Any())
                    throw new Exception("Isolated host changed the snapshot");
                Console.WriteLine($"PASS: {system} verified host to store, 500 fixture rows and selected row 251");
            }
            using var a = new Attempt();
            var owner = new GingerBaselineOwner(5, DateTime.FromFileTimeUtc(123).Ticks, 1, 2, "1", "S", 500);
            var store = new GingerBaselineStore(a.Root, owner, () => owner);
            byte[] RunDriver(Attempt attempt, Guid id, bool revokeTab)
            {
                attempt.Session = id;
                var start = BaselineInputTests.Child(system, revokeTab ? "Switch" : "Read");
                var request = new GingerBaselineRequest(id, attempt.Root, owner, DateTime.UtcNow.AddSeconds(90).Ticks);
                return GingerDiagnostics.RunBaselineAsync(start, TimeSpan.FromSeconds(90), CancellationToken.None, request)
                    .GetAwaiter().GetResult();
            }
            store.Publish(id => RunDriver(a, id, false));
            var verified = store.ReadVerified();
            var rows = verified.Before.GetProperty("rows");
            if (rows.GetArrayLength() != 500 ||
                !JsonElement.DeepEquals(rows[0].GetProperty("Observation"), verified.Baseline.GetProperty("source")) ||
                rows[1].GetProperty("Observation").GetProperty("Title").GetString() != "Тест № 2 — ё 🌸" ||
                rows[499].GetProperty("Observation").GetProperty("Title").GetString() != "item-500")
                throw new Exception("Synthetic driver snapshot format changed");
            Console.WriteLine($"PASS: {system} synthetic driver to disk and back, 500 rows");

            using var interrupted = new Attempt();
            var blocked = new GingerBaselineStore(interrupted.Root, owner, () => owner);
            try
            {
                blocked.Publish(id => RunDriver(interrupted, id, true));
                throw new Exception("Published after a tab switch");
            }
            catch (InvalidDataException) { }
            if (!File.Exists(Path.Combine(interrupted.Root, "bounds.pending")) ||
                !File.Exists(Path.Combine(interrupted.Folder, "reader.lock")) ||
                File.Exists(interrupted.Bounds) || File.Exists(interrupted.Before) || File.Exists(interrupted.Baseline))
                throw new Exception("Unexpected files after a tab switch");
            Refuse("switched tab", () => blocked.ReadVerified());
            Console.WriteLine($"PASS: {system} switched tab interrupts driver without publishing files");
        }
    }

    private static void Refuse(string scenario, Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (IOException) { return; }
        throw new Exception("Unsafe baseline accepted: " + scenario);
    }

    private static void RoundTrip(int total)
    {
        using var a = new Attempt(total);
        byte[] input = [];
        a.Store.Publish(id => input = a.Read(id));
        using var data = JsonDocument.Parse(input);
        var snapshot = data.RootElement.GetProperty("snapshot");
        var expectedBefore = JsonSerializer.SerializeToElement(new
        {
            process_id = a.Owner.ProcessId, rows = snapshot.GetProperty("Rows")
        });
        var expectedBaseline = JsonSerializer.SerializeToElement(new
        {
            process_id = a.Owner.ProcessId, directory = a.Folder, source = snapshot.GetProperty("Source"), row_count = total
        });
        using var before = JsonDocument.Parse(File.ReadAllBytes(a.Before));
        using var baseline = JsonDocument.Parse(File.ReadAllBytes(a.Baseline));
        using var bounds = JsonDocument.Parse(File.ReadAllBytes(a.Bounds));
        var b = bounds.RootElement;
        var verified = a.Store.ReadVerified();
        if (a.Session == Guid.Empty || a.Reads != 1 ||
            !JsonElement.DeepEquals(expectedBefore, before.RootElement) ||
            !JsonElement.DeepEquals(expectedBaseline, baseline.RootElement) ||
            !JsonElement.DeepEquals(expectedBefore, verified.Before) ||
            !JsonElement.DeepEquals(expectedBaseline, verified.Baseline) ||
            b.GetProperty("processId").GetInt32() != a.Owner.ProcessId ||
            b.GetProperty("tableHandle").GetInt64() != a.Owner.TableHandle ||
            b.GetProperty("started").GetInt64() != a.Owner.Started ||
            b.GetProperty("mainHandle").GetInt64() != a.Owner.MainHandle ||
            b.GetProperty("document").GetString() != a.Owner.Document ||
            b.GetProperty("supplier").GetString() != a.Owner.Supplier ||
            b.GetProperty("folder").GetString() != a.Session.ToString("N") || b.GetProperty("total").GetInt32() != total ||
            b.GetProperty("initialPosition").GetInt32() != (total == 2 ? 2 : 1))
            throw new Exception($"Baseline round trip changed the {total}-row fixture");

        var original = File.ReadAllBytes(a.Bounds);
        Refuse("second publication", () => a.Store.Publish(a.Read));
        Refuse("reuse of committed root", () => a.Reopen().Publish(a.Read));
        if (a.Reads != 1 || !original.SequenceEqual(File.ReadAllBytes(a.Bounds)))
            throw new Exception("Repeated publication read again or replaced committed bounds");
    }

    private static void InvalidSnapshots()
    {
        void Reject(string scenario, Func<byte[], byte[]> corrupt)
        {
            using var a = new Attempt();
            Refuse(scenario, () => a.Store.Publish(id => corrupt(a.Read(id))));
            if (a.Reads != 1 || File.Exists(a.Bounds)) throw new Exception("Unexpected publication state: " + scenario);
        }
        void Mutate(string scenario, Action<JsonNode, JsonNode, JsonNode> change) => Reject(scenario, bytes =>
        {
            var data = JsonNode.Parse(bytes)!;
            var snapshot = data["snapshot"]!;
            change(data, snapshot, snapshot["Rows"]!);
            return JsonSerializer.SerializeToUtf8Bytes(data);
        });
        Mutate("stale session", (d, _, _) => d["sessionId"] = Guid.NewGuid().ToString("N"));
        Mutate("process", (d, _, _) => d["processId"] = 8);
        Mutate("process start", (d, _, _) => d["started"] = 9_000_000_002);
        Mutate("window", (d, _, _) => d["mainHandle"] = 43);
        Mutate("count", (_, _, r) => r.AsArray().RemoveAt(1));
        Mutate("table", (_, _, r) => r[0]!["Observation"]!["TableHandle"] = 43);
        Mutate("document", (_, _, r) => r[0]!["Observation"]!["DocumentNumber"] = "1");
        Mutate("supplier", (_, _, r) => r[0]!["Observation"]!["Supplier"] = "Другой");
        Mutate("position", (_, _, r) => r[0]!["Observation"]!["ObservedRowPosition"] = 2);
        Mutate("no selection", (_, _, r) => r[1]!["Selected"] = false);
        Mutate("two selections", (_, _, r) => r[0]!["Selected"] = true);
        Mutate("string selection", (_, _, r) => r[0]!["Selected"] = "false");
        Mutate("source mismatch", (_, s, _) => s["Source"]!["Title"] = "Замена");
        Mutate("match", (_, s, _) => s["CanMatch"] = true);
        Mutate("missing write flag", (_, s, _) => s.AsObject().Remove("CanWrite"));
        Mutate("numeric write flag", (_, s, _) => s["CanWrite"] = 0);
        Mutate("verified identity", (_, _, r) => r[0]!["Observation"]!["IdentityVerified"] = true);
        Mutate("row match", (_, _, r) => r[0]!["Observation"]!["CanMatch"] = true);
        Mutate("live target", (_, _, r) => r[0]!["Target"] = new JsonObject());
        Mutate("null row", (_, _, r) => r[0] = null);
        Mutate("null observation", (_, _, r) => r[0]!["Observation"] = null);
        Mutate("null rows", (_, s, _) => s["Rows"] = null);
        Mutate("oversized title", (_, _, r) => r[0]!["Observation"]!["Title"] = new string('x', 513));
        Mutate("blank price", (_, _, r) => r[0]!["Observation"]!["PriceText"] = " ");
        Reject("oversized packet", bytes =>
        {
            var large = new byte[16_000_001];
            bytes.CopyTo(large, 0);
            large.AsSpan(bytes.Length).Fill((byte)' ');
            return large;
        });
        Reject("duplicate key", bytes => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes)
            .Replace("\"Selected\":false", "\"Selected\":true,\"Selected\":false")));
        Reject("truncated input", bytes => bytes[..^1]);
    }

    private static void InterruptedAttempts()
    {
        using (var active = new Attempt())
        {
            active.Store.Publish(id =>
            {
                Refuse("uncommitted snapshot", () => active.Store.ReadVerified());
                Refuse("concurrent controller", () => active.Reopen().Publish(active.Read));
                return active.Read(id);
            });
            if (active.Reads != 1) throw new Exception("More than one read entered the same session");
            active.Store.ReadVerified();
        }
        using var a = new Attempt();
        Refuse("interrupted read", () => a.Store.Publish(id =>
        {
            a.Read(id);
            throw new IOException("Synthetic interruption");
        }));
        Refuse("repeated interrupted read", () => a.Store.Publish(a.Read));
        Refuse("reopened interrupted attempt", () => a.Reopen().Publish(a.Read));
        Refuse("uncommitted read", () => a.Store.ReadVerified());
        if (a.Reads != 1 || File.Exists(a.Bounds)) throw new Exception("Interrupted attempt was reused");

        using var stale = new Attempt();
        var old = Path.Combine(stale.Root, "old.txt");
        File.WriteAllText(old, "old");
        Refuse("nonempty root", () => stale.Store.Publish(stale.Read));
        if (stale.Reads != 0 || File.ReadAllText(old) != "old") throw new Exception("Stale root was reused");
    }

    private static void PublicationGuards()
    {
        using (var a = new Attempt())
        {
            File.WriteAllText(a.Stop, "");
            Refuse("STOP before read", () => a.Store.Publish(a.Read));
            if (a.Reads != 0 || File.Exists(a.Bounds)) throw new Exception("STOP allowed a read");
        }
        using (var a = new Attempt())
        {
            a.Inspect = () => null;
            Refuse("owner unavailable", () => a.Store.Publish(a.Read));
            if (a.Reads != 0 || File.Exists(a.Bounds)) throw new Exception("Missing owner allowed a read");
        }
        using (var a = new Attempt())
        {
            Refuse("STOP during read", () => a.Store.Publish(id =>
            {
                File.WriteAllText(a.Stop, "");
                return a.Read(id);
            }));
            if (a.Reads != 1 || File.Exists(a.Bounds)) throw new Exception("STOP failed during read");
        }
        foreach (var stage in new[] { "owner after read", "owner before commit", "STOP", "collision" })
        {
            using var a = new Attempt();
            var triggered = false;
            a.Inspect = () =>
            {
                if (a.Reads == 0) return a.Owner;
                var ready = File.Exists(a.Before) && File.Exists(a.Baseline);
                var beforeCommit = stage != "owner after read";
                if (ready != beforeCommit) return a.Owner;
                if (File.Exists(a.Bounds)) throw new Exception("Bounds were published before the final guard");
                triggered = true;
                if (stage == "STOP") File.WriteAllText(a.Stop, "");
                else if (stage == "collision") File.WriteAllText(a.Bounds, "existing");
                else return a.Owner with { Started = a.Owner.Started + 1 };
                return a.Owner;
            };
            Refuse(stage, () => a.Store.Publish(a.Read));
            if (!triggered || (stage == "collision" ? File.ReadAllText(a.Bounds) != "existing" : File.Exists(a.Bounds)))
                throw new Exception("Publication guard failed: " + stage);
        }
    }

    private static void ReadbackGuards()
    {
        void Reject(string scenario, Action<Attempt> change)
        {
            using var a = new Attempt();
            a.Store.Publish(a.Read);
            change(a);
            Refuse(scenario, () => a.Store.ReadVerified());
        }
        Reject("STOP after commit", a => File.WriteAllText(a.Stop, ""));
        Reject("changed owner", a => a.Inspect = () => a.Owner with { MainHandle = 43 });
        Reject("missing bounds", a => File.Delete(a.Bounds));
        Reject("missing before", a => File.Delete(a.Before));
        Reject("missing baseline", a => File.Delete(a.Baseline));
        Reject("partial bounds", a => File.WriteAllText(a.Bounds, "{"));
        Reject("partial before", a => File.WriteAllText(a.Before, "["));
        Reject("partial baseline", a => File.WriteAllText(a.Baseline, "{"));
        static void Edit(string path, Action<JsonNode> change)
        {
            var data = JsonNode.Parse(File.ReadAllBytes(path))!;
            change(data);
            File.WriteAllText(path, data.ToJsonString());
        }
        Reject("altered unselected row", a => Edit(a.Before, d => d["rows"]![0]!["Observation"]!["Title"] = "Замена"));
        Reject("altered source", a => Edit(a.Baseline, d => d["source"]!["Title"] = "Замена"));
        Reject("stale position", a => Edit(a.Bounds, d => d["initialPosition"] = 1));
        Reject("stale folder", a => Edit(a.Bounds, d => d["folder"] = Guid.NewGuid().ToString("N")));
        Reject("oversized table file", a =>
        {
            using var stream = File.OpenWrite(a.Before);
            stream.SetLength(16_000_001);
        });
    }

    private static void LateChanges()
    {
        using (var a = new Attempt())
        {
            a.Inspect = () =>
            {
                if (File.Exists(a.Bounds)) File.WriteAllText(a.Stop, "");
                return a.Owner;
            };
            Refuse("STOP during rename", () => a.Store.Publish(a.Read));
            if (!File.Exists(a.Stop)) throw new Exception("Post-rename guard never ran");
            // Only our disposable synthetic root. A stale marker is never a receipt.
            a.Inspect = () => a.Owner;
            File.Delete(a.Stop);
            Refuse("late stop latched", () => a.Store.ReadVerified());
            Refuse("no receipt on reopen", () => a.Reopen().ReadVerified());
            Refuse("no repeat after rename", () => a.Reopen().Publish(a.Read));
            if (a.Reads != 1) throw new Exception("Late stop led to a new scan");
        }
        using (var a = new Attempt())
        {
            a.Store.Publish(a.Read);
            int calls = 0;
            a.Inspect = () => ++calls == 2 ? a.Owner with { Supplier = "Другой" } : a.Owner;
            Refuse("owner changed during verification", () => a.Store.ReadVerified());
            a.Inspect = () => a.Owner;
            Refuse("owner change latched", () => a.Store.ReadVerified());
        }
        if (!OperatingSystem.IsWindows()) return;
        foreach (var name in new[] { "before", "baseline", "bounds" })
        {
            using var a = new Attempt();
            a.Store.Publish(a.Read);
            int calls = 0;
            a.Inspect = () =>
            {
                if (++calls == 2)
                    File.WriteAllText(name == "before" ? a.Before : name == "baseline" ? a.Baseline : a.Bounds, "{}");
                return a.Owner;
            };
            Refuse("replacement during verification: " + name, () => a.Store.ReadVerified());
            if (calls != 2) throw new Exception("Missing readback guard");
        }
    }
}

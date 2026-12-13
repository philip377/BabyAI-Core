using System.Text.Json;
using System.Text.Json.Nodes;
using BabyAI.Desktop;

internal static class SavedCandidatesTests
{
    internal static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "unix-snapshot-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "20260101-010203-" + Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var row = new GingerDeferredRow("test", "chat", "Synthetic", "DOC", 1, "Example 50ml", "", directory, DateTimeOffset.UtcNow);
            var source = new { TableHandle = 45, ObservedRowPosition = 1, DocumentNumber = row.Document,
                Supplier = row.Supplier, Title = row.Title, PriceText = "1", LinkedProductText = "<не указано>" };
            const int count = 17;
            var titles = Enumerable.Range(1, count).Select(i => i >= 16 ? "Same title" : $"Example {i}").ToArray();
            var data = titles.Select((title, i) => new { ObservedPosition = i + 1, Title = title }).ToArray();
            var table = JsonSerializer.SerializeToNode(new { process_id = 12, saved_candidate_count = count,
                rows = new[] { new { Selected = true, Observation = source } } })!.AsObject();
            var context = JsonSerializer.SerializeToNode(new { QueryWordsMatchSource = true,
                SearchWords = new { Source = source }, Products = new { Source = source, Candidates = data } })!.AsObject();
            void Save(string name, JsonObject value) => File.WriteAllText(Path.Combine(directory, name + ".json"), value.ToJsonString());
            void Refuse(Action read)
            {
                try { read(); } catch (InvalidDataException) { return; }
                throw new Exception("Incomplete or unrelated snapshot was displayed.");
            }
            Save("before", table);
            Save("search-context", context);
            if (!GingerSavedCandidates.Read(row, root).SequenceEqual(titles)) throw new Exception("Lost snapshot rows or indices.");
            Refuse(() => GingerSavedCandidates.Read(row with { Document = "Other" }, root));
            Refuse(() => GingerSavedCandidates.Read(row with { Position = 2 }, root));
            Refuse(() => GingerSavedCandidates.Read(row with { ObservationDirectory = root }, root));
            foreach (var mutate in new Action<JsonObject>[]
            {
                o => o["Products"]!["Candidates"]!.AsArray().RemoveAt(count - 1),
                o => o["Products"]!["Candidates"]![5]!["ObservedPosition"] = 7,
                o => o["SearchWords"]!["Source"]!["DocumentNumber"] = "Other",
                o => o["Products"]!["Source"]!["Title"] = "Other",
                o => o["QueryWordsMatchSource"] = false
            })
            {
                var invalid = context.DeepClone().AsObject();
                mutate(invalid);
                Save("search-context", invalid);
                Refuse(() => GingerSavedCandidates.Read(row, root));
            }
            Save("search-context", context);
            table.Remove("saved_candidate_count");
            Save("before", table);
            Refuse(() => GingerSavedCandidates.Read(row, root));
            var id = Guid.NewGuid().ToString("N");
            var decision = JsonSerializer.SerializeToNode(new { chat_id = row.ChatId, observation_directory = directory,
                request = new { request_id = id, supplier = row.Supplier, source = row.Title, candidate_count = count } })!.AsObject();
            Save("search-decision-" + id, decision);
            if (!GingerSavedCandidates.Read(row, root).SequenceEqual(titles)) throw new Exception("Legacy count lost.");
            decision["request"]!["candidate_count"] = 5;
            Save("search-decision-" + id, decision);
            Refuse(() => GingerSavedCandidates.Read(row, root));

            var volumes = JsonSerializer.SerializeToNode(new { ok = true, command = "ginger.snapshot.volumes",
                can_match = false, source = row.Title, candidates = titles.Select((t, i) => new {
                    position = i + 1, candidate = t, volume = i == 16 ? "unknown" : "match" }) })!;
            var display = GingerSavedCandidates.Format(row.Title, titles, JsonSerializer.SerializeToElement(volumes));
            if (!display.Contains("17. Same title\nОбъём не определён.") || !display.Contains("16. Same title\nОбъём совпадает."))
                throw new Exception("Duplicate title or unknown result hidden.");
            var names = JsonSerializer.SerializeToNode(new { ok = true, command = "ginger.snapshot.compare", request_id = id, inconsistent_source = false,
                can_match = false, source = row.Title, candidates = titles.Select((t, i) => new {
                    position = i + 1, candidate = t, identity = i == 16 ? "unknown" : i == 0 ? "match" : "conflict", reason = "Обоснование", marking_note = "",
                    physical = i == 0 ? new { concentration = "match", tester = "match", variant = "match" } : null }) })!;
            var volumeReport = JsonSerializer.SerializeToElement(volumes);
            string Render(JsonNode n) => GingerSavedCandidates.Format(row.Title, titles, volumeReport, JsonSerializer.SerializeToElement(n), id);
            if (!Render(names).Contains("17. Same title\nОбъём не определён.\nНазвание не определено. Обоснование"))
                throw new Exception("An unresolved duplicate was hidden in the name report.");
            if (!Render(names).Contains("Однозначная пара не подтверждена.")) throw new Exception("An unresolved alternative disappeared.");
            var clear = names.DeepClone();
            clear["candidates"]![16]!["identity"] = "conflict";
            if (!Render(clear).Contains("один вариант совпал по всем пяти")) throw new Exception("Full five-attribute agreement missing.");
            var multiple = clear.DeepClone();
            multiple["candidates"]![15]!["identity"] = "match";
            multiple["candidates"]![15]!["physical"] = clear["candidates"]![0]!["physical"]!.DeepClone();
            if (!Render(multiple).Contains("несколько вариантов: 2")) throw new Exception("Second compatible row lost.");
            clear["candidates"]![0]!["physical"]!["tester"] = "conflict";
            if (!Render(clear).Contains("Совпадений по всем пяти признакам в снимке нет.")) throw new Exception("Tester conflict hidden.");
            foreach (var corrupt in new Action<JsonNode>[] {
                n => n["request_id"] = Guid.NewGuid().ToString("N"), n => n["source"] = "Another row",
                n => n["can_match"] = true, n => n["inconsistent_source"] = true, n => n["candidates"]!.AsArray().RemoveAt(0),
                n => n["candidates"]![16]!["position"] = 16, n => n["candidates"]![1]!["candidate"] = "Other",
                n => n["candidates"]![1]!["reason"] = "", n => n["candidates"]![1]!["identity"] = "choose",
                n => n["candidates"]![1]!["physical"] = new JsonObject(), n => n["candidates"]![0]!["physical"]!["tester"] = "choose"
            })
            {
                var invalid = names.DeepClone();
                corrupt(invalid);
                Refuse(() => Render(invalid));
            }
            volumes["candidates"]![16]!["position"] = 16;
            Refuse(() => GingerSavedCandidates.Format(row.Title, titles, JsonSerializer.SerializeToElement(volumes)));
        }
        finally { Directory.Delete(root, true); }
    }
}

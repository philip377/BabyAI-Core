using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

// Reads a completed local observation. It has no reference to a Ginger session or match gate.
internal static class GingerSavedCandidates
{
    internal static string[] Read(GingerDeferredRow row, string? sessionsRoot = null)
    {
        var root = Path.GetFullPath(sessionsRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BabyAI", "ginger-sessions"));
        var directory = Path.GetFullPath(row.ObservationDirectory);
        var relative = Path.GetRelativePath(root, directory).Split(Path.DirectorySeparatorChar);
        if (relative.Length != 2 || !Regex.IsMatch(relative[0], @"\A[0-9]{8}-[0-9]{6}-[a-fA-F0-9]{32}\z") ||
            !Guid.TryParseExact(relative[1], "N", out _)) throw Invalid();
        for (DirectoryInfo? parent = new(directory); parent != null; parent = parent.Parent)
            if ((parent.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw Invalid();
        using var beforeFile = ReadDocument(Path.Combine(directory, "before.json"), 16 * 1024 * 1024);
        using var panelFile = ReadDocument(Path.Combine(directory, "search-context.json"), 8 * 1024 * 1024);
        var before = beforeFile.RootElement;
        var context = panelFile.RootElement;
        var words = context.GetProperty("SearchWords");
        var products = context.GetProperty("Products");
        var source = products.GetProperty("Source");
        if (!context.GetProperty("QueryWordsMatchSource").GetBoolean() ||
            !JsonElement.DeepEquals(source, words.GetProperty("Source")) ||
            source.GetProperty("LinkedProductText").GetString() is not ("<не указано" or "<не указано>"))
            throw Invalid();
        var table = before.GetProperty("rows");
        GingerDeferredSelection.ValidateBeforeSelection(row, new(row.Supplier, row.Document, row.Position, row.Title, false, []),
            before, before.GetProperty("process_id").GetInt64(), source.GetProperty("TableHandle").GetInt64(), table.GetArrayLength());
        if (!JsonElement.DeepEquals(source, table[row.Position - 1].GetProperty("Observation"))) throw Invalid();

        var candidates = products.GetProperty("Candidates");
        var count = candidates.GetArrayLength();
        if (count > 256 || count != SavedCount(before, directory, row)) throw Invalid();
        var titles = new string[count];
        for (var index = 0; index < count; index++)
        {
            var candidate = candidates[index];
            var title = candidate.GetProperty("Title").GetString();
            if (candidate.GetProperty("ObservedPosition").GetInt32() != index + 1 ||
                string.IsNullOrWhiteSpace(title) || title.Length > 512 || title == "(null)") throw Invalid();
            titles[index] = title;
        }
        return titles;
    }

    private static int SavedCount(JsonElement before, string directory, GingerDeferredRow row)
    {
        if (before.TryGetProperty("saved_candidate_count", out var count)) return count.GetInt32();
        // Earlier versions stored the independently serialized count in the search request.
        var files = Directory.EnumerateFiles(directory, "search-decision-*.json").Take(2).ToArray();
        if (files.Length != 1) throw Invalid();
        using var decision = ReadDocument(files[0], 500_000);
        var report = decision.RootElement;
        var request = report.GetProperty("request");
        var id = request.GetProperty("request_id").GetString();
        if (!Guid.TryParseExact(id, "N", out _) || Path.GetFileName(files[0]) != $"search-decision-{id}.json" ||
            !string.Equals(report.GetProperty("observation_directory").GetString(), directory, StringComparison.OrdinalIgnoreCase) ||
            report.GetProperty("chat_id").GetString() != row.ChatId ||
            request.GetProperty("supplier").GetString() != row.Supplier || request.GetProperty("source").GetString() != row.Title)
            throw Invalid();
        return request.GetProperty("candidate_count").GetInt32();
    }

    private static JsonDocument ReadDocument(string path, int maxBytes)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) throw Invalid();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > maxBytes) throw Invalid();
        return JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 24, AllowDuplicateProperties = false });
    }

    internal static string Format(string source, string[] titles, JsonElement report,
        JsonElement? names = null, string? requestId = null)
    {
        if (report.GetProperty("command").GetString() != "ginger.snapshot.volumes" ||
            !report.GetProperty("ok").GetBoolean() || report.GetProperty("can_match").GetBoolean() ||
            report.GetProperty("source").GetString() != source) throw Invalid();
        var rows = report.GetProperty("candidates");
        if (rows.GetArrayLength() != titles.Length) throw Invalid();
        JsonElement? nameRows = null;
        var fullMatches = 0;
        var unresolved = 0;
        if (names is { } result)
        {
            if (!Guid.TryParseExact(requestId, "N", out _) ||
                result.GetProperty("command").GetString() != "ginger.snapshot.compare" ||
                !result.GetProperty("ok").GetBoolean() || result.GetProperty("can_match").GetBoolean() ||
                result.GetProperty("request_id").GetString() != requestId ||
                result.GetProperty("source").GetString() != source) throw Invalid();
            nameRows = result.GetProperty("candidates");
            if (nameRows.Value.GetArrayLength() != titles.Length) throw Invalid();
        }
        var text = new StringBuilder($"Кандидаты из сохранённого снимка · {titles.Length}\n" +
            (names.HasValue ? "Для совпавших названий дополнительно проверены концентрация, тестер и комплектация."
                            : "Проверен только объём одного флакона. Полное соответствие остаётся неопределённым."));
        var inconsistentSource = names is { } comparison && comparison.GetProperty("inconsistent_source").GetBoolean();
        if (inconsistentSource)
            text.Append("\nЧтения обозначений поставщика разошлись. Статус тестера и концентрация остались неопределёнными.");
        var summaryOffset = text.Length;
        for (var i = 0; i < titles.Length; i++)
        {
            var entry = rows[i];
            if (entry.GetProperty("position").GetInt32() != i + 1 ||
                entry.GetProperty("candidate").GetString() != titles[i]) throw Invalid();
            var volume = entry.GetProperty("volume").GetString();
            var status = volume switch
            {
                "match" => "совпадает", "conflict" => "различается", "unknown" => "не определён", _ => throw Invalid()
            };
            text.Append($"\n\n{i + 1}. {titles[i]}\nОбъём {status}.");
            if (nameRows is { } reviewed)
            {
                var name = reviewed[i];
                if (name.GetProperty("position").GetInt32() != i + 1 || name.GetProperty("candidate").GetString() != titles[i])
                    throw Invalid();
                var identity = name.GetProperty("identity").GetString();
                var verdict = identity switch
                {
                    "match" => "совпадает", "conflict" => "различается", "unknown" => "не определено", _ => throw Invalid()
                };
                var reason = name.GetProperty("reason").GetString();
                if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw Invalid();
                text.Append($"\nНазвание {verdict}. {reason}");
                var fields = name.GetProperty("physical");
                if (identity != "match")
                {
                    if (fields.ValueKind != JsonValueKind.Null) throw Invalid();
                    if (identity == "unknown") unresolved++;
                    continue;
                }
                if (fields.ValueKind != JsonValueKind.Object || fields.EnumerateObject().Count() != 3) throw Invalid();
                var values = new List<string?> { volume };
                foreach (var (key, label) in new[] { ("concentration", "Концентрация"), ("tester", "Статус тестера"), ("variant", "Версия и комплектация") })
                {
                    var value = fields.GetProperty(key).GetString();
                    if (inconsistentSource && key != "variant" && value != "unknown") throw Invalid();
                    var description = value switch
                    {
                        "match" => "совпадение", "conflict" => "различие", "unknown" => "не определено", _ => throw Invalid()
                    };
                    text.Append($"\n{label} — {description}.");
                    values.Add(value);
                }
                var note = name.GetProperty("marking_note").GetString();
                if (note is null || note.Length > 500) throw Invalid();
                if (note.Length > 0) text.Append("\n" + note);
                if (values.All(v => v == "match")) fullMatches++;
                else if (!values.Contains("conflict")) unresolved++;
            }
        }
        if (names.HasValue)
        {
            var outcome = unresolved > 0 ? $"Остались неразрешённые варианты: {unresolved}. Однозначная пара не подтверждена." :
                fullMatches switch
                {
                    0 => "Совпадений по всем пяти признакам в снимке нет.",
                    1 => "В снимке один вариант совпал по всем пяти признакам.",
                    _ => $"По всем пяти признакам подходят несколько вариантов: {fullMatches}."
                };
            text.Insert(summaryOffset, "\n" + outcome);
        }
        return text.ToString();
    }

    private static InvalidDataException Invalid() => new("Не удалось подтвердить принадлежность или полноту сохранённого списка.");
}

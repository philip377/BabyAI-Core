using System.Text.Json;

namespace BabyAI.Desktop;

internal sealed record GingerChatBatchExecution(Func<GingerChatScanRow, GingerBatchPermit> Authorize,
    Func<GingerChatScanRow, string, CancellationToken, Task<GingerChatBatchMatchResult>> Match);
internal sealed record GingerChatBatchMatchResult(GingerChatScanRow Row, string LinkedCandidate, string ReceiptDirectory);

// A fresh, explicit run only. Files are evidence, never permission to resume after restart.
// Reservations survive failures; only the writer's verified full-table receipt counts.
internal sealed class GingerBatchPermit
{
    private readonly object _sync = new();
    private readonly GingerChatScanRow _scope;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<int, (GingerChatScanRow Row, string Candidate, string Receipt)> _verified = [];
    private (GingerChatScanRow Row, string Candidate)? _pending;
    public string DirectoryPath { get; }
    public string ChatId { get; }
    public string RunId { get; }
    public int Limit { get; }
    public int? LastAllowedPosition { get; private init; }
    public DateTimeOffset ExpiresUtc { get; }
    public int VerifiedCount { get { lock (_sync) return _verified.Count; } }

    private GingerBatchPermit(string directory, string chatId, string runId, GingerChatScanRow row,
        int limit, DateTimeOffset expiresUtc, Func<DateTimeOffset> clock)
    {
        DirectoryPath = directory; ChatId = chatId; RunId = runId; Limit = limit;
        ExpiresUtc = expiresUtc; _clock = clock;
        _scope = row with { Item = row.Item with { Candidates = row.Item.Candidates.ToArray() } };
    }

    public static GingerBatchPermit Create(string directory, string chatId, string runId,
        GingerChatScanRow firstRow, int limit, DateTimeOffset expiresUtc, Func<DateTimeOffset>? clock = null,
        bool limitVisitedRows = false)
    {
        clock ??= () => DateTimeOffset.UtcNow;
        var now = clock();
        if (!Path.IsPathFullyQualified(directory) || string.IsNullOrWhiteSpace(chatId) || chatId.Length > 512 ||
            string.IsNullOrWhiteSpace(runId) || runId.Length > 128 || limit is < 1 or > 30 ||
            expiresUtc.Offset != TimeSpan.Zero || expiresUtc <= now || expiresUtc > now.AddHours(4))
            throw new InvalidDataException("Неполное или просроченное разрешение на проход Ginger.");
        ValidateRow(firstRow);
        directory = Path.GetFullPath(directory);
        RequireNoLinks(directory);
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new IOException("Разрешение этого запуска уже существует; повторное использование запрещено.");
        Directory.CreateDirectory(directory);
        var permit = new GingerBatchPermit(directory, chatId, runId, firstRow, limit, expiresUtc, clock)
        {
            LastAllowedPosition = limitVisitedRows ? firstRow.Item.Position + limit - 1 : null
        };
        permit.WriteNew("authorization.json", new { version = 1, chat_id = chatId, run_id = runId,
            created_utc = now, expires_utc = expiresUtc, limit, process_id = firstRow.ProcessId,
            table_handle = firstRow.TableHandle, row_count = firstRow.Count,
            supplier = firstRow.Item.Supplier, document = firstRow.Item.Document,
            start_position = firstRow.Item.Position, last_allowed_position = permit.LastAllowedPosition, automatic_resume = false });
        return permit;
    }

    public void RequireCurrent(string chatId, string runId, GingerChatScanRow row)
    {
        lock (_sync)
        {
            RequireScope(row);
            if (chatId != ChatId || runId != RunId || _clock() >= ExpiresUtc || _verified.Count >= Limit || _pending is not null)
                throw new InvalidOperationException("Разрешение прохода исчерпано, устарело или есть незавершённая попытка. Повтор запрещён.");
        }
    }

    public void Reserve(GingerChatScanRow row, string candidate)
    {
        lock (_sync)
        {
            RequireCurrent(ChatId, RunId, row);
            if (row.Item.Linked || row.SearchReview is not null || string.IsNullOrWhiteSpace(candidate) ||
                row.Item.Candidates.Count(value => value == candidate) != 1 || _verified.ContainsKey(row.Item.Position))
                throw new InvalidDataException("Нет новой единственной пары для разрешённого прохода.");
            var frozen = row with { Item = row.Item with { Candidates = row.Item.Candidates.ToArray() } };
            // Set memory first as well: a failed durable write must not permit a second attempt.
            _pending = (frozen, candidate);
            WriteNew($"attempt-{row.Item.Position:D4}.json", new { version = 1, run_id = RunId,
                status = "reserved_no_retry", position = row.Item.Position, source = row.Item.Title,
                candidate, observation_directory = row.ObservationDirectory, time_utc = _clock() });
        }
    }

    // Recheck authority for the one reserved writer invocation after its fresh
    // source read. This does not allow reserving/advancing any other row.
    public void RequireReserved(string chatId, string runId, GingerChatScanRow row, string candidate)
    {
        lock (_sync)
        {
            RequireScope(row);
            if (chatId != ChatId || runId != RunId || _clock() >= ExpiresUtc || _verified.Count >= Limit ||
                _pending is not { } pending || !SameRow(pending.Row, row) || pending.Candidate != candidate)
                throw new InvalidOperationException("Разрешение зарезервированной пары изменилось или истекло. Ввод запрещён.");
        }
    }

    public void RecordVerified(GingerChatScanRow row, string candidate, string receiptDirectory)
    {
        lock (_sync)
        {
            RequireScope(row);
            if (!Path.IsPathFullyQualified(receiptDirectory)) throw new InvalidDataException("Нет полного пути квитанции Ginger.");
            receiptDirectory = Path.GetFullPath(receiptDirectory);
            if (_verified.TryGetValue(row.Item.Position, out var saved))
            {
                if (SameRow(saved.Row, row) && saved.Candidate == candidate && saved.Receipt == receiptDirectory) return;
                throw new InvalidDataException("Повторная квитанция отличается от уже учтённой пары.");
            }
            if (_pending is not { } pending || !SameRow(pending.Row, row) || pending.Candidate != candidate)
                throw new InvalidDataException("Квитанция не относится к зарезервированной паре.");
            VerifyReceipt(row, candidate, receiptDirectory);
            // Do not test cancellation/deadline here: an already dispatched, verified write is a fact.
            WriteNew($"verified-{row.Item.Position:D4}.json", new { version = 1, run_id = RunId,
                status = "matched_verified", position = row.Item.Position, source = row.Item.Title,
                candidate, receipt_directory = receiptDirectory, time_utc = _clock() });
            _verified.Add(row.Item.Position, (pending.Row, candidate, receiptDirectory));
            _pending = null;
        }
    }

    private void RequireScope(GingerChatScanRow row)
    {
        ValidateRow(row);
        if (LastAllowedPosition is int last && (row.Item.Position < _scope.Item.Position || row.Item.Position > last))
            throw new InvalidDataException("Строка вне разрешённого контрольного диапазона.");
        if (row.ProcessId != _scope.ProcessId || row.TableHandle != _scope.TableHandle || row.Count != _scope.Count ||
            row.Item.Supplier != _scope.Item.Supplier || row.Item.Document != _scope.Item.Document)
            throw new InvalidDataException("Открыт другой прайс; разрешение на него не действует.");
    }

    private static bool SameRow(GingerChatScanRow first, GingerChatScanRow second) =>
        first.ProcessId == second.ProcessId && first.TableHandle == second.TableHandle && first.Count == second.Count &&
        first.Item.Supplier == second.Item.Supplier && first.Item.Document == second.Item.Document &&
        first.Item.Position == second.Item.Position && first.Item.Title == second.Item.Title &&
        first.ObservationDirectory == second.ObservationDirectory && first.Item.Linked == second.Item.Linked &&
        first.Item.Candidates.SequenceEqual(second.Item.Candidates, StringComparer.Ordinal);

    private static void ValidateRow(GingerChatScanRow row)
    {
        if (row.Count is < 1 or > 500 || row.Item.Position < 1 || row.Item.Position > row.Count ||
            row.ProcessId <= 0 || row.TableHandle <= 0 || string.IsNullOrWhiteSpace(row.Item.Supplier) ||
            string.IsNullOrWhiteSpace(row.Item.Document) || string.IsNullOrWhiteSpace(row.Item.Title) ||
            !Path.IsPathFullyQualified(row.ObservationDirectory) || row.Item.Candidates.Length > 256)
            throw new InvalidDataException("Неполное наблюдение для разрешения Ginger.");
    }

    internal static void RequireWriterResult(JsonElement result, int position, string candidate)
    {
        var names = result.ValueKind == JsonValueKind.Object ? result.EnumerateObject().Select(p => p.Name).ToArray() : [];
        string[] expected = ["status", "source_position", "candidate", "verified_in_ginger", "document_closed"];
        if (names.Length != expected.Length || !names.Order().SequenceEqual(expected.Order()) ||
            result.GetProperty("status").GetString() != "matched_verified" ||
            result.GetProperty("source_position").GetInt32() != position || result.GetProperty("candidate").GetString() != candidate ||
            result.GetProperty("verified_in_ginger").ValueKind != JsonValueKind.True ||
            result.GetProperty("document_closed").ValueKind != JsonValueKind.False)
            throw new InvalidDataException("Результат сопоставления не подтверждён точной квитанцией. Повтор запрещён.");
    }

    internal static void RequireWriterReceipt(string receiptDirectory, JsonElement result, int position, string candidate)
    {
        RequireWriterResult(result, position, candidate);
        using var persisted = ReadJson(Path.Combine(receiptDirectory, "result.json"), 16_384);
        RequireWriterResult(persisted.RootElement, position, candidate);
    }

    private static void VerifyReceipt(GingerChatScanRow row, string candidate, string directory)
    {
        using var result = ReadJson(Path.Combine(directory, "result.json"), 16_384);
        RequireWriterResult(result.RootElement, row.Item.Position, candidate);
        using var before = ReadJson(Path.Combine(directory, "before.json"), 16_000_000);
        using var after = ReadJson(Path.Combine(directory, "after.json"), 16_000_000);
        if (before.RootElement.GetProperty("process_id").GetInt64() != row.ProcessId)
            throw new InvalidDataException("Квитанция относится к другому процессу Ginger.");
        var oldRows = before.RootElement.GetProperty("rows");
        // PowerShell's `$after | ConvertTo-Json` emits an object for exactly one
        // row. This is valid only when the independently bound table count is one.
        var newRows = after.RootElement.ValueKind == JsonValueKind.Array ? after.RootElement.EnumerateArray().ToArray()
            : row.Count == 1 && after.RootElement.ValueKind == JsonValueKind.Object ? [after.RootElement] : [];
        if (oldRows.ValueKind != JsonValueKind.Array || oldRows.GetArrayLength() != row.Count || newRows.Length != row.Count)
            throw new InvalidDataException("Квитанция не содержит обе полные таблицы Ginger.");
        var selected = 0;
        for (var i = 0; i < row.Count; i++)
        {
            var old = oldRows[i].GetProperty("Observation");
            var fresh = newRows[i].GetProperty("Observation");
            if (old.GetProperty("TableHandle").GetInt64() != row.TableHandle ||
                old.GetProperty("ObservedRowPosition").GetInt32() != i + 1 ||
                old.GetProperty("DocumentNumber").GetString() != row.Item.Document || old.GetProperty("Supplier").GetString() != row.Item.Supplier)
                throw new InvalidDataException("Исходная таблица квитанции не относится к разрешённому прайсу.");
            foreach (var field in new[] { "TableHandle", "ObservedRowPosition", "DocumentNumber", "Supplier", "Title", "PriceText" })
                if (old.GetProperty(field).GetRawText() != fresh.GetProperty(field).GetRawText())
                    throw new InvalidDataException("Таблица изменилась во время сопоставления: " + field);
            var wasSelected = oldRows[i].GetProperty("Selected").GetBoolean();
            if (wasSelected) selected++;
            var oldLink = old.GetProperty("LinkedProductText").GetString();
            var newLink = fresh.GetProperty("LinkedProductText").GetString();
            if (i + 1 == row.Item.Position)
            {
                if (!wasSelected || old.GetProperty("Title").GetString() != row.Item.Title ||
                    oldLink is not ("<не указано" or "<не указано>") || newLink != candidate)
                    throw new InvalidDataException("Показанная пара не подтверждена квитанцией Ginger.");
            }
            else if (oldLink != newLink) throw new InvalidDataException("Изменилась привязка другой строки Ginger.");
        }
        if (selected != 1) throw new InvalidDataException("В квитанции нет единственной выбранной строки.");
        var products = before.RootElement.GetProperty("context").GetProperty("Products");
        var titles = products.GetProperty("Candidates").EnumerateArray().Select(c => c.GetProperty("Title").GetString()).ToArray();
        if (!titles.SequenceEqual(row.Item.Candidates, StringComparer.Ordinal) || titles.Count(value => value == candidate) != 1)
            throw new InvalidDataException("Кандидаты квитанции отличаются от проверенной пары.");
    }

    private void WriteNew(string file, object value)
    {
        RequireNoLinks(DirectoryPath);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        var temporary = Path.Combine(DirectoryPath, "." + file + "." + Guid.NewGuid().ToString("N") + ".tmp");
        using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { output.Write(bytes); output.Flush(flushToDisk: true); }
        File.Move(temporary, Path.Combine(DirectoryPath, file), overwrite: false);
    }

    private static JsonDocument ReadJson(string path, int limit)
    {
        RequireNoLinks(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 || input.Length > limit) throw new InvalidDataException("Неверный размер квитанции Ginger.");
        var bytes = new byte[(int)input.Length]; input.ReadExactly(bytes);
        // Windows PowerShell writes its UTF-8 BOM. It is not part of the JSON payload.
        var offset = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        var document = JsonDocument.Parse(bytes.AsMemory(offset), new JsonDocumentOptions { MaxDepth = 32 });
        try { RejectDuplicates(document.RootElement); return document; }
        catch { document.Dispose(); throw; }
    }

    private static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Повторяющееся поле квитанции Ginger.");
                RejectDuplicates(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) RejectDuplicates(item);
    }

    private static void RequireNoLinks(string path)
    {
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Путь разрешения или квитанции содержит ссылку; продолжение запрещено.");
    }
}

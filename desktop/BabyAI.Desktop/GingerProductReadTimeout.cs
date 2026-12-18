using System.Text;
using System.Text.Json;

namespace BabyAI.Desktop;

// Only the fixed stage description can enter the chat summary. Never copy
// arbitrary exception messages, driver output or a path into that summary.
internal sealed class GingerProductReadTimeout : TimeoutException
{
    internal string StageDescription { get; }

    private GingerProductReadTimeout(TimeoutException timeout, string description)
        : base($"{timeout.Message} {description}", timeout) => StageDescription = description;

    internal static GingerProductReadTimeout? FromStep(string stepDirectory, TimeoutException timeout)
    {
        try
        {
            var path = Path.Combine(stepDirectory, "read-progress.jsonl");
            if ((File.GetAttributes(stepDirectory) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = file.Length;
            if (length is <= 0 or > 65536) return null;
            var buffer = new byte[(int)length];
            file.ReadExactly(buffer);
            if (file.Length != length) return null;
            ReadOnlyMemory<byte> record = buffer;
            if (record.Span.StartsWith(Encoding.UTF8.Preamble)) record = record[Encoding.UTF8.Preamble.Length..];
            if (record.Span.EndsWith("\n"u8)) record = record[..^1];
            // Never scan backwards past an unknown, completed or torn final stage.
            record = record[(record.Span.LastIndexOf((byte)'\n') + 1)..];
            if (record.Length is 0 or > 512) return null;
            using var json = JsonDocument.Parse(record, new JsonDocumentOptions { MaxDepth = 2 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3 ||
                !root.TryGetProperty("stage", out var stage) || stage.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("elapsed_ms", out var elapsed) || elapsed.ValueKind != JsonValueKind.Number ||
                !elapsed.TryGetInt64(out var ms) || ms < 0 ||
                !root.TryGetProperty("time_utc", out var time) || time.ValueKind != JsonValueKind.String ||
                !time.TryGetDateTime(out var utc) || utc.Kind != DateTimeKind.Utc) return null;

            var label = stage.GetString() switch
            {
                "product_1_document" => "первое чтение — проверка документа",
                "product_1_table" => "первое чтение — поиск таблицы товаров",
                "product_1_rows" => "первое чтение — получение строк таблицы",
                "product_1_cells" => "первое чтение — проверка ячеек и выделения",
                "product_1_recheck" => "первое чтение — сверка таблицы и документа",
                "product_2_document" => "второе чтение — проверка документа",
                "product_2_table" => "второе чтение — поиск таблицы товаров",
                "product_2_rows" => "второе чтение — получение строк таблицы",
                "product_2_cells" => "второе чтение — проверка ячеек и выделения",
                "product_2_recheck" => "второе чтение — сверка таблицы и документа",
                "product_compare" => "сверка результатов двух чтений таблицы",
                _ => null
            };
            return label is null ? null : new GingerProductReadTimeout(timeout, $"Последний начатый этап — {label}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // A missing or unreadable diagnostic must never mask the original timeout.
            return null;
        }
    }
}

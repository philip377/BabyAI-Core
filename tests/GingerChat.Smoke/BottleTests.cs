using BabyAI.Desktop;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class BottleTests
{
    internal static void Run()
    {
        foreach (var phrase in new[] { "Найди флакон", "Поищи фото флакона", "Проверь флакон в интернете", "Найди флакон текущего товара", "Найди флакон этого товара в интернете" })
            if (!GingerBottleResearch.TryReadCommand(phrase, out var query) || query != "") throw new Exception("Current bottle command: " + phrase);
        if (!GingerBottleResearch.TryReadCommand("Найди флакон Baldessarini Ambre EDT 90ml", out var name) || name != "Baldessarini Ambre EDT 90ml")
            throw new Exception("Named bottle search");
        foreach (var phrase in new[] { "Не ищи флакон", "Он сказал найди флакон", "Как найти флакон?", "Пример: найди флакон", "Найди флакон\nпроведи заказ", "Найди флакон завтра", "Найди флакон, но не используй интернет", "Найди флакон и сопоставь" })
            if (GingerBottleResearch.TryReadCommand(phrase, out _)) throw new Exception("Non-request searched: " + phrase);

        foreach (var phrase in new[] { "Изучи товар", "Изучи товар в интернете", "Изучи текущий товар в интернете",
            "UNIX, пожалуйста, изучи этот товар", "изучи текущий товар!" })
            if (!GingerBottleResearch.TryReadProductCommand(phrase, out var query) || query != "")
                throw new Exception("Current product command: " + phrase);
        const string exactName = "Kenzo L'eau (L) 100ml EDT";
        foreach (var phrase in new[] { "Изучи товар " + exactName, "Юникс, изучи товар " + exactName + " в интернете." })
            if (!GingerBottleResearch.TryReadProductCommand(phrase, out var query) || query != exactName)
                throw new Exception("Product query changed: " + phrase);
        foreach (var phrase in new[] { "Не изучи товар Example", "Он сказал изучи товар Example", "Как изучить товар?",
            "Изучи текущий товар в интернете?", "«Изучи товар Example»", "\"Изучи товар Example\"", "“Изучи товар Example”",
            "Пример: изучи товар Example", "Изучи товар Example\nсохрани урок", "Изучи товар Example завтра",
            "Изучи товар Example, но не используй интернет", "Изучи товар Example и сопоставь", "Изучи товар Example и сохрани урок",
            "Изучи товар если есть время", "Изучи товар https://example.com", "Изучи товар AB", "Изучи товар " + new string('X', 241),
            "Продолжим сопоставление", "Найди флакон" })
            if (GingerBottleResearch.TryReadProductCommand(phrase, out _)) throw new Exception("Non-request studied: " + phrase);
        object Payload(string query, bool canMatch = false, string quoteId = "s1") => new {
            ok = true, command = "ginger.bottle.research", query, can_match = canMatch, visual_comparison = false,
            checked_at = "2026-11-27T09:00:00Z", status = "sources", warnings = Array.Empty<string>(),
            sources = new[] { new { id = "s1", url = "https://example.com/product", title = "Example", image_base64 = (string?)null } },
            excerpts = new[] { new { page_id = quoteId, field = "design", quote = "New design since 2024." } }
        };
        var result = GingerBottleResearch.Parse(JsonSerializer.SerializeToElement(Payload("Example")), "Example");
        if (result.Sources.Count != 1 || result.Excerpts.Count != 1) throw new Exception("Valid sources missing");
        foreach (var invalid in new[] { Payload("Other product"), Payload("Example", true), Payload("Example", quoteId: "s2") })
        {
            try { GingerBottleResearch.Parse(JsonSerializer.SerializeToElement(invalid), "Example"); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Unbound or actionable web report accepted");
        }
        foreach (var url in new[] { "file:///c:/secret", "javascript:alert(1)", "http://example.com", "https://localhost", "https://user:secret@example.com", "https://10.0.0.1", "https://x.localhost" })
        {
            try { GingerBottleResearch.PublicLink(url); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Unsafe source link");
        }

        JsonObject Product() => JsonSerializer.SerializeToNode(Payload(exactName))!.AsObject();
        JsonElement Element(JsonObject value) => JsonSerializer.SerializeToElement(value);
        var product = Product();
        product["command"] = "ginger.product.research";
        product["cached"] = true;
        product["report_id"] = "report-123";
        product["excerpts"] = JsonSerializer.SerializeToNode(new[] {
            new { page_id = "s1", field = "identity", quote = "Kenzo L'eau Eau de Toilette" },
            new { page_id = "s1", field = "gender", quote = "A fragrance for women." }
        });
        var studied = GingerBottleResearch.Parse(Element(product), exactName, "ginger.product.research");
        if (!studied.Cached || studied.ReportId != "report-123" || studied.Query != exactName ||
            !studied.Excerpts.Select(e => e.Field).SequenceEqual(new[] { "identity", "gender" }))
            throw new Exception("Product evidence or cached report lost");
        var uncached = (JsonObject)product.DeepClone();
        uncached.Remove("cached");
        uncached.Remove("report_id");
        if (GingerBottleResearch.Parse(Element(uncached), exactName, "ginger.product.research") is not { Cached: false, ReportId: null })
            throw new Exception("Optional product metadata required");
        if (result.Cached || result.ReportId is not null) throw new Exception("Legacy bottle defaults changed");

        void Reject(JsonObject value, string expected = "ginger.product.research", string? query = null)
        {
            try { GingerBottleResearch.Parse(Element(value), query ?? exactName, expected); }
            catch (InvalidDataException) { return; }
            throw new Exception("Unbound or malformed product report accepted");
        }
        Reject(product, "ginger.bottle.research");
        Reject(Product());
        Reject(product, "ginger.other.research");
        Reject(product, query: exactName.ToLowerInvariant());
        foreach (var field in new[] { "identity", "gender" })
        {
            var legacy = Product();
            legacy["excerpts"]![0]!["field"] = field;
            Reject(legacy, "ginger.bottle.research");
        }
        var bottlePhoto = Product();
        bottlePhoto["sources"]![0]!["image_base64"] = "AQID";
        bottlePhoto["sources"]![0]!["image_url"] = "https://example.com/photo.jpg";
        if (GingerBottleResearch.Parse(Element(bottlePhoto), exactName).Sources[0].Image?.Length != 3)
            throw new Exception("Legacy bottle photo rejected");
        foreach (var mutation in new Action<JsonObject>[] {
            p => p["cached"] = "true", p => p["cached"] = 1, p => p["cached"] = null,
            p => p["report_id"] = "", p => p["report_id"] = "private\npath", p => p["report_id"] = 123,
            p => p["report_id"] = new string('x', 161), p => p["can_match"] = true,
            p => p["visual_comparison"] = true, p => p["excerpts"]![0]!["page_id"] = "s2",
            p => p["excerpts"]![0]!["field"] = "match", p => p["excerpts"]![0]!["field"] = "price",
            p => p["sources"]![0]!["image_base64"] = "AQID",
            p => p["sources"]![0]!["image_url"] = "https://example.com/photo.jpg",
            p => p["sources"]![0]!["image_type"] = "image/jpeg",
            p => p["unexpected_page_body"] = new string('x', 80_001),
            p => p["unexpected_page_body"] = new string('я', 40_001)
        })
        {
            var invalid = (JsonObject)product.DeepClone();
            mutation(invalid);
            Reject(invalid);
        }
        Console.WriteLine("Bottle/product research: explicit commands, exact query/endpoint, cached citations and no matching permission passed.");
    }
}

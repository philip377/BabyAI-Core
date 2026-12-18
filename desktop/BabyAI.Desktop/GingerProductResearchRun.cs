namespace BabyAI.Desktop;

// A task-scoped opt-in and attempt budget, independent of matching authority.
// Failed/cancelled requests consume their slot: no automatic retries.
internal sealed class GingerProductResearchRun(bool allowed)
{
    private readonly HashSet<string> _queries = new(StringComparer.Ordinal);
    internal bool TryReserve(string title, out string query)
    {
        query = "";
        if (!allowed || _queries.Count >= 3 || title.Any(char.IsControl) || title.Contains("://")) return false;
        var normalized = string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length is < 3 or > 240 || !_queries.Add(normalized)) return false;
        query = normalized;
        return true;
    }
}

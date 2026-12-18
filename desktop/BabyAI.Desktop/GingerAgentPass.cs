namespace BabyAI.Desktop;

// The checkbox in the agent window applies to one contiguous range. It is
// independent of chat commands and never grants permission to repeat a claim.
internal sealed class GingerAgentPass(GingerDesktopObservation first)
{
    internal const int MaximumRows = 10;
    internal int Visited { get; private set; }
    internal int LastPosition { get; } = Math.Min(first.Count, first.Position + MaximumRows - 1);
    internal int SkippedByMark { get; private set; }

    // An overflow snapshot can identify an excluded source for navigation only.
    // Its Candidates getter and the matching writer still require a complete read.
    internal static GingerDesktopObservation RequireNavigable(GingerDesktopObservation row)
    {
        if (!row.NeedsFilters || GingerChatItem.SupplierExclusion(row.Title) is null)
            row.RequireComplete();
        return row;
    }

    internal string? Visit(GingerDesktopObservation row)
    {
        if (row.Position > LastPosition)
            throw new InvalidDataException("Закончился разрешённый диапазон строк Ginger.");
        first.RequireSameSource(row, Visited == 0 ? null : first.Position + Visited);
        RequireNavigable(row);
        Visited++;
        var mark = GingerChatItem.SupplierExclusion(row.Title);
        if (mark is not null) SkippedByMark++;
        return mark;
    }
}

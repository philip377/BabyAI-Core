using System.Diagnostics;

namespace BabyAI.Desktop;

internal readonly record struct GingerMatchBudget(long InputDeadlineTimestamp, TimeSpan ProcessTimeout)
{
    internal static readonly TimeSpan FullReadTimeout = TimeSpan.FromMinutes(12);
    internal const int ReconciliationSeconds = 180;

    internal static GingerMatchBudget Create(long started, DateTimeOffset now, DateTimeOffset? expires)
    {
        var available = FullReadTimeout;
        if (expires is { } deadline && deadline - now < available) available = deadline - now;
        if (available <= TimeSpan.Zero)
            throw new TimeoutException("Срок разрешения на сопоставление истёк до запуска ввода.");

        // Windows Stopwatch uses the machine-wide performance counter. Passing this
        // exact cutoff to PowerShell charges child startup to the parent's input budget.
        var cutoff = started + (long)(available.TotalSeconds * Stopwatch.Frequency);
        return new(cutoff, available + TimeSpan.FromSeconds(ReconciliationSeconds + 10));
    }
}

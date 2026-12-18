using System.Globalization;
using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

/// <summary>
/// Parses an explicit request only; it neither creates nor renews a matching permit.
/// Call only for a fresh, direct user message, never model output, saved history or
/// a contextual follow-up. The supplied now must represent the user's local time.
/// </summary>
internal sealed record GingerBatchRequest
{
    internal const int MaximumCount = 30;
    internal static readonly TimeSpan DefaultDuration = TimeSpan.FromHours(2);
    internal static readonly TimeSpan MaximumExplicitDuration = TimeSpan.FromHours(4);

    private static readonly Regex Command = new(
        @"\A(?<control>контрольный +проход: +)?сопоставь +(?<count>[1-9]|[12][0-9]|30) +(?<noun>позицию|позиции|позиций|товар|товара|товаров) +текущего +прайса +автоматически(?: +со +строки +(?<start>[1-9][0-9]{0,2}))?(?: +до +(?<hour>[01][0-9]|2[0-3]):(?<minute>[0-5][0-9]))?[.!]?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(100));

    internal int Count { get; }
    internal bool LimitVisitedRows { get; private init; }
    internal int? ExpectedFirstPosition { get; private init; }
    internal DateTimeOffset DeadlineUtc { get; }

    internal void RequireStartingPosition(int actual)
    {
        if (ExpectedFirstPosition is int expected && actual != expected)
            throw new InvalidDataException($"В Ginger выбрана строка {actual}. Для контрольного прохода требуется строка {expected}. Сопоставление остановлено.");
    }

    private GingerBatchRequest(int count, DateTimeOffset deadlineUtc)
    {
        Count = count;
        DeadlineUtc = deadlineUtc;
    }

    internal static bool TryParse(string? message, DateTimeOffset now, out GingerBatchRequest? request)
        => TryParse(message, now, out request, out _);

    // A recognized but unusable explicit deadline must be answered directly,
    // never sent to the model as a new authorization request.
    internal static bool TryParse(string? message, DateTimeOffset now, out GingerBatchRequest? request,
        out string? rejection)
    {
        request = null;
        rejection = null;
        if (string.IsNullOrWhiteSpace(message) || message.Length > 512) return false;
        var text = message.Trim();
        // Do not join multiple lines or remove quotes, punctuation or negation.
        if (text.Any(char.IsControl)) return false;
        Match match;
        try { match = Command.Match(text); }
        catch (RegexMatchTimeoutException) { return false; }
        if (!match.Success) return false;
        var count = int.Parse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture);
        var noun = match.Groups["noun"].Value.ToLowerInvariant();
        var ending = count % 100 is >= 11 and <= 14 ? 2 : count % 10 == 1 ? 0 : count % 10 is >= 2 and <= 4 ? 1 : 2;
        var positions = ending switch { 0 => "позицию", 1 => "позиции", _ => "позиций" };
        var goods = ending switch { 0 => "товар", 1 => "товара", _ => "товаров" };
        if (noun != positions && noun != goods) return false;

        int? start = null;
        if (match.Groups["start"].Success)
        {
            if (!match.Groups["control"].Success) return false;
            start = int.Parse(match.Groups["start"].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            if (start > 500) return false;
        }

        DateTimeOffset deadline;
        try
        {
            if (match.Groups["hour"].Success)
            {
                var hour = int.Parse(match.Groups["hour"].Value, NumberStyles.None, CultureInfo.InvariantCulture);
                var minute = int.Parse(match.Groups["minute"].Value, NumberStyles.None, CultureInfo.InvariantCulture);
                // Same local date and the explicit caller offset; no tomorrow
                // rollover, system-clock lookup or inference from model text.
                deadline = new DateTimeOffset(now.Year, now.Month, now.Day, hour, minute, 0, now.Offset);
                if (deadline <= now)
                {
                    rejection = "Автоматическое задание не запущено: указанный срок на сегодня уже истёк. " +
                        "Отправь новую команду с будущим временем в пределах ближайших 4 часов.";
                    return false;
                }
                if (deadline - now > MaximumExplicitDuration)
                {
                    rejection = "Автоматическое задание не запущено: указанный срок больше чем через 4 часа. " +
                        "Отправь новую команду со сроком в пределах ближайших 4 часов.";
                    return false;
                }
            }
            else
            {
                deadline = now.Add(DefaultDuration);
            }
        }
        catch (ArgumentOutOfRangeException) { return false; }
        request = new GingerBatchRequest(count, deadline.ToUniversalTime())
        {
            LimitVisitedRows = match.Groups["control"].Success,
            ExpectedFirstPosition = start
        };
        return true;
    }
}

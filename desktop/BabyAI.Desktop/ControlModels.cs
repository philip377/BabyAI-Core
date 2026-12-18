namespace BabyAI.Desktop;

internal enum ControlRepeat { None, Daily, Weekdays, Weekly }

internal sealed record ControlDraft(string Title, DateTimeOffset Due,
    ControlRepeat Repeat = ControlRepeat.None, bool Important = false, string Description = "")
{
    internal const int MaxDescriptionLength = 1000;

    internal static bool IsValidDescription(string? text) =>
        text is { Length: <= MaxDescriptionLength } &&
        !text.Any(c => char.IsControl(c) && c is not ('\r' or '\n'));
}

// An occurrence has its own stable id. A repeating series keeps its original
// wall-clock anchor across snoozes. Revision and tombstones survive restarts.
internal sealed record ControlTask(Guid Id, string Title, DateTimeOffset Due,
    ControlRepeat Repeat, bool Important, DateTimeOffset? Completed, DateTimeOffset Updated,
    long Revision, DateTimeOffset Anchor, DateTimeOffset? Notified = null,
    Guid? Delivery = null, int Alerts = 0, DateTimeOffset? Deleted = null,
    Guid? SeriesId = null, string Description = "");

internal sealed record ControlPreferences(TimeOnly WorkStart, TimeOnly WorkEnd, int WorkDays,
    bool Suggestions, bool Summaries)
{
    internal static ControlPreferences Default { get; } =
        new(new(9, 0), new(18, 0), 0b0111110, Suggestions: false, Summaries: false);

    internal bool IsWorkday(DateOnly date) => (WorkDays & (1 << (int)date.DayOfWeek)) != 0;
}

internal enum ControlParseKind { None, Ready, Clarify, Suggest, Complex, Cancel }
internal sealed record ControlParse(ControlParseKind Kind, ControlDraft? Draft = null,
    string? Message = null, string? Pending = null);

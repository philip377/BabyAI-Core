namespace BabyAI.Desktop;

internal enum ControlAction { Open, Done, Delay5, Delay15, Delay60, Move, Morning, Evening }

internal sealed record ControlActivation(ControlAction Action, Guid Id, Guid Delivery)
{
    internal static ControlActivation? Parse(string? action, string? task, string? delivery)
    {
        if (action is "Morning" or "Evening" && task is null && delivery is null)
            return new(action == "Morning" ? ControlAction.Morning : ControlAction.Evening, default, default);
        if (action is not ("Open" or "Done" or "Delay5" or "Delay15" or "Delay60" or "Move") ||
            !Guid.TryParseExact(task, "N", out var id) || id == Guid.Empty ||
            !Guid.TryParseExact(delivery, "N", out var token) || token == Guid.Empty)
            return null;
        return new(Enum.Parse<ControlAction>(action), id, token);
    }

    // The random delivery token is persisted before showing a toast. Editing,
    // re-alerting or acting on an occurrence revokes its previous buttons.
    internal bool Apply(ControlStore store, DateTimeOffset now)
    {
        if (Action is ControlAction.Morning or ControlAction.Evening) return true;
        var task = store.List().FirstOrDefault(t => t.Id == Id && t.Delivery == Delivery &&
            t.Completed == null && t.Due <= now);
        if (task is null) return false;
        switch (Action)
        {
            case ControlAction.Open:
            case ControlAction.Move: return true;
            case ControlAction.Done: store.Complete(Id, task.Revision, now); break;
            case ControlAction.Delay5:
            case ControlAction.Delay15:
            case ControlAction.Delay60:
                int minutes = Action == ControlAction.Delay5 ? 5 : Action == ControlAction.Delay15 ? 15 : 60;
                store.Snooze(Id, task.Revision, now.AddMinutes(minutes), now);
                break;
            default: return false;
        }
        return true;
    }
}

internal sealed record ControlDigest(bool Evening, string Text);
internal sealed record ControlTick(ControlTask[] Reminders, ControlTask[] Tasks, ControlDigest? Digest,
    ControlPreferences Preferences);

internal sealed class ControlScheduler(ControlStore store)
{
    internal ControlTick Poll(DateTimeOffset now)
    {
        var settings = store.Preferences;
        var pending = store.List().Where(t => t.Completed is null).ToArray();
        var digest = Summary(now, pending, settings);
        // Pace catch-up after sleep; do not emit a wall of missed toasts at launch.
        var alerts = pending.Any(t => t.Due <= now) ? store.ClaimDue(now, 2) : [];
        return new(alerts, pending, digest, settings);
    }

    private ControlDigest? Summary(DateTimeOffset now, ControlTask[] open, ControlPreferences settings)
    {
        var date = DateOnly.FromDateTime(now.DateTime);
        var time = TimeOnly.FromDateTime(now.DateTime);
        if (!settings.Summaries || !settings.IsWorkday(date) || time < settings.WorkStart) return null;
        var today = open.Where(t => t.Due.ToOffset(now.Offset).Date == now.Date).ToArray();
        var earlier = open.Count(t => t.Due.ToOffset(now.Offset).Date < now.Date);
        if (today.Length + earlier == 0) return null;
        if (settings.WorkEnd.ToTimeSpan() - time.ToTimeSpan() <= TimeSpan.FromMinutes(15))
        {
            if (!store.ClaimSummary(date, evening: true)) return null;
            return new(true, $"Осталось задач к концу дня — {today.Length + earlier}. Откройте список, чтобы перенести нужные на следующий рабочий день.");
        }
        if (!store.ClaimSummary(date, evening: false)) return null;
        var next = today.FirstOrDefault(t => t.Due > now);
        var nearest = next is null ? "" : $" Ближайшая в {next.Due.ToOffset(now.Offset):HH:mm} — {next.Title}.";
        return new(false, $"На сегодня задач — {today.Length}. С прошлых дней осталось — {earlier}.{nearest}");
    }
}

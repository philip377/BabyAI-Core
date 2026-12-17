using System.Text.Json;
using System.Text.Json.Nodes;

namespace BabyAI.Desktop;

internal static class StoreChecks
{
    private static readonly DateTimeOffset Monday = new(2026, 2, 2, 9, 0, 0, TimeSpan.Zero);

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("unix-control-test-");
        try
        {
            Delivery(Path.Combine(root.FullName, "delivery"));
            Descriptions(Path.Combine(root.FullName, "descriptions"));
            Recurrence(Path.Combine(root.FullName, "recurrence"));
            DaylightSaving(Path.Combine(root.FullName, "dst"));
            Concurrency(Path.Combine(root.FullName, "concurrency"));
            Validation(Path.Combine(root.FullName, "validation"));
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Delivery(string path)
    {
        var store = new ControlStore(path, TimeZoneInfo.Utc);
        var other = new ControlStore(path, TimeZoneInfo.Utc);
        var original = store.Add(new("  Test  ", Monday, Important: true), Monday.AddHours(-1));
        Check(original.Title == "Test" && other.ClaimDue(Monday.AddTicks(-1)).Length == 0,
            "Title trimming or early delivery");
        var first = other.ClaimDue(Monday).Single();
        Check(first.Alerts == 1 && first.Notified == Monday && first.Delivery is not null &&
              first.Revision > original.Revision, "Missing first delivery");
        Throws<InvalidOperationException>(() => store.Complete(original.Id, original.Revision, Monday));
        var renamed = store.Edit(first.Id, first.Revision, new("Rename", Monday, Important: true), Monday);
        Check(renamed.Delivery is null && renamed.Alerts == 1 && renamed.Notified == Monday &&
              store.ClaimDue(Monday.AddMinutes(14)).Length == 0,
            "Editing a title left stale actions enabled or reissued a notification");
        var second = new ControlStore(path, TimeZoneInfo.Utc).ClaimDue(Monday.AddMinutes(15)).Single();
        Check(second.Alerts == 2 && second.Delivery is not null && second.Delivery != first.Delivery &&
              other.ClaimDue(Monday.AddHours(1)).Length == 0, "Incorrect important reminder follow-up");

        var delayed = store.Snooze(second.Id, second.Revision, Monday.AddHours(2), Monday.AddHours(1));
        Check(delayed is { Delivery: null, Notified: null, Alerts: 0 } && delayed.Anchor == original.Anchor &&
              other.ClaimDue(Monday.AddMinutes(119)).Length == 0, "Snooze did not reset the delivery");
        var third = other.ClaimDue(delayed.Due).Single();
        Check(third.Alerts == 1 && third.Delivery != second.Delivery, "Snoozed delivery reused its token");
        var moved = store.Edit(third.Id, third.Revision, new("Move", Monday.AddDays(1)), third.Due);
        Check(moved.Delivery is null && moved.Anchor == moved.Due && moved.Notified is null &&
              other.ClaimDue(moved.Due).Length == 1 && store.ClaimDue(moved.Due.AddDays(1)).Length == 0,
            "Reschedule or ordinary reminder repeated");
        var latest = other.List().Single();
        var done = store.Complete(latest.Id, latest.Revision, moved.Due);
        Check(done.Delivery is null && done.Completed == moved.Due && other.List().Single() == done,
            "Completion did not persist");
        Throws<InvalidOperationException>(() => other.Complete(done.Id, done.Revision, moved.Due));
        store.Delete(done.Id, done.Revision, moved.Due);
        Check(other.List().Length == 0, "Tombstone exposed in list");
        using (var json = JsonDocument.Parse(File.ReadAllBytes(Directory.GetFiles(path, "*.json").Single())))
        {
            var deleted = json.RootElement.GetProperty("Tasks")[0];
            Check(deleted.GetProperty("Id").GetGuid() == done.Id &&
                  deleted.GetProperty("Deleted").GetDateTimeOffset() == moved.Due &&
                  deleted.GetProperty("Revision").GetInt64() > done.Revision &&
                  deleted.GetProperty("Title").GetString() == "", "Deleted title retained or tombstone missing");
        }
        Throws<InvalidOperationException>(() => other.Edit(done.Id, done.Revision, new("Old", Monday), Monday));

        foreach (var draft in new ControlDraft[]
        {
            new("Task", Monday, ControlRepeat.Daily),
            new("Task", Monday, Important: true)
        })
        {
            store.Add(new("Task", Monday), Monday);
            var sent = store.ClaimDue(Monday).Single();
            var edited = other.Edit(sent.Id, sent.Revision, draft, Monday);
            Check(sent.Delivery is not null && edited.Delivery is null && edited.Alerts == 1 &&
                  store.ClaimDue(Monday).Length == 0, "Repeat or priority edit reused a stale delivery");
            store.Delete(edited.Id, edited.Revision, Monday);
        }
    }

    private static void Descriptions(string path)
    {
        ControlStore Open() => new(path, TimeZoneInfo.Utc);
        var old = Open().Add(new("Original", Monday), Monday);
        var file = Directory.GetFiles(path, "*.json").Single();
        var data = JsonNode.Parse(File.ReadAllText(file))!;
        data["Tasks"]![0]!.AsObject().Remove("Description");
        var legacy = data.ToJsonString();
        File.WriteAllText(file, legacy);
        Check(Open().List().Single() == old && old.Description == "" && File.ReadAllText(file) == legacy,
            "Reading an older file changed it or lost an existing task");

        const string note = "Local note\nSecond line";
        var sent = Open().ClaimDue(Monday).Single();
        var withNote = Open().Edit(sent.Id, sent.Revision, new(sent.Title, Monday, Description: $" {note} "), Monday);
        Check(withNote.Description == note && withNote.Delivery is null && Open().ClaimDue(Monday).Length == 0,
            "Description edit should invalidate older actions without reissuing a notification");
        var delayed = Open().Snooze(old.Id, withNote.Revision, Monday.AddHours(1), Monday);
        Check(delayed.Description == note, "Snooze lost the local description");
        Throws<InvalidOperationException>(() => Open().Reopen(old.Id, delayed.Revision, Monday));
        var done = Open().Complete(old.Id, delayed.Revision, Monday);
        Throws<InvalidOperationException>(() => Open().Reopen(old.Id, delayed.Revision, Monday));
        var reopened = Open().Reopen(old.Id, done.Revision, Monday);
        Check(Open().List().Single() == reopened && reopened.Description == note &&
              reopened.Completed is null && reopened.Revision > done.Revision && reopened.Due == delayed.Due,
            "Reopening an individual task lost its description or deadline");
        var alerted = Open().ClaimDue(reopened.Due).Single();
        var closed = Open().Complete(alerted.Id, alerted.Revision, alerted.Due);
        var undone = Open().Reopen(closed.Id, closed.Revision, closed.Due);
        Check(undone.Delivery is null && Open().ClaimDue(closed.Due).Length == 0,
            "Reopening repeated an already delivered alert");
        Open().Delete(undone.Id, undone.Revision, undone.Due);
        using var json = JsonDocument.Parse(File.ReadAllBytes(file));
        var deleted = json.RootElement.GetProperty("Tasks")[0];
        Check(deleted.GetProperty("Title").GetString() == "" && deleted.GetProperty("Description").GetString() == "",
            "Deleted data retained task content");
    }

    private static void Recurrence(string path)
    {
        var store = new ControlStore(path, TimeZoneInfo.Utc);
        var weekly = store.Add(new("Weekly", Monday, ControlRepeat.Weekly, true, "  Details  "), Monday);
        var snoozed = store.Snooze(weekly.Id, weekly.Revision, Monday.AddDays(2), Monday);
        Check(snoozed.Description == "Details", "Weekly description lost on creation or snooze");
        var titled = store.Edit(weekly.Id, snoozed.Revision,
            new("Weekly 2", snoozed.Due, snoozed.Repeat, snoozed.Important, "Updated"), Monday);
        Check(titled.Anchor == Monday && titled.SeriesId == weekly.SeriesId && titled.SeriesId is not null,
            "Snooze or title edit changed the series");
        var now = Monday.AddDays(70).AddMinutes(1);
        var done = store.Complete(titled.Id, titled.Revision, now);
        Throws<InvalidOperationException>(() => store.Reopen(done.Id, done.Revision, now));
        var next = store.List().Single(item => item.Completed is null);
        Check(next.Description == "Updated" && next.Due == Monday.AddDays(77) &&
              next.SeriesId == weekly.SeriesId && next.Id != titled.Id &&
              next.Title == titled.Title && next.Important && next.Alerts == 0 && next.Delivery is null,
            "Missed weeks were replayed or new occurrence lost its settings");
        store.Delete(done.Id, done.Revision, now);
        Check(store.List().Single() == next, "Deleting history cancelled the next occurrence");
        store.Delete(next.Id, next.Revision, now);
        Check(store.ClaimDue(now.AddYears(1)).Length == 0, "Deletion generated a new occurrence");

        var friday = Monday.AddDays(4);
        var weekdays = store.Add(new("Weekdays", friday, ControlRepeat.Weekdays), Monday);
        store.Complete(weekdays.Id, weekdays.Revision, Monday);
        var nextMonday = store.List().Single(item => item.Completed is null);
        Check(nextMonday.Due == Monday.AddDays(7),
            "Early completion duplicated Friday or scheduled a weekend");
        store.SavePreferences(store.Preferences with { WorkDays = 1 << (int)DayOfWeek.Saturday });
        store.Complete(nextMonday.Id, nextMonday.Revision, nextMonday.Due);
        Check(store.List().Single(item => item.Completed is null).Due == Monday.AddDays(12),
            "Workday repeat ignored customized workweek");
        var daily = store.Add(new("Daily", Monday, ControlRepeat.Daily), Monday);
        store.Complete(daily.Id, daily.Revision, Monday.AddDays(60).AddMinutes(-1));
        Check(store.List().Single(item => item.SeriesId == daily.SeriesId && item.Completed is null).Due
              == Monday.AddDays(60), "Skipped today's still-future occurrence");
    }

    private static void DaylightSaving(string path)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var store = new ControlStore(path, zone);
        var start = new DateTimeOffset(2026, 3, 7, 2, 30, 0, TimeSpan.FromHours(-5));
        var day = store.Add(new("Spring", start, ControlRepeat.Daily), start);
        store.Complete(day.Id, day.Revision, day.Due);
        var gap = store.List().Single(item => item.Completed is null);
        Check(gap.Due.EqualsExact(new(2026, 3, 8, 3, 0, 0, TimeSpan.FromHours(-4))),
            "Invalid spring time was not shifted to the first valid minute");
        store.Complete(gap.Id, gap.Revision, gap.Due);
        var after = store.List().Single(item => item.Completed is null);
        Check(after.Due.EqualsExact(new(2026, 3, 9, 2, 30, 0, TimeSpan.FromHours(-4))),
            "One spring gap permanently shifted the series");
        store.Delete(after.Id, after.Revision, after.Due);

        var autumn = new DateTimeOffset(2026, 10, 31, 1, 30, 0, TimeSpan.FromHours(-4));
        var fall = store.Add(new("Fall", autumn, ControlRepeat.Daily), autumn);
        store.Complete(fall.Id, fall.Revision, fall.Due);
        var fold = store.ClaimDue(autumn.AddDays(1)).Single();
        Check(fold.Due.EqualsExact(autumn.AddDays(1)) && store.ClaimDue(fold.Due.AddHours(1)).Length == 0,
            "Repeated autumn hour missed or duplicated a reminder");
    }

    private static void Concurrency(string path)
    {
        ControlStore Open() => new(path, TimeZoneInfo.Utc);
        Parallel.For(0, 12, i => Open().Add(new($"Task {i}", Monday), Monday));
        Check(Open().List().Select(t => t.Title).Distinct().Count() == 12, "Concurrent adds lost a task");
        var batches = new ControlTask[4][];
        Parallel.For(0, batches.Length, i => batches[i] = Open().ClaimDue(Monday));
        var claimed = batches.SelectMany(batch => batch).ToArray();
        Check(batches.All(batch => batch.Length <= 5) && claimed.Length == 12 &&
              claimed.Select(t => t.Id).Distinct().Count() == 12, "Batch limits or concurrency duplicated delivery");

        var recurring = Open().Add(new("Concurrent", Monday, ControlRepeat.Daily), Monday);
        int completed = 0, summaries = 0;
        var date = DateOnly.FromDateTime(Monday.Date);
        Parallel.For(0, 4, _ =>
        {
            if (Open().ClaimSummary(date, evening: false)) Interlocked.Increment(ref summaries);
            try
            {
                Open().Complete(recurring.Id, recurring.Revision, Monday);
                Interlocked.Increment(ref completed);
            }
            catch (InvalidOperationException) { }
        });
        Check(completed == 1 && Open().List().Count(t => t.SeriesId == recurring.SeriesId) == 2,
            "Concurrent completions forked a series");
        Check(summaries == 1 && Open().ClaimSummary(date, true) && !Open().ClaimSummary(date, true) &&
              Open().ClaimSummary(date.AddDays(1), false) && !Open().ClaimSummary(date, false),
            "Summary deduplication failed");
    }

    private static void Validation(string path)
    {
        var store = new ControlStore(path, TimeZoneInfo.Utc);
        var defaults = ControlPreferences.Default;
        Check(store.Preferences == defaults, "Incorrect initial preferences");
        var prefs = new ControlPreferences(new(8, 30), new(16, 45), 1 << 1, true, true);
        store.SavePreferences(prefs);
        Check(new ControlStore(path).Preferences == prefs && prefs.IsWorkday(new DateOnly(2026, 2, 2)) &&
              !prefs.IsWorkday(new DateOnly(2026, 2, 3)), "Workday mask or preferences lost");
        Throws<ArgumentException>(() => store.SavePreferences(prefs with { WorkDays = 0 }));
        Throws<ArgumentException>(() => store.SavePreferences(prefs with { WorkDays = 128 }));
        Throws<ArgumentException>(() => store.SavePreferences(prefs with { WorkEnd = prefs.WorkStart }));
        Throws<ArgumentException>(() => store.Add(new("   ", Monday), Monday));
        Throws<ArgumentException>(() => store.Add(new(new string('x', 301), Monday), Monday));
        Throws<ArgumentException>(() => store.Add(new("Test", default), Monday));
        Throws<ArgumentException>(() => store.Add(new("Test", Monday, (ControlRepeat)123), Monday));
        Throws<ArgumentException>(() => store.Add(new("Test", Monday, Description: null!), Monday));
        Throws<ArgumentException>(() => store.Add(new("Test", Monday, Description: "a\0b"), Monday));
        var longest = new string('x', ControlDraft.MaxDescriptionLength);
        Throws<ArgumentException>(() => store.Add(new("Test", Monday, Description: longest + "x"), Monday));
        var valid = store.Add(new(new string('x', 300), Monday, Description: longest), Monday);
        Throws<ArgumentException>(() => store.Snooze(valid.Id, valid.Revision, Monday, Monday));
        Check(store.List().Single() == valid && store.Preferences == prefs, "Invalid write altered state");

        var file = Directory.GetFiles(path, "*.json").Single();
        File.WriteAllText(file + ".tmp", "{");
        Check(store.List().Single() == valid, "Interrupted write replaced the last good state");
        File.WriteAllText(file, "{");
        Throws<JsonException>(() => store.Add(new("Must not overwrite", Monday), Monday));
        Check(File.ReadAllText(file) == "{", "Corrupt state was overwritten");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }
}

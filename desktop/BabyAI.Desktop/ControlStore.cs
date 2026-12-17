using System.Diagnostics;
using System.Text.Json;

namespace BabyAI.Desktop;

internal sealed class ControlStore(string? directory = null, TimeZoneInfo? zone = null)
{
    private const int MaxTasks = 10_000;
    private const int MaxBytes = 24 * 1024 * 1024;
    private static readonly TimeSpan FollowUp = TimeSpan.FromMinutes(15);
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly string _directory = Path.GetFullPath(directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BabyAI", "control"));
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;
    private string FilePath => Path.Combine(_directory, "control.json");

    private sealed record State(int Version, List<ControlTask> Tasks, ControlPreferences Preferences,
        DateOnly? Morning, DateOnly? Evening);

    internal ControlTask[] List() => Locked(state => state.Tasks
        .Where(task => task.Deleted is null).OrderBy(task => task.Due).ToArray());

    internal ControlPreferences Preferences => Locked(state => state.Preferences);

    internal void SavePreferences(ControlPreferences preferences)
    {
        Validate(preferences);
        Locked(state => Save(state with { Preferences = preferences }));
    }

    internal ControlTask Add(ControlDraft draft, DateTimeOffset now) => Locked(state =>
    {
        Validate(draft);
        var id = Guid.NewGuid();
        var task = new ControlTask(id, draft.Title.Trim(), draft.Due, draft.Repeat,
            draft.Important, null, now, 1, TimeZoneInfo.ConvertTime(draft.Due, _zone),
            SeriesId: draft.Repeat == ControlRepeat.None ? null : id, Description: draft.Description.Trim());
        state.Tasks.Add(task);
        Save(state);
        return task;
    });

    internal ControlTask Edit(Guid id, long revision, ControlDraft draft, DateTimeOffset now) =>
        Change(id, revision, now, task =>
        {
            Validate(draft);
            if (draft.Due != task.Due)
                task = Reschedule(task, draft.Due) with { Anchor = TimeZoneInfo.ConvertTime(draft.Due, _zone) };
            // Stale toast actions must not complete a renamed or repurposed task.
            // Keep the alert count so a text edit won't redispatch a past reminder.
            string title = draft.Title.Trim();
            string description = draft.Description.Trim();
            if (title != task.Title || description != task.Description ||
                draft.Repeat != task.Repeat || draft.Important != task.Important)
                task = task with { Delivery = null };
            return task with
            {
                Title = title, Description = description, Repeat = draft.Repeat, Important = draft.Important,
                SeriesId = draft.Repeat == ControlRepeat.None ? null : task.SeriesId ?? task.Id
            };
        });

    internal ControlTask Snooze(Guid id, long revision, DateTimeOffset due, DateTimeOffset now) =>
        Change(id, revision, now, task =>
        {
            ValidateDue(due);
            if (due <= now) throw new ArgumentException("Выберите время в будущем.", nameof(due));
            return Reschedule(task, due);
        });

    private static ControlTask Reschedule(ControlTask task, DateTimeOffset due) =>
        task with { Due = due, Delivery = null, Notified = null, Alerts = 0 };

    internal ControlTask Complete(Guid id, long revision, DateTimeOffset now) =>
        Change(id, revision, now, task => task with { Completed = now, Delivery = null });

    internal ControlTask Reopen(Guid id, long revision, DateTimeOffset now) =>
        Change(id, revision, now, task =>
        {
            // Completing a repeating occurrence already created its successor.
            if (task.Completed is null || task.Repeat != ControlRepeat.None || task.SeriesId is not null)
                throw new InvalidOperationException("Можно вернуть только выполненную разовую задачу.");
            return task with { Completed = null, Delivery = null };
        }, allowCompleted: true);

    internal void Delete(Guid id, long revision, DateTimeOffset now) =>
        Change(id, revision, now, task => task with
        {
            Title = "", Description = "", Deleted = now, Delivery = null
        }, allowCompleted: true);

    private ControlTask Change(Guid id, long revision, DateTimeOffset now,
        Func<ControlTask, ControlTask> change, bool allowCompleted = false) => Locked(state =>
    {
        int index = state.Tasks.FindIndex(task => task.Id == id);
        if (index < 0 || state.Tasks[index] is not { Deleted: null } current ||
            current.Revision != revision || (!allowCompleted && current.Completed is not null))
            throw new InvalidOperationException("Задача уже изменена или удалена. Обновите список.");

        var changed = change(current) with { Updated = now, Revision = checked(revision + 1) };
        state.Tasks[index] = changed;
        if (current.Completed is null && changed.Completed is not null && changed.Repeat != ControlRepeat.None)
            state.Tasks.Add(NextOccurrence(changed, now, state.Preferences));
        Save(state);
        return changed;
    });

    private ControlTask NextOccurrence(ControlTask task, DateTimeOffset now, ControlPreferences preferences)
    {
        // Jump directly to this week/day, even after a long absence. Completing
        // early still advances by at least one full interval from this occurrence.
        var anchor = task.Anchor.DateTime;
        var today = TimeZoneInfo.ConvertTime(now, _zone).Date;
        int interval = task.Repeat == ControlRepeat.Weekly ? 7 : 1;
        int intervals = Math.Max(1, ((today - anchor.Date).Days + interval - 1) / interval);
        for (var local = anchor.AddDays(intervals * interval); ; local = local.AddDays(interval))
        {
            if (task.Repeat == ControlRepeat.Weekdays && !preferences.IsWorkday(DateOnly.FromDateTime(local)))
                continue;

            // Keep the nominal wall time in Anchor. A gap uses the first valid
            // minute just this once, and a repeated hour fires only on its first pass.
            var actual = local;
            while (_zone.IsInvalidTime(actual)) actual = actual.AddMinutes(1);
            var offset = _zone.IsAmbiguousTime(actual)
                ? _zone.GetAmbiguousTimeOffsets(actual).Max() : _zone.GetUtcOffset(actual);
            var due = new DateTimeOffset(actual, offset);
            if (due <= now) continue;
            ValidateDue(due);
            return new ControlTask(Guid.NewGuid(), task.Title, due, task.Repeat, task.Important,
                null, now, 1, new DateTimeOffset(local, offset),
                SeriesId: task.SeriesId ?? task.Id, Description: task.Description);
        }
    }

    internal ControlTask[] ClaimDue(DateTimeOffset now, int limit = 5) => Locked(state =>
    {
        var indices = Enumerable.Range(0, state.Tasks.Count).Where(index =>
        {
            var task = state.Tasks[index];
            return task.Deleted is null && task.Completed is null && task.Due <= now &&
                (task.Alerts == 0 || (task.Important && task.Alerts == 1 &&
                    task.Notified is { } sent && now - sent >= FollowUp));
        }).OrderBy(index => state.Tasks[index].Notified + FollowUp ?? state.Tasks[index].Due)
          .ThenByDescending(index => state.Tasks[index].Important).Take(limit).ToArray();

        var claimed = new ControlTask[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            var task = state.Tasks[indices[i]];
            claimed[i] = state.Tasks[indices[i]] = task with
            {
                Notified = now, Delivery = Guid.NewGuid(), Alerts = task.Alerts + 1,
                Updated = now, Revision = checked(task.Revision + 1)
            };
        }
        // Persist before handing any delivery token to the notification layer.
        if (claimed.Length != 0) Save(state);
        return claimed;
    });

    internal bool ClaimSummary(DateOnly date, bool evening) => Locked(state =>
    {
        if ((evening ? state.Evening : state.Morning) >= date) return false;
        return Save(evening ? state with { Evening = date } : state with { Morning = date });
    });

    private static void Validate(ControlDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Title) || draft.Title.Length > 300 || draft.Title.Any(char.IsControl))
            throw new ArgumentException("Введите название задачи от 1 до 300 символов.", nameof(draft));
        if (!ControlDraft.IsValidDescription(draft.Description))
            throw new ArgumentException("Проверьте длину и символы в описании задачи.", nameof(draft));
        if (!Enum.IsDefined(draft.Repeat))
            throw new ArgumentException("Неизвестный режим повтора.", nameof(draft));
        ValidateDue(draft.Due);
    }

    private static void ValidateDue(DateTimeOffset due)
    {
        if (due.Year is 1 or 9999)
            throw new ArgumentOutOfRangeException(nameof(due), "Проверьте дату напоминания.");
    }

    private static void Validate(ControlPreferences preferences)
    {
        if (preferences.WorkDays is < 1 or > 127 || preferences.WorkStart >= preferences.WorkEnd)
            throw new ArgumentException("Выберите рабочие дни и укажите время начала раньше окончания.",
                nameof(preferences));
    }

    // Lock a stable sidecar because replacing the JSON changes its file identity.
    // Every operation rereads the latest complete state under this same lock.
    private T Locked<T>(Func<State, T> action)
    {
        Directory.CreateDirectory(_directory);
        using var lease = AcquireLock();
        State state;
        try
        {
            using var input = File.OpenRead(FilePath);
            if (input.Length > MaxBytes) throw new InvalidDataException("Слишком большой файл задач.");
            state = JsonSerializer.Deserialize<State>(input, Json)
                ?? throw new InvalidDataException("Пустой файл задач.");
            if (state.Version != 1 || state.Tasks.Count > MaxTasks ||
                state.Tasks.Any(task => task is null || task.Id == Guid.Empty || task.Revision < 1 ||
                                        !ControlDraft.IsValidDescription(task.Description)) ||
                state.Tasks.Select(task => task.Id).Distinct().Count() != state.Tasks.Count)
                throw new InvalidDataException("Неверный формат локального списка задач.");
            Validate(state.Preferences);
        }
        catch (FileNotFoundException)
        {
            state = new(1, [], ControlPreferences.Default, null, null);
        }
        return action(state);
    }

    private FileStream AcquireLock()
    {
        var path = Path.Combine(_directory, "control.lock");
        var wait = Stopwatch.StartNew();
        while (true)
        {
            try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 or 11 &&
                                         wait.Elapsed < TimeSpan.FromSeconds(3))
            {
                Thread.Sleep(15);
            }
        }
    }

    private bool Save(State state)
    {
        if (state.Tasks.Count > MaxTasks) throw new IOException("Достигнут лимит локальных задач.");
        var data = JsonSerializer.SerializeToUtf8Bytes(state, Json);
        if (data.Length > MaxBytes) throw new IOException("Достигнут лимит файла задач.");
        string temporary = FilePath + ".tmp";
        using (var stream = File.Open(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(data);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, FilePath, overwrite: true);
        return true;
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private static TimePicker ControlClock(string label, TimeSpan time)
    {
        var picker = new TimePicker
        {
            Header = label, ClockIdentifier = "24HourClock", Time = time, MinuteIncrement = 1,
            Language = "ru-RU", MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(picker, label);
        return picker;
    }

    private void ShowControlEditor(string heading, StackPanel body, Action save, string saveLabel = "Сохранить")
    {
        void Cancel()
        {
            ControlHasUnsavedChanges = false;
            ShowControlList();
        }
        var header = ControlRow(false, ControlLabel(heading, 22, bold: true), ControlButton("Отмена", Cancel));
        var submit = ControlButton(saveLabel, save, accent: true);
        submit.MinHeight = 42;
        body.Children.Add(submit);
        ShowControlScreen(header, body, editing: true);
    }

    private ControlTask ControlEditVersion(ControlTask original)
    {
        // A reminder may arrive while typing. Accept only delivery-only revisions.
        // The store still compares that revision under its write lock.
        var current = _controlStore.List().FirstOrDefault(t => t.Id == original.Id);
        if (current is null || current.Alerts <= original.Alerts ||
            current.Revision - original.Revision != current.Alerts - original.Alerts)
            return original;
        var alerted = original with
        {
            Revision = current.Revision, Updated = current.Updated, Notified = current.Notified,
            Delivery = current.Delivery, Alerts = current.Alerts,
        };
        return current == alerted ? current : original;
    }

    private void EditControlTask(ControlTask? task, bool transfer = false)
    {
        if (task?.Completed is not null || (transfer && task is null)) return;
        var now = DateTimeOffset.Now;
        var suggested = now.LocalDateTime.AddMinutes(30);
        var original = task?.Due.LocalDateTime;
        var local = original is null || (transfer && task!.Due <= now) ? suggested : original.Value;
        var date = new CalendarDatePicker
        {
            Header = "Дата", Language = "ru-RU", Date = new DateTimeOffset(local.Date),
            FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday,
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0,
        };
        AutomationProperties.SetName(date, "Дата напоминания");
        var time = ControlClock("Время", new TimeSpan(local.Hour, local.Minute, 0));
        var title = new TextBox
        {
            Header = "Задача", PlaceholderText = "Что нужно сделать?", MaxLength = 300,
            Text = task?.Title ?? "", TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, MinWidth = 0,
            CornerRadius = new CornerRadius(8), Background = ControlBrush(0xff22242e),
            BorderBrush = ControlBrush(0x43b9b3dc), Padding = new Thickness(12, 9, 12, 9),
        };
        var description = new TextBox
        {
            Header = "Описание (необязательно)", PlaceholderText = "Добавьте детали задачи",
            Text = task?.Description ?? "", MaxLength = ControlDraft.MaxDescriptionLength,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 0, MinHeight = 90, MaxHeight = 154,
            CornerRadius = new CornerRadius(8), Background = ControlBrush(0xff22242e),
            BorderBrush = ControlBrush(0x43b9b3dc), Padding = new Thickness(12, 9, 12, 9),
        };
        AutomationProperties.SetName(title, "Название задачи");
        AutomationProperties.SetName(description, "Описание задачи");
        ScrollViewer.SetVerticalScrollBarVisibility(description, ScrollBarVisibility.Auto);
        var repeats = Enum.GetValues<ControlRepeat>();
        var repeat = new ComboBox
        {
            Header = "Повтор", ItemsSource = repeats.Select(ControlRepeatLabel).ToArray(),
            SelectedIndex = Array.IndexOf(repeats, task?.Repeat ?? ControlRepeat.None),
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0,
        };
        var important = new CheckBox { Content = "Важная задача", IsChecked = task?.Important ?? false };
        var body = new StackPanel { Spacing = 12 };
        if (transfer)
        {
            body.Children.Add(ControlLabel(task!.Title, 18, bold: true));
            if (task.Description.Length != 0)
                body.Children.Add(ControlLabel(task.Description, 14, ControlMuted));
            body.Children.Add(ControlLabel("Текущий срок · " + ControlWhen(task.Due, now), 13, ControlMuted));
        }
        else
        {
            title.Loaded += (_, _) => { title.Focus(FocusState.Programmatic); title.Select(title.Text.Length, 0); };
            body.Children.Add(title);
            body.Children.Add(description);
        }
        body.Children.Add(ControlRow(true, date, time));
        if (transfer)
        {
            if (task!.Repeat != ControlRepeat.None)
                body.Children.Add(ControlLabel("Перенос изменит только этот срок. График следующих повторов сохранится.", 13, ControlMuted));
        }
        else
        {
            body.Children.Add(repeat);
            var repeatHint = ControlLabel("Следующее напоминание появится после выполнения задачи.", 12, ControlMuted);
            void UpdateHint() => repeatHint.Visibility = repeat.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
            repeat.SelectionChanged += (_, _) => UpdateHint();
            UpdateHint();
            body.Children.Add(repeatHint);
            body.Children.Add(important);
            body.Children.Add(ControlLabel("Если важная задача останется без ответа, UNIX напомнит ещё раз через 15 минут.", 12, ControlMuted));
        }

        void Save()
        {
            var name = title.Text.Trim();
            if (!transfer && (name.Length == 0 || name.Any(char.IsControl)))
            {
                ControlFeedback("Введите название задачи в одну строку.", error: true);
                title.Focus(FocusState.Programmatic);
                return;
            }
            if (!transfer && !ControlDraft.IsValidDescription(description.Text))
            {
                ControlFeedback("Уберите служебные символы или сократите описание до 1000 знаков.", error: true);
                description.Focus(FocusState.Programmatic);
                return;
            }
            if (date.Date is not { } chosen || repeat.SelectedIndex < 0)
            {
                ControlFeedback("Выберите дату и режим повтора.", error: true);
                return;
            }
            var when = chosen.Date + time.Time;
            if (TimeZoneInfo.Local.IsInvalidTime(when) || TimeZoneInfo.Local.IsAmbiguousTime(when))
            {
                ControlFeedback("Из-за перевода часов этот срок пропущен или неоднозначен. Выберите другое время.", error: true);
                return;
            }
            // Editing a title shouldn't round an existing reminder or shift the repeat anchor.
            var due = original is { } old && old.Date == when.Date && old.Hour == when.Hour && old.Minute == when.Minute
                ? task!.Due : new DateTimeOffset(when);
            if (transfer)
            {
                MoveControlTask(ControlEditVersion(task!), due);
                return;
            }
            var savedAt = DateTimeOffset.Now;
            if (due <= savedAt && due != task?.Due)
            {
                ControlFeedback("Выберите будущую дату и время для напоминания.", error: true);
                return;
            }
            var draft = new ControlDraft(name, due, repeats[repeat.SelectedIndex], important.IsChecked == true,
                Description: description.Text.Trim());
            SaveControlChange(() => task is null
                ? _controlStore.Add(draft, savedAt).Id
                : _controlStore.Edit(task.Id, ControlEditVersion(task).Revision, draft, savedAt).Id,
                task is null ? "Задача добавлена." : "Изменения сохранены.");
        }
        ShowControlEditor(transfer ? "Изменить срок" : task is null ? "Новое напоминание" : "Изменить напоминание",
            body, Save, transfer ? "Перенести" : "Сохранить");
    }

    private void EditControlSchedule(ControlPreferences previous)
    {
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(ControlLabel("Рабочие дни", 14, bold: true));
        var days = new ToggleButton[7];
        for (int i = 0; i < days.Length; i++)
        {
            var day = (DayOfWeek)((i + 1) % 7);
            var name = ControlCulture.DateTimeFormat.GetDayName(day);
            days[i] = new ToggleButton
            {
                Content = ControlCulture.TextInfo.ToTitleCase(ControlCulture.DateTimeFormat.GetAbbreviatedDayName(day)),
                IsChecked = (previous.WorkDays & (1 << (int)day)) != 0, MinWidth = 0,
                Padding = new Thickness(1, 6, 1, 6), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = true,
            };
            AutomationProperties.SetName(days[i], name);
            ToolTipService.SetToolTip(days[i], name);
        }
        body.Children.Add(ControlRow(true, days));
        var start = ControlClock("Начало дня", previous.WorkStart.ToTimeSpan());
        var end = ControlClock("Конец дня", previous.WorkEnd.ToTimeSpan());
        body.Children.Add(ControlRow(true, start, end));
        body.Children.Add(ControlLabel("«Перед уходом» означает за 15 минут до конца дня. При переносе из итогов дня UNIX предложит начало следующего рабочего дня.", 12, ControlMuted));

        ToggleSwitch AddOption(string text, string hint, bool enabled)
        {
            var toggle = new ToggleSwitch
            {
                IsOn = enabled, OffContent = "", OnContent = "", MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(toggle, text);
            var description = new StackPanel { Spacing = 4 };
            description.Children.Add(ControlLabel(text, 14, bold: true));
            description.Children.Add(ControlLabel(hint, 12, ControlMuted));
            body.Children.Add(ControlTile(ControlRow(false, description, toggle)));
            return toggle;
        }
        var suggestions = AddOption("Предложения в чате",
            "UNIX предложит создать напоминание, если заметит задачу в сообщении.", previous.Suggestions);
        var summaries = AddOption("Сводки рабочего дня",
            "В начале дня — план, в конце — итоги и перенос незавершённых задач.", previous.Summaries);

        void Save()
        {
            int mask = 0;
            for (int i = 0; i < days.Length; i++)
                if (days[i].IsChecked == true) mask |= 1 << ((i + 1) % 7);
            if (mask == 0 || start.Time >= end.Time)
            {
                ControlFeedback("Выберите рабочие дни. Конец дня должен быть позже начала.", error: true);
                return;
            }
            if (_controlStore.Preferences != previous)
            {
                ControlFeedback("Настройки уже изменились. Нажмите «Отмена» и откройте их заново.", error: true);
                return;
            }
            var prefs = new ControlPreferences(TimeOnly.FromTimeSpan(start.Time), TimeOnly.FromTimeSpan(end.Time),
                mask, suggestions.IsOn, summaries.IsOn);
            SaveControlChange(() => { _controlStore.SavePreferences(prefs); return null; }, "Настройки сохранены.");
        }
        ShowControlEditor("График и уведомления", body, Save);
    }
}

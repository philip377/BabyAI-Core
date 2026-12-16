using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private enum ControlCategory { Today, Upcoming, Overdue, Repeating, Completed }

    private static readonly CultureInfo ControlCulture = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly string[] ControlCategoryNames =
        ["Сегодня", "Предстоящие", "Просроченные", "Повторяющиеся", "Выполненные"];
    private const int ControlPageSize = 30;
    private ControlCategory _controlCategory;
    private bool _controlEvening;
    private Guid? _controlSelection;
    private int _controlPage;
    private TextBlock? _controlNotice;
    private ScrollViewer? _controlScroll;
    private ControlTask[]? _controlSnapshot;
    private DateTimeOffset _controlViewedAt;
    private ControlPreferences? _controlSchedule;
    private bool ControlHasUnsavedChanges { get; set; }

    private void RenderControlPanel(Guid? focusId = null, bool reschedule = false, bool evening = false)
    {
        if (ControlHasUnsavedChanges)
        {
            ControlFeedback("Сначала сохраните изменения или нажмите «Отмена».", error: true);
            return;
        }

        _controlCategory = ControlCategory.Today;
        _controlEvening = evening;
        _controlSelection = focusId;
        _controlPage = 0;
        ShowControlList(locate: focusId.HasValue, reschedule: reschedule);
    }

    private void RefreshControlPanelIfVisible()
    {
        if (ControlSurface.Visibility != Visibility.Visible || ControlHasUnsavedChanges) return;
        // A reminder poll must not rebuild a form, steal keyboard focus or reset the scroll position.
        ShowControlList(refresh: true);
    }

    private static ControlCategory ControlBucket(ControlTask task, DateTimeOffset now) =>
        task.Completed.HasValue ? ControlCategory.Completed :
        task.Due <= now ? ControlCategory.Overdue :
        task.Due.LocalDateTime.Date == now.LocalDateTime.Date ? ControlCategory.Today : ControlCategory.Upcoming;

    private static string ControlRepeatLabel(ControlRepeat repeat) => repeat switch
    {
        ControlRepeat.Daily => "Каждый день",
        ControlRepeat.Weekdays => "По рабочим дням",
        ControlRepeat.Weekly => "Каждую неделю",
        _ => "Без повтора",
    };

    private static string ControlWhen(DateTimeOffset due, DateTimeOffset now)
    {
        var local = due.LocalDateTime;
        var day = (local.Date - now.LocalDateTime.Date).Days switch
        {
            0 => "Сегодня",
            1 => "Завтра",
            -1 => "Вчера",
            _ => local.ToString(local.Year == now.LocalDateTime.Year ? "d MMM" : "d MMM yyyy", ControlCulture),
        };
        return $"{day} · {local:HH:mm}";
    }

    private void ShowControlList(bool locate = false, bool reschedule = false, bool refresh = false,
        string? message = null, bool keepScroll = false)
    {
        try
        {
            var now = DateTimeOffset.Now;
            var tasks = _controlStore.List();
            var schedule = _controlStore.Preferences;
            if (refresh && _controlSnapshot is not null && _controlSchedule == schedule
                && _controlViewedAt.LocalDateTime.Date == now.LocalDateTime.Date
                && _controlViewedAt.Offset == now.Offset && _controlSnapshot.SequenceEqual(tasks)
                && tasks.All(t => ControlBucket(t, now) == ControlBucket(t, _controlViewedAt))) return;

            var selected = tasks.FirstOrDefault(t => t.Id == _controlSelection);
            if (locate && selected is null)
                message = "Задача больше недоступна.";
            if (selected is null) _controlSelection = null;
            else if (locate)
            {
                _controlCategory = ControlBucket(selected, now);
                if (reschedule && selected.Completed is null)
                {
                    EditControlTask(selected, transfer: true);
                    return;
                }
                if (reschedule) message = "Эта задача уже выполнена.";
            }

            var counts = new int[ControlCategoryNames.Length];
            foreach (var task in tasks)
            {
                counts[(int)ControlBucket(task, now)]++;
                if (task.Completed is null && task.Repeat != ControlRepeat.None)
                    counts[(int)ControlCategory.Repeating]++;
            }
            bool Matches(ControlTask task)
            {
                if (_controlEvening)
                    return ControlBucket(task, now) is ControlCategory.Today or ControlCategory.Overdue;
                return _controlCategory == ControlCategory.Repeating
                    ? task.Completed is null && task.Repeat != ControlRepeat.None
                    : ControlBucket(task, now) == _controlCategory;
            }
            var matches = tasks.Where(Matches);
            var results = !_controlEvening && _controlCategory == ControlCategory.Completed
                ? matches.OrderByDescending(t => t.Completed).ToArray()
                : matches.OrderBy(t => t.Due).ThenByDescending(t => t.Important).ToArray();

            int position = Array.FindIndex(results, item => item.Id == _controlSelection);
            if (position < 0) _controlSelection = null;
            else _controlPage = position / ControlPageSize;
            int lastPage = Math.Max(0, results.Length - 1) / ControlPageSize;
            _controlPage = Math.Clamp(_controlPage, 0, lastPage);

            var body = new StackPanel { Spacing = 10 };
            var title = new StackPanel { Spacing = 2 };
            title.Children.Add(ControlLabel("Контроль", 20, bold: true));
            title.Children.Add(ControlLabel(now.LocalDateTime.ToString("dddd, d MMMM", ControlCulture), 12, ControlMuted));
            var header = ControlRow(false, title,
                ControlButton("Добавить", () => EditControlTask(null), accent: true),
                ControlButton("График и уведомления", () => EditControlSchedule(schedule), "\uE713"),
                ControlButton("Вернуться в чат", CloseControlPanel, "\uE8BB"));
            if (_controlEvening)
            {
                body.Children.Add(ControlRow(false, ControlLabel("Итоги дня", 17, bold: true),
                    ControlButton("К списку", () => SelectControlCategory(_controlCategory))));
                body.Children.Add(ControlLabel(
                    $"Выполнено сегодня — {tasks.Count(t => t.Completed?.LocalDateTime.Date == now.LocalDateTime.Date)}. " +
                    $"Осталось на сегодня — {counts[(int)ControlCategory.Today]}. " +
                    $"Просрочено — {counts[(int)ControlCategory.Overdue]}.", 13, ControlMuted));
            }
            else
            {
                var filter = new ComboBox
                {
                    ItemsSource = ControlCategoryNames.Select((name, i) => $"{name}  ·  {counts[i]}").ToArray(),
                    SelectedIndex = (int)_controlCategory, MinWidth = 0, FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                AutomationProperties.SetName(filter, "Раздел задач");
                filter.SelectionChanged += (_, _) =>
                {
                    if (filter.IsLoaded && filter.SelectedIndex >= 0 && filter.SelectedIndex != (int)_controlCategory)
                        SelectControlCategory((ControlCategory)filter.SelectedIndex);
                };
                body.Children.Add(ControlRow(false, filter,
                    ControlButton("Итоги дня", () => SelectControlCategory(_controlCategory, evening: true))));
                if (_controlCategory == ControlCategory.Today && counts[(int)ControlCategory.Overdue] > 0)
                {
                    var overdue = ControlButton($"Просроченные  ·  {counts[(int)ControlCategory.Overdue]}",
                        () => SelectControlCategory(ControlCategory.Overdue));
                    overdue.Background = ControlBrush(0x18ffa269);
                    overdue.BorderBrush = ControlBrush(0x48ffb899);
                    body.Children.Add(overdue);
                }
            }

            if (results.Length == 0)
            {
                var empty = new StackPanel { Spacing = 10, Padding = new Thickness(12, 20, 12, 20) };
                string hint = _controlEvening ? "На сегодня всё выполнено" : _controlCategory switch
                {
                    ControlCategory.Today => "До конца дня задач нет",
                    ControlCategory.Upcoming => "На будущие дни задач нет",
                    ControlCategory.Overdue => "Просроченных задач нет",
                    ControlCategory.Repeating => "Задач с повтором нет",
                    _ => "Выполненных задач пока нет",
                };
                empty.Children.Add(ControlLabel(hint, 16, bold: true));
                if (!_controlEvening && _controlCategory is ControlCategory.Today or ControlCategory.Upcoming)
                    empty.Children.Add(ControlLabel("Нажмите «Добавить» или напишите в чате «Напомни завтра в 10:00 проверить почту».", 13, ControlMuted));
                body.Children.Add(ControlTile(empty));
            }
            foreach (var task in results.Skip(_controlPage * ControlPageSize).Take(ControlPageSize))
                body.Children.Add(ControlTaskCard(task, now, schedule, focus: !refresh && task.Id == _controlSelection));
            if (lastPage > 0)
            {
                void TurnPage(int delta)
                {
                    _controlSelection = null;
                    _controlPage += delta;
                    ShowControlList();
                }
                var previous = ControlButton("Назад", () => TurnPage(-1));
                var next = ControlButton("Далее", () => TurnPage(1));
                previous.IsEnabled = _controlPage > 0;
                next.IsEnabled = _controlPage < lastPage;
                var page = ControlLabel($"{_controlPage + 1} / {lastPage + 1}", 13, ControlMuted);
                page.HorizontalAlignment = HorizontalAlignment.Center;
                body.Children.Add(ControlRow(true, previous, page, next));
            }

            _controlSnapshot = tasks;
            _controlViewedAt = now;
            _controlSchedule = schedule;
            ShowControlScreen(header, body, preserveScroll: refresh || keepScroll);
            if (message is not null) ControlFeedback(message);
        }
        catch (Exception)
        {
            _controlSnapshot = null;
            const string error = "Не удалось загрузить задачи. Проверьте доступ к локальному хранилищу.";
            if (refresh && _controlNotice is not null) { ControlFeedback(error, error: true); return; }
            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(ControlLabel(error, 14, ControlWarning));
            body.Children.Add(ControlButton("Повторить", () => ShowControlList(locate, reschedule)));
            ShowControlScreen(ControlRow(false, ControlLabel("Контроль", 20, bold: true),
                ControlButton("Вернуться в чат", CloseControlPanel, "\uE8BB")), body);
        }
    }

    private void SelectControlCategory(ControlCategory category, bool evening = false)
    {
        _controlCategory = category;
        _controlEvening = evening;
        _controlPage = 0;
        _controlSelection = null;
        ShowControlList();
    }

    private Border ControlTaskCard(ControlTask task, DateTimeOffset now, ControlPreferences schedule, bool focus)
    {
        bool expanded = task.Id == _controlSelection;
        var card = new StackPanel { Spacing = 8 };
        var summary = new StackPanel { Spacing = 4 };
        var title = ControlLabel(task.Title, 15, bold: true);
        if (!expanded) { title.MaxLines = 2; title.TextTrimming = TextTrimming.CharacterEllipsis; }
        summary.Children.Add(title);
        bool late = ControlBucket(task, now) == ControlCategory.Overdue;
        var time = task.Completed is { } finished ? "Выполнено · " + ControlWhen(finished, now)
            : (late ? "Просрочено · " : "") + ControlWhen(task.Due, now);
        var details = time + (task.Important ? "  ·  Важно" : "") +
            (task.Repeat == ControlRepeat.None ? "" : "  ·  " + ControlRepeatLabel(task.Repeat));
        summary.Children.Add(ControlLabel(details, 12, late ? ControlWarning : task.Important ? ControlAccent : ControlMuted));

        var toggle = ControlButton($"{task.Title}. {details}. {(expanded ? "Свернуть" : "Показать действия")}", () =>
        {
            _controlSelection = expanded ? null : task.Id;
            ShowControlList(keepScroll: expanded);
        });
        toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        toggle.Content = ControlRow(false, summary,
            new FontIcon { Glyph = expanded ? "\uE70E" : "\uE70D", FontSize = 12, Foreground = ControlBrush(ControlMuted) });
        toggle.Background = ControlBrush(0x00000000);
        toggle.BorderThickness = new Thickness(0);
        toggle.Padding = new Thickness(4);
        card.Children.Add(toggle);
        if (_controlEvening)
        {
            var next = ControlNextWorkday(schedule, now);
            card.Children.Add(ControlButton("Перенести · " + ControlWhen(next, now), () =>
            {
                if (_controlStore.Preferences != schedule || ControlNextWorkday(schedule, DateTimeOffset.Now) != next)
                {
                    ShowControlList(message: "График изменился. Проверьте новое время.");
                    return;
                }
                MoveControlTask(task, next);
            }, accent: true));
        }

        if (expanded)
        {
            var actions = new StackPanel { Spacing = 8 };
            var confirm = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            var delete = ControlButton("Удалить задачу", () =>
            {
                actions.Visibility = Visibility.Collapsed;
                confirm.Visibility = Visibility.Visible;
                confirm.StartBringIntoView();
            }, "\uE74D");
            if (task.Completed is null)
            {
                var complete = ControlButton("Выполнить", () => SaveControlChange(
                    () => { _controlStore.Complete(task.Id, task.Revision, DateTimeOffset.Now); return null; },
                    "Задача выполнена."), accent: true);
                actions.Children.Add(ControlRow(false, complete,
                    ControlButton("Перенести", () => EditControlTask(task, transfer: true)),
                    ControlButton("Изменить задачу", () => EditControlTask(task), "\uE70F"), delete));
                actions.Children.Add(ControlLabel("Напомнить через", 12, ControlMuted));
                Button Delay(int minutes) => ControlButton(minutes == 60 ? "1 час" : $"{minutes} мин",
                    () => MoveControlTask(task, DateTimeOffset.Now.AddMinutes(minutes)));
                actions.Children.Add(ControlRow(true, Delay(5), Delay(15), Delay(60)));
            }
            else
            {
                actions.Children.Add(ControlRow(false,
                    ControlLabel($"Срок · {ControlWhen(task.Due, now)}", 12, ControlMuted), delete));
            }
            confirm.Children.Add(ControlLabel(task.Completed is null && task.Repeat != ControlRepeat.None
                ? "Удалить задачу и отменить будущие повторы?" : "Удалить эту задачу?", 14, ControlWarning));
            confirm.Children.Add(ControlRow(true,
                ControlButton("Отмена", () =>
                {
                    confirm.Visibility = Visibility.Collapsed;
                    actions.Visibility = Visibility.Visible;
                    delete.Focus(FocusState.Programmatic);
                }),
                ControlButton("Удалить", () => SaveControlChange(
                    () => { _controlStore.Delete(task.Id, task.Revision, DateTimeOffset.Now); return null; },
                    "Задача удалена."))));
            card.Children.Add(actions);
            card.Children.Add(confirm);
        }
        var tile = ControlTile(card, expanded);
        if (focus)
        {
            tile.Loaded += (_, _) =>
            {
                toggle.Focus(FocusState.Programmatic);
                tile.StartBringIntoView();
            };
        }
        return tile;
    }

    private static DateTimeOffset ControlNextWorkday(ControlPreferences preferences, DateTimeOffset now)
    {
        var date = DateOnly.FromDateTime(now.LocalDateTime);
        for (int i = 1; i <= 7; i++)
        {
            if (!preferences.IsWorkday(date.AddDays(i))) continue;
            var start = date.AddDays(i).ToDateTime(preferences.WorkStart);
            while (TimeZoneInfo.Local.IsInvalidTime(start)) start = start.AddMinutes(1);
            return new DateTimeOffset(start);
        }
        throw new InvalidOperationException();
    }

    private void MoveControlTask(ControlTask task, DateTimeOffset due)
    {
        var now = DateTimeOffset.Now;
        if (due <= now) { ControlFeedback("Для переноса выберите время в будущем.", error: true); return; }
        SaveControlChange(() =>
        {
            _controlStore.Snooze(task.Id, task.Revision, due, now);
            return _controlEvening ? null : task.Id;
        }, "Новый срок · " + ControlWhen(due, now));
    }

    private void SaveControlChange(Func<Guid?> persist, string message)
    {
        Guid? focusId;
        try { focusId = persist(); }
        catch (InvalidOperationException)
        {
            if (ControlHasUnsavedChanges)
                ControlFeedback("Задача изменилась. Скопируйте нужные правки, нажмите «Отмена» и откройте задачу заново.", error: true);
            else
                ShowControlList(message: "Задача изменилась. Проверьте обновлённый список.");
            return;
        }
        catch (ArgumentException)
        {
            ControlFeedback("Проверьте название, дату и время. Изменения не сохранены.", error: true);
            return;
        }
        catch (Exception)
        {
            ControlFeedback("Не удалось сохранить изменения. Проверьте доступ к локальному хранилищу.", error: true);
            return;
        }
        ControlHasUnsavedChanges = false;
        _controlSelection = focusId;
        if (focusId.HasValue) _controlEvening = false;
        try { ControlChanged(); }
        catch (Exception) { message += " Не удалось обновить уведомления."; }
        ShowControlList(locate: focusId.HasValue, message: message);
    }

    private void ShowControlScreen(FrameworkElement header, StackPanel body,
        bool editing = false, bool preserveScroll = false)
    {
        var oldOffset = preserveScroll ? _controlScroll?.VerticalOffset ?? 0 : 0;
        var pane = new Grid { RowSpacing = 10, MaxWidth = 780 };
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = new StackPanel { Spacing = 6 };
        top.Children.Add(header);
        var notice = ControlLabel("", 13, ControlAccent);
        notice.Visibility = Visibility.Collapsed;
        notice.MaxLines = 4;
        notice.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
        top.Children.Add(notice);
        pane.Children.Add(top);
        body.Margin = new Thickness(0, 0, 8, 6);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = body,
        };
        if (oldOffset > 0) scroll.Loaded += (_, _) => scroll.ChangeView(null, oldOffset, null, true);
        Grid.SetRow(scroll, 1);
        pane.Children.Add(scroll);
        _controlNotice = notice;
        _controlScroll = scroll;
        ControlHasUnsavedChanges = editing;
        ControlSurface.Children.Clear();
        ControlSurface.Children.Add(pane);
        ControlSurface.Visibility = Visibility.Visible;
    }

    private void ControlFeedback(string message, bool error = false)
    {
        if (_controlNotice is null) return;
        _controlNotice.Text = message;
        ToolTipService.SetToolTip(_controlNotice, message);
        _controlNotice.Foreground = ControlBrush(error ? ControlWarning : ControlAccent);
        _controlNotice.Visibility = Visibility.Visible;
    }

    private const uint ControlMuted = 0xffb3bbd1;
    private const uint ControlAccent = 0xffc0cbff;
    private const uint ControlWarning = 0xffffb899;

    private static SolidColorBrush ControlBrush(uint color) => new(Color.FromArgb((byte)(color >> 24),
        (byte)(color >> 16), (byte)(color >> 8), (byte)color));

    private static TextBlock ControlLabel(string text, double size, uint color = 0xfff3f5ff, bool bold = false)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = ControlBrush(color),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (bold) label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return label;
    }

    private static Border ControlTile(FrameworkElement content, bool selected = false) => new()
    {
        Child = content, CornerRadius = new CornerRadius(14), Padding = new Thickness(10),
        Background = ControlBrush(selected ? 0x197e93ffu : 0x0affffffu),
        BorderBrush = ControlBrush(selected ? 0x908fa2ffu : 0x1bffffffu), BorderThickness = new Thickness(1),
    };

    // The leading column takes the remaining space unless all columns share it equally.
    private static Grid ControlRow(bool equal, params FrameworkElement[] items)
    {
        var row = new Grid { ColumnSpacing = 6 };
        for (int i = 0; i < items.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = equal || i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
            Grid.SetColumn(items[i], i);
            row.Children.Add(items[i]);
        }
        return row;
    }

    private Button ControlButton(string label, Action click, string? icon = null, bool accent = false)
    {
        var button = new Button
        {
            Content = icon is null ? ControlLabel(label, 13, bold: accent)
                : new FontIcon { Glyph = icon, FontSize = 14, FontFamily = new FontFamily("Segoe MDL2 Assets") },
            CornerRadius = new CornerRadius(9), MinHeight = 34, MinWidth = 0,
            Padding = new Thickness(9, 5, 9, 5), HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center, UseSystemFocusVisuals = true,
            Background = ControlBrush(accent ? 0x49798effu : 0x0effffffu),
            BorderBrush = ControlBrush(accent ? 0x798fa2ffu : 0x1cffffffu),
        };
        AutomationProperties.SetName(button, label);
        if (icon is not null) { button.Width = 34; ToolTipService.SetToolTip(button, label); }
        button.Click += (_, _) =>
        {
            try { click(); }
            catch (Exception) { ControlFeedback("Не удалось выполнить действие. Повторите попытку.", error: true); }
        };
        return button;
    }
}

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
        task.Due < now ? ControlCategory.Overdue :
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

    private readonly TimeProvider _controlClock = TimeProvider.System;
    private ControlLayout _controlLayout;
    private enum ControlLayout { Small, Inline, Split, Wide }
    private Grid? _controlListHost;
    private bool ControlSplit => _controlLayout >= ControlLayout.Split;

    private void ControlSurface_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateControlLayout(e.NewSize.Width);

    private void UpdateControlLayout(double width)
    {
        if (width <= 0) return;
        var layout = width switch
        {
            >= 1130 => ControlLayout.Wide,
            >= 900 => ControlLayout.Split,
            >= 590 => ControlLayout.Inline,
            _ => ControlLayout.Small,
        };
        if (layout == _controlLayout) return;
        _controlLayout = layout;
        if (_controlListHost is not null && !ControlHasUnsavedChanges && ControlSurface.Visibility == Visibility.Visible)
            ShowControlList(keepScroll: true);
    }

    private static bool ControlNow(ControlTask task, DateTimeOffset now) =>
        !task.Completed.HasValue && task.Due <= now && now - task.Due < TimeSpan.FromMinutes(1);

    private static bool InControlCategory(ControlTask task, DateTimeOffset now, ControlCategory category) =>
        category switch
        {
            ControlCategory.Today => task.Due.LocalDateTime.Date == now.LocalDateTime.Date,
            ControlCategory.Repeating => task.Completed is null && task.Repeat != ControlRepeat.None,
            _ => ControlBucket(task, now) == category,
        };

    private FrameworkElement ControlHeader(DateTimeOffset now, ControlPreferences schedule)
    {
        bool small = _controlLayout == ControlLayout.Small;
        var title = new StackPanel { Spacing = 1 };
        title.Children.Add(ControlLabel("Контроль", small ? 26 : 33, bold: true));
        var settings = new MenuFlyout();
        var summary = new MenuFlyoutItem { Text = "Итоги дня", Icon = new FontIcon { Glyph = "\uE9D9" } };
        summary.Click += (_, _) => SelectControlCategory(_controlCategory, evening: true);
        var hours = new MenuFlyoutItem { Text = "График и уведомления", Icon = new FontIcon { Glyph = "\uE713" } };
        hours.Click += (_, _) => EditControlSchedule(schedule);
        settings.Items.Add(summary);
        settings.Items.Add(hours);
        var date = new Button
        {
            Padding = new Thickness(0, 0, 5, 0), MinHeight = 24, Background = ControlBrush(0), BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left, Flyout = settings,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { ControlLabel("Сегодня, " + now.LocalDateTime.ToString("d MMMM", ControlCulture), small ? 13 : 16, ControlMuted),
                    ControlIcon("\uE70D", 10, ControlMuted) },
            },
        };
        const string menu = "Итоги дня, график и уведомления";
        AutomationProperties.SetName(date, menu);
        ToolTipService.SetToolTip(date, menu);
        title.Children.Add(date);
        var create = ControlActionButton("Напоминание", "\uE710", () => EditControlTask(null), primary: true);
        AutomationProperties.SetName(create, "Добавить напоминание");
        if (small)
        {
            create.Content = ControlIcon("\uE710");
            ToolTipService.SetToolTip(create, "Добавить напоминание");
            create.Width = 46;
        }
        else create.Width = 194;
        return ControlRow(false, title, create);
    }

    private FrameworkElement ControlTabs(int[] counts)
    {
        if (_controlLayout == ControlLayout.Small)
        {
            var filter = new ComboBox
            {
                ItemsSource = ControlCategoryNames.Select((name, i) => $"{name}  ·  {counts[i]}").ToArray(),
                SelectedIndex = (int)_controlCategory, MinWidth = 0, FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(filter, "Раздел задач");
            filter.SelectionChanged += (_, _) =>
            {
                if (filter.IsLoaded && filter.SelectedIndex >= 0 && filter.SelectedIndex != (int)_controlCategory)
                    SelectControlCategory((ControlCategory)filter.SelectedIndex);
            };
            return filter;
        }
        var tabs = new Grid { Padding = new Thickness(3), CornerRadius = new CornerRadius(10), Background = ControlBrush(0xff1d1f29),
            BorderBrush = ControlBrush(0xff333540), BorderThickness = new Thickness(1), ColumnSpacing = 2 };
        foreach (var category in new[] { ControlCategory.Today, ControlCategory.Upcoming, ControlCategory.Overdue,
                     ControlCategory.Completed, ControlCategory.Repeating })
        {
            bool active = category == _controlCategory;
            bool icon = category == ControlCategory.Repeating && _controlLayout != ControlLayout.Wide;
            var text = ControlCategoryNames[(int)category];
            string help = $"{text} · {counts[(int)category]}";
            var tab = ControlFlatButton(text, () => SelectControlCategory(category));
            tab.Height = 39;
            tab.CornerRadius = new CornerRadius(7);
            tab.Content = icon ? ControlIcon("\uE8EE", 16) : ControlLabel(text, 15, active ? 0xffffffffu : 0xffd0d0de);
            if (active)
            {
                tab.Background = ControlPrimaryBrush();
                tab.BorderBrush = ControlBrush(0x55c7bcff);
                AutomationProperties.SetItemStatus(tab, "Выбрано");
            }
            ToolTipService.SetToolTip(tab, help);
            AutomationProperties.SetName(tab, help);
            tabs.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = icon ? new GridLength(40) : new GridLength(category == ControlCategory.Today ? 0.78 : 1, GridUnitType.Star),
            });
            Grid.SetColumn(tab, tabs.ColumnDefinitions.Count - 1);
            tabs.Children.Add(tab);
        }
        return tabs;
    }

    private void ShowControlList(bool locate = false, bool reschedule = false, bool refresh = false,
        string? message = null, bool keepScroll = false)
    {
        try
        {
            var now = _controlClock.GetLocalNow();
            var tasks = _controlStore.List();
            var schedule = _controlStore.Preferences;
            if (refresh && _controlSnapshot is not null && _controlSchedule == schedule
                && _controlViewedAt.LocalDateTime.Date == now.LocalDateTime.Date
                && _controlViewedAt.Offset == now.Offset && _controlSnapshot.SequenceEqual(tasks)
                && tasks.All(t => ControlBucket(t, now) == ControlBucket(t, _controlViewedAt)
                    && ControlNow(t, now) == ControlNow(t, _controlViewedAt))) return;

            var selected = tasks.FirstOrDefault(t => t.Id == _controlSelection);
            if (locate && selected is null) message = "Задача больше недоступна.";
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

            var counts = Enum.GetValues<ControlCategory>().Select(c => tasks.Count(t => InControlCategory(t, now, c))).ToArray();
            var matches = tasks.Where(t => _controlEvening
                ? ControlBucket(t, now) is ControlCategory.Today or ControlCategory.Overdue
                : InControlCategory(t, now, _controlCategory));
            var results = !_controlEvening && _controlCategory == ControlCategory.Completed
                ? matches.OrderByDescending(t => t.Completed).ToArray()
                : matches.OrderBy(t => t.Due).ThenByDescending(t => t.Important).ToArray();

            int position = Array.FindIndex(results, item => item.Id == _controlSelection);
            if (position < 0) _controlSelection = null;
            else _controlPage = position / ControlPageSize;
            int lastPage = Math.Max(0, results.Length - 1) / ControlPageSize;
            _controlPage = Math.Clamp(_controlPage, 0, lastPage);
            var pageTasks = results.Skip(_controlPage * ControlPageSize).Take(ControlPageSize).ToArray();
            if (ControlSplit && _controlSelection is null)
                _controlSelection = (pageTasks.FirstOrDefault(t => t.Completed is null && (ControlNow(t, now) || t.Due >= now))
                    ?? pageTasks.FirstOrDefault(t => t.Completed is null) ?? pageTasks.FirstOrDefault())?.Id;
            selected = pageTasks.FirstOrDefault(t => t.Id == _controlSelection);

            var header = new StackPanel { Spacing = ControlSplit ? 20 : 10 };
            header.Children.Add(ControlHeader(now, schedule));
            if (_controlEvening)
            {
                var summary = new StackPanel { Spacing = 4 };
                summary.Children.Add(ControlRow(false, ControlLabel("Итоги дня", 17, bold: true),
                    ControlButton("К списку", () => SelectControlCategory(_controlCategory))));
                summary.Children.Add(ControlLabel(
                    $"Выполнено сегодня — {tasks.Count(t => t.Completed?.LocalDateTime.Date == now.LocalDateTime.Date)}. " +
                    $"Осталось до конца дня — {results.Count(t => t.Due >= now)}. " +
                    $"Просрочено — {counts[(int)ControlCategory.Overdue]}.", 13, ControlMuted));
                header.Children.Add(summary);
            }
            else header.Children.Add(ControlTabs(counts));

            var body = new StackPanel { Spacing = 10 };
            if (results.Length == 0)
            {
                string hint = _controlEvening ? "На сегодня всё выполнено" : _controlCategory switch
                {
                    ControlCategory.Today => "На сегодня задач нет",
                    ControlCategory.Upcoming => "На будущие дни задач нет",
                    ControlCategory.Overdue => "Просроченных задач нет",
                    ControlCategory.Repeating => "Задач с повтором нет",
                    _ => "Выполненных задач пока нет",
                };
                var empty = new StackPanel { Spacing = 12, Margin = new Thickness(14, 30, 14, 30) };
                empty.Children.Add(ControlIcon("\uE823", 30, ControlAccent));
                var label = ControlLabel(hint, 18, bold: true);
                label.TextAlignment = TextAlignment.Center;
                empty.Children.Add(label);
                if (!_controlEvening && _controlCategory == ControlCategory.Today && counts[(int)ControlCategory.Overdue] > 0)
                    empty.Children.Add(ControlButton($"Просроченные · {counts[(int)ControlCategory.Overdue]}",
                        () => SelectControlCategory(ControlCategory.Overdue)));
                body.Children.Add(empty);
            }
            foreach (var task in pageTasks)
            {
                bool active = task.Id == _controlSelection;
                body.Children.Add(ControlTaskCard(task, now, active, active && (locate || keepScroll && !refresh)));
                if (!ControlSplit && active) body.Children.Add(ControlDetails(task, now, schedule));
            }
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
            PresentControlList(header, body, selected, now, schedule, refresh || (keepScroll && (ControlSplit || selected is null)));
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

    // Keep the composer alive during paging, refresh and selection. Its caret, dictation and
    // pending clarification belong to the user, not to the row currently being inspected.
    private void PresentControlList(FrameworkElement header, StackPanel body, ControlTask? selected,
        DateTimeOffset now, ControlPreferences schedule, bool preserveScroll)
    {
        if (_controlListHost is null)
        {
            _controlListHost = new Grid { ColumnSpacing = 21 };
            _controlListHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _controlListHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _controlListHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _controlListHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0) };
            _controlNotice = ControlLabel("", 13, ControlAccent);
            _controlNotice.Visibility = Visibility.Collapsed;
            _controlNotice.MaxLines = 3;
            _controlNotice.TextTrimming = TextTrimming.CharacterEllipsis;
            AutomationProperties.SetLiveSetting(_controlNotice, AutomationLiveSetting.Polite);
            footer.Children.Add(_controlNotice);
            footer.Children.Add(BuildControlComposer());
            Grid.SetRow(footer, 1);
            _controlListHost.Children.Add(footer);
            ControlSurface.Children.Clear();
            ControlSurface.Children.Add(_controlListHost);
        }
        else
        {
            while (_controlListHost.Children.Count > 1) _controlListHost.Children.RemoveAt(1);
            if (!preserveScroll && _controlNotice is not null)
            {
                _controlNotice.Text = "";
                _controlNotice.Visibility = Visibility.Collapsed;
            }
        }

        var host = _controlListHost;
        host.Padding = ControlSplit ? new Thickness(25, 2, 8, 20) : new Thickness(16, 0, 16, 14);
        var main = new Grid();
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = new Border
        {
            Child = header, BorderBrush = ControlBrush(0xff333441), BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 10), Margin = new Thickness(0, 0, 0, ControlSplit ? 18 : 10),
        };
        main.Children.Add(top);
        var offset = preserveScroll ? _controlScroll?.VerticalOffset ?? 0 : 0;
        var scroll = ControlScroller(body);
        if (offset > 0) scroll.Loaded += (_, _) => scroll.ChangeView(null, offset, null, true);
        _controlScroll = scroll;
        Grid.SetRow(scroll, 1);
        main.Children.Add(scroll);
        host.Children.Add(main);
        if (ControlSplit && selected is not null)
        {
            var details = ControlScroller(ControlDetails(selected, now, schedule));
            details.VerticalContentAlignment = VerticalAlignment.Stretch;
            Grid.SetColumn(details, 1);
            Grid.SetRowSpan(details, 2);
            host.ColumnDefinitions[1].Width = new GridLength(.58, GridUnitType.Star);
            host.ColumnDefinitions[1].MaxWidth = 435;
            host.Children.Add(details);
        }
        else host.ColumnDefinitions[1].Width = new GridLength(0);
        host.ColumnSpacing = ControlSplit && selected is not null ? 21 : 0;
        ControlSurface.Visibility = Visibility.Visible;
    }

    private static ScrollViewer ControlScroller(FrameworkElement content) => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Content = content,
    };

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
        var now = _controlClock.GetLocalNow();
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
        StopControlComposer();
        _controlListHost = null;
        var pane = new Grid { RowSpacing = 10, MaxWidth = 780, Margin = new Thickness(20, 6, 20, 18) };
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

    private const uint ControlMuted = 0xffadb0c1;
    private const uint ControlAccent = 0xffc3adff;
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
            Background = accent ? ControlPrimaryBrush() : ControlBrush(0x10ffffff),
            BorderBrush = ControlBrush(accent ? 0x79c4afffu : 0x30ffffffu),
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

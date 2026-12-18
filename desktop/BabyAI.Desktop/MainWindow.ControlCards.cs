using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private static bool CanRestoreControlTask(ControlTask task) =>
        task.Completed.HasValue && task.Repeat == ControlRepeat.None && task.SeriesId is null;

    private void ToggleControlTask(ControlTask task)
    {
        if (CanRestoreControlTask(task))
        {
            SaveControlChange(() => _controlStore.Reopen(task.Id, task.Revision, _controlClock.GetLocalNow()).Id,
                "Задача возвращена в список.");
        }
        else if (!task.Completed.HasValue)
        {
            SaveControlChange(() =>
            {
                _controlStore.Complete(task.Id, task.Revision, _controlClock.GetLocalNow());
                return null;
            }, "Задача выполнена.");
        }
    }

    private FrameworkElement ControlCheck(ControlTask task)
    {
        bool done = task.Completed.HasValue;
        var box = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(5),
            BorderBrush = ControlBrush(done ? 0xffc7b5ffu : 0xffb7b7cb),
            BorderThickness = new Thickness(1.5),
            Background = done ? ControlPrimaryBrush() : ControlBrush(0x04000000),
            Child = done ? ControlIcon("\uE73E", 14, 0xffffffff) : null,
        };
        bool canChange = !done || CanRestoreControlTask(task);
        string label = !canChange ? "Завершённый повтор" : done ? "Вернуть в работу" : "Отметить выполненной";
        var check = ControlFlatButton(label + " · " + task.Title, () => ToggleControlTask(task));
        check.Content = box;
        check.Width = 40;
        check.Height = 44;
        check.IsEnabled = canChange;
        ToolTipService.SetToolTip(check, label);
        return check;
    }

    private Border ControlTaskCard(ControlTask task, DateTimeOffset now, bool active, bool focus)
    {
        bool done = task.Completed.HasValue;
        bool current = ControlNow(task, now);
        bool late = !done && !current && task.Due < now;
        var title = ControlLabel(task.Title, _controlLayout == ControlLayout.Small ? 15 : 18,
            done ? 0xffa4a6b5u : 0xfff8f8ff, bold: true);
        title.TextWrapping = active && !ControlSplit ? TextWrapping.Wrap : TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        if (done) title.TextDecorations = TextDecorations.Strikethrough;
        string time = task.Due.LocalDateTime.Date == now.LocalDateTime.Date
            ? task.Due.LocalDateTime.ToString("HH:mm") : ControlWhen(task.Due, now);
        var meta = ControlLabel(time, 15, ControlMuted);
        meta.TextWrapping = TextWrapping.NoWrap;
        meta.TextTrimming = TextTrimming.CharacterEllipsis;
        string status = done ? "Выполнено" : late ? "Просрочено" : current ? "Сейчас" : "";
        void Note(string value, uint color)
        {
            if (value.Length == 0) return;
            meta.Inlines.Add(new Run { Text = "  ·  " });
            meta.Inlines.Add(new Run { Text = value, Foreground = ControlBrush(color) });
        }
        Note(status, late ? 0xffff919du : current ? ControlAccent : ControlMuted);
        if (!done && task.Important) Note("Важно", 0xffffba76);
        if (!done && task.Repeat != ControlRepeat.None) Note(ControlRepeatLabel(task.Repeat), ControlMuted);
        var summary = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, meta } };
        var show = ControlFlatButton($"{task.Title} · {time} {status}", () =>
        {
            _controlSelection = active && !ControlSplit ? null : task.Id;
            ShowControlList(keepScroll: true);
        });
        show.Content = summary;
        show.MinWidth = 0;
        show.Padding = new Thickness(6, 4, 2, 4);
        show.VerticalAlignment = VerticalAlignment.Stretch;
        show.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (active) AutomationProperties.SetItemStatus(show, "Выбрано");
        ToolTipService.SetToolTip(show, task.Title);
        var row = new Grid { Padding = new Thickness(14, 5, 10, 5), ColumnSpacing = 8, MinHeight = 73 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(ControlCheck(task));
        Grid.SetColumn(show, 1);
        row.Children.Add(show);
        var more = ControlMenu(task);
        Grid.SetColumn(more, 2);
        row.Children.Add(more);
        var frame = new Grid { CornerRadius = new CornerRadius(9), Children = { row } };
        if (late)
            frame.Children.Add(new Border { Background = ControlBrush(0xffffb44d), Width = 5, HorizontalAlignment = HorizontalAlignment.Left });
        var card = new Border
        {
            BorderThickness = new Thickness(active ? 1.6 : 1), CornerRadius = new CornerRadius(10),
            BorderBrush = ControlBrush(active ? 0xffbea0ffu : 0xff333541),
            Background = active ? ControlGradient(0xff302c41, 0xff252334) : ControlGradient(0xff252731, 0xff20222c),
            Child = frame,
        };
        if (focus)
        {
            card.Loaded += (_, _) =>
            {
                if (_controlQuickInput?.FocusState is null or FocusState.Unfocused)
                    show.Focus(FocusState.Programmatic);
                card.StartBringIntoView(new BringIntoViewOptions
                {
                    AnimationDesired = false, VerticalAlignmentRatio = ControlSplit ? double.NaN : 0,
                });
            };
        }
        return card;
    }

    private Button ControlMenu(ControlTask task)
    {
        var menu = new MenuFlyout();
        void Item(string text, string symbol, Action run)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = symbol } };
            item.Click += (_, _) =>
            {
                try { run(); }
                catch (Exception) { ControlFeedback("Не удалось выполнить действие. Проверьте задачу.", error: true); }
            };
            menu.Items.Add(item);
        }
        if (task.Completed is null)
        {
            Item("Изменить напоминание", "\uE70F", () => EditControlTask(task));
            Item("Изменить срок", "\uE787", () => EditControlTask(task, transfer: true));
            foreach (int delay in new[] { 5, 15, 60 })
                Item(delay == 60 ? "Через час" : $"Через {delay} минут", "\uE823",
                    () => MoveControlTask(task, _controlClock.GetLocalNow().AddMinutes(delay)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        else if (CanRestoreControlTask(task))
            Item("Вернуть в работу", "\uE7A7", () => ToggleControlTask(task));

        var delete = new MenuFlyoutSubItem
        {
            Text = task.Completed is null && task.Repeat != ControlRepeat.None ? "Удалить с повторами" : "Удалить задачу",
            Icon = new FontIcon { Glyph = "\uE74D" },
        };
        var confirm = new MenuFlyoutItem { Text = "Подтвердить удаление", Foreground = ControlBrush(0xffff9a9a) };
        confirm.Click += (_, _) => SaveControlChange(() =>
        {
            _controlStore.Delete(task.Id, task.Revision, _controlClock.GetLocalNow());
            return null;
        }, "Задача удалена.");
        delete.Items.Add(confirm);
        delete.Items.Add(new MenuFlyoutItem { Text = "Отмена" });
        menu.Items.Add(delete);
        var more = new Button
        {
            Content = ControlIcon("\uE712", 19), Background = ControlBrush(0), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8), Width = 40, Height = 40, Padding = new Thickness(0), Flyout = menu,
        };
        ToolTipService.SetToolTip(more, "Действия с задачей");
        AutomationProperties.SetName(more, "Действия · " + task.Title);
        return more;
    }

    private Border ControlDetails(ControlTask task, DateTimeOffset now, ControlPreferences schedule)
    {
        var panel = new StackPanel { Spacing = ControlSplit ? 15 : 8 };
        var caption = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(3, 0, 0, 6),
            Children = { ControlIcon("\uEA8F", 20, ControlAccent), ControlLabel(task.Important ? "Важное напоминание" : "Напоминание", 16, 0xffc7b9ef) },
        };
        if (ControlSplit)
        {
            panel.Children.Add(caption);
            panel.Children.Add(ControlLabel(task.Title, 25, bold: true));
        }
        if (!string.IsNullOrWhiteSpace(task.Description))
            panel.Children.Add(ControlLabel(task.Description, 16, 0xffdedfeb));
        string when = ControlWhen(task.Due, now).Replace(" · ", ", ");
        if (ControlSplit) panel.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(15, 10, 16, 10),
            CornerRadius = new CornerRadius(8), Background = ControlBrush(0x21b39af8),
            BorderBrush = ControlBrush(0x23cec5ff), BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 12,
                Children = { ControlIcon("\uE787", 18, 0xffdfd4ff), ControlLabel(when, 16) },
            },
        });
        if (ControlSplit && task.Repeat != ControlRepeat.None) panel.Children.Add(ControlLabel(ControlRepeatLabel(task.Repeat), 14, ControlMuted));

        var actions = new StackPanel { Spacing = ControlSplit ? 12 : 5, Margin = new Thickness(0, ControlSplit ? 10 : 2, 0, 0) };
        if (task.Completed is null)
        {
            var complete = ControlActionButton("Выполнено", "\uE73E", () => ToggleControlTask(task), primary: true);
            var delay = ControlActionButton("Через 15 минут", "\uE823",
                () => MoveControlTask(task, _controlClock.GetLocalNow().AddMinutes(15)));
            if (_controlLayout == ControlLayout.Inline)
                actions.Children.Add(ControlRow(true, complete, delay));
            else
            {
                actions.Children.Add(complete);
                actions.Children.Add(delay);
            }
            var move = ControlActionButton("Изменить срок", "\uE787", () => EditControlTask(task, transfer: true));
            move.Background = ControlBrush(0);
            move.BorderBrush = ControlBrush(0);
            move.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 12,
                Children = { ControlIcon("\uE787", 19, ControlAccent), ControlLabel("Изменить срок", 16, ControlAccent) },
            };
            actions.Children.Add(move);
            if (_controlEvening)
            {
                var next = ControlNextWorkday(schedule, now);
                actions.Children.Add(ControlButton("На рабочий день · " + ControlWhen(next, now), () =>
                {
                    if (_controlStore.Preferences != schedule || ControlNextWorkday(schedule, _controlClock.GetLocalNow()) != next)
                    {
                        ShowControlList(message: "График изменился. Проверьте новое время.");
                        return;
                    }
                    MoveControlTask(task, next);
                }));
            }
        }
        else
        {
            actions.Children.Add(ControlLabel("Выполнено · " + ControlWhen(task.Completed.Value, now), 15, ControlAccent));
            if (CanRestoreControlTask(task))
                actions.Children.Add(ControlActionButton("Вернуть в работу", "\uE7A7", () => ToggleControlTask(task)));
        }
        panel.Children.Add(actions);
        string hint = task.Completed.HasValue ? "Задача сохранена в выполненных."
            : task.Repeat == ControlRepeat.None ? "Задача останется в списке до завершения."
            : "После выполнения появится следующий повтор.";
        var info = ControlRow(false, ControlIcon("\uE946", 15, ControlMuted), ControlLabel(hint, 13, ControlMuted));
        info.ColumnDefinitions[0].Width = new GridLength(24);
        info.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        panel.Children.Add(new Border
        {
            BorderBrush = ControlBrush(0xff494958), BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, ControlSplit ? 18 : 8, 0, 0), Margin = new Thickness(0, 4, 0, 0), Child = info,
        });
        return new Border
        {
            CornerRadius = new CornerRadius(12), BorderBrush = ControlBrush(0xff414350), BorderThickness = new Thickness(1),
            Background = ControlGradient(0xff242630, 0xff1a1c26), Padding = ControlSplit ? new Thickness(21, 24, 21, 20) : new Thickness(16),
            Child = panel,
        };
    }
}

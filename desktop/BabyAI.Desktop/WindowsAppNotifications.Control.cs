using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace BabyAI.Desktop;

internal sealed partial class WindowsAppNotifications
{
    private readonly Queue<ControlActivation> _controlPending = new();
    private Action<ControlActivation>? _onControl;

    internal void InitializeControl(Action<ControlActivation> callback)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _onControl = callback;
        }
        DispatchControl();
    }

    private void QueueControl(ControlActivation activation)
    {
        lock (_gate)
        {
            if (_disposed || _controlPending.Contains(activation)) return;
            if (_controlPending.Count >= 32) _controlPending.Dequeue();
            _controlPending.Enqueue(activation);
        }
        DispatchControl();
    }

    private void DispatchControl()
    {
        _dispatcher?.TryEnqueue(() =>
        {
            while (true)
            {
                Action<ControlActivation>? handler;
                ControlActivation next;
                lock (_gate)
                {
                    handler = _onControl;
                    if (_disposed || handler is null || !_controlPending.TryDequeue(out next!)) return;
                }
                try { handler(next); }
                catch (Exception ex) { LogFailure("control activation", ex); }
            }
        });
    }

    internal static AppNotification BuildReminder(ControlTask task)
    {
        var id = task.Id.ToString("N");
        var token = task.Delivery!.Value.ToString("N");
        AppNotificationButton Button(string text, ControlAction action) =>
            new AppNotificationButton(text).AddArgument("control", action.ToString())
                .AddArgument("task", id).AddArgument("delivery", token);
        var label = task.Alerts > 1 ? "Повтор" : task.Important ? "Важно" : "Напоминание";
        var notification = new AppNotificationBuilder()
            .AddArgument("control", nameof(ControlAction.Open))
            .AddArgument("task", id).AddArgument("delivery", token)
            .AddText($"{label} · {task.Due.LocalDateTime:dd.MM в HH:mm}")
            .AddText(CleanText(task.Title, 300))
            .AddButton(Button("Выполнено", ControlAction.Done))
            .AddButton(Button("+5 мин", ControlAction.Delay5))
            .AddButton(Button("+15 мин", ControlAction.Delay15))
            .AddButton(Button("+1 ч", ControlAction.Delay60))
            .AddButton(Button("Перенести", ControlAction.Move))
            .BuildNotification();
        notification.Tag = id[..16];
        notification.Group = "unix-control";
        notification.Expiration = DateTimeOffset.Now.AddDays(7);
        return notification;
    }

    internal bool PublishControl(ControlTask task) => SendControl(() => BuildReminder(task));

    internal bool PublishControl(ControlDigest digest) => SendControl(() =>
    {
        var notification = new AppNotificationBuilder()
            .AddArgument("control", digest.Evening ? nameof(ControlAction.Evening) : nameof(ControlAction.Morning))
            .AddText(digest.Evening ? "UNIX Control · Итоги дня" : "UNIX Control · План на сегодня")
            .AddText(CleanText(digest.Text, 360)).BuildNotification();
        notification.Tag = "day";
        notification.Group = "unix-control";
        notification.Expiration = new DateTimeOffset(DateTime.Today.AddDays(1));
        return notification;
    });

    private bool SendControl(Func<AppNotification> build)
    {
        try
        {
            if (_disposed || !_registered || !_isPrimary || _manager is null ||
                _manager.Setting != AppNotificationSetting.Enabled) return false;
            var toast = build();
            _manager.Show(toast);
            return toast.Id != 0;
        }
        catch (Exception ex) { LogFailure("control delivery", ex); return false; }
    }

    internal async Task RemoveControlAsync(Guid taskId)
    {
        try
        {
            if (!_disposed && _registered && _isPrimary && _manager is not null)
                await _manager.RemoveByTagAndGroupAsync(taskId.ToString("N")[..16], "unix-control");
        }
        catch (Exception ex) { LogFailure("control cleanup", ex); }
    }
}

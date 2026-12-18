using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private readonly ControlStore _controlStore = new();
    private readonly ControlConversation _controlConversation = new();
    private readonly CancellationTokenSource _controlLifetime = new();
    private readonly HashSet<Guid> _controlDeliveries = new();
    private readonly HashSet<Guid> _controlFailedDeliveries = new();
    private ControlPreferences _controlPreferences = ControlPreferences.Default;
    private DateTime _controlDigestDate;
    private ControlActivation? _controlNavigation;
    private bool _controlOpening;
    private long _controlRevision;
    private WindowsAppNotifications? _controlNotifications;
    private ControlDigest? _controlDigest;
    private Guid? _controlFirstDue;
    private bool _controlFailed;

    internal void StartControl(WindowsAppNotifications notifications)
    {
        _controlNotifications = notifications;
        Closed += (_, _) => _controlLifetime.Cancel();
        notifications.InitializeControl(OnControlActivation);
        _ = RunControlAsync(_controlLifetime.Token);
    }

    private async Task RunControlAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        var scheduler = new ControlScheduler(_controlStore);
        try
        {
            do
            {
                try
                {
                    var revision = _controlRevision;
                    var tick = await Task.Run(() => scheduler.Poll(DateTimeOffset.Now), token);
                    if (token.IsCancellationRequested) return;
                    // Re-read after the background transaction. A user may already have
                    // moved a reminder while the result was waiting for this UI thread.
                    var tasks = tick.Reminders.Length == 0 && revision == _controlRevision
                        ? tick.Tasks : _controlStore.List();
                    if (revision == _controlRevision) _controlPreferences = tick.Preferences;
                    foreach (var task in tick.Reminders)
                    {
                        if (!tasks.Any(t => t.Id == task.Id && t.Delivery == task.Delivery)) continue;
                        if (_controlNotifications?.PublishControl(task) != true)
                            _controlFailedDeliveries.Add(task.Id);
                        else _controlFailedDeliveries.Remove(task.Id);
                    }
                    if (revision == _controlRevision && tick.Digest is { } digest)
                    {
                        _controlDigest = digest;
                        _controlDigestDate = DateTime.Today;
                        _controlNotifications?.PublishControl(digest);
                    }
                    UpdateControlBadge(tasks);
                    RefreshControlPanelIfVisible();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { ControlUnavailable(ex); }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void ControlUnavailable(Exception ex)
    {
        if (!_controlFailed)
            StartupDiagnostics.Log("UNIX Control unavailable: " + ex.GetType().Name);
        _controlFailed = true;
        ControlDueButton.Visibility = Visibility.Visible;
        ControlDueText.Text = "Контроль · не удалось прочитать задачи";
        ToolTipService.SetToolTip(ControlDueButton, "Открыть раздел и повторить загрузку");
    }

    private void ControlChanged()
    {
        try
        {
            _controlDigest = null;
            _controlRevision++;
            _controlPreferences = _controlStore.Preferences;
            UpdateControlBadge(_controlStore.List());
        }
        catch (Exception ex) { ControlUnavailable(ex); }
    }

    private void UpdateControlBadge(ControlTask[] tasks)
    {
        _controlFailed = false;
        var now = _controlClock.GetLocalNow();
        var overdue = tasks.Where(t => t.Completed is null && t.Due <= now).ToArray();
        if (_controlDigestDate != now.Date) _controlDigest = null;
        var live = overdue.Where(t => t.Delivery.HasValue).Select(t => t.Id).ToHashSet();
        foreach (var id in _controlDeliveries)
            if (!live.Contains(id) && _controlNotifications is not null)
                _ = _controlNotifications.RemoveControlAsync(id);
        _controlDeliveries.Clear();
        _controlDeliveries.UnionWith(live);
        _controlFailedDeliveries.IntersectWith(live);
        _controlFirstDue = overdue.FirstOrDefault()?.Id;
        ControlOrbBadge.Visibility = overdue.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ControlOrbCount.Text = overdue.Length > 99 ? "99+" : overdue.Length.ToString();
        ControlDueButton.Visibility = overdue.Length > 0 || _controlDigest is not null
            ? Visibility.Visible : Visibility.Collapsed;
        var label = _controlFailedDeliveries.Count > 0 ? "Уведомления Windows недоступны · " : "";
        ControlDueText.Text = label + (_controlDigest?.Text ?? $"К выполнению · {overdue.Length}");
        ToolTipService.SetToolTip(ControlDueButton, _controlDigest?.Text ??
            overdue.FirstOrDefault()?.Title ?? "Открыть задачи");
        ToolTipService.SetToolTip(ControlNavigationButton, overdue.Length == 0 ?
            "UNIX Control" : $"UNIX Control · к выполнению {overdue.Length}");
    }

    private void ControlNavigationButton_Click(object sender, RoutedEventArgs e)
    {
        if (ControlSurface.Visibility != Visibility.Visible) OpenControlPanel();
    }

    private void ControlDueButton_Click(object sender, RoutedEventArgs e) =>
        OpenControlPanel(_controlDigest is null ? _controlFirstDue : null,
            evening: _controlDigest?.Evening == true);

    private bool TryLeaveControl()
    {
        if (ControlSurface.Visibility != Visibility.Visible) return true;
        if (ControlHasUnsavedChanges)
        {
            ControlFeedback("Сначала сохраните изменения или нажмите «Отмена».", error: true);
            return false;
        }
        CloseControlPanel();
        return true;
    }

    private void CloseControlPanel()
    {
        StopControlComposer();
        _controlListHost = null;
        _controlScroll = null;
        _controlNotice = null;
        ControlSurface.Visibility = Visibility.Collapsed;
        ControlSurface.Children.Clear();
        ChatSurface.Visibility = Visibility.Visible;
        UpdateShellSection();
        if (!_busy) MessageBox.Focus(FocusState.Programmatic);
    }

    private bool ControlAwaitingApproval => ApprovalCard.Visibility == Visibility.Visible ||
        _gingerChatConfirmation is not null || GingerChatConfirmationCard.Visibility == Visibility.Visible;

    // Both shell buttons and toast navigation can hide the chat's stop/confirmation controls.
    // Keep reminder scheduling and direct toast actions independent of this navigation gate.
    private bool ControlNavigationBlocked => _exitRequested || _gingerRunning || _gingerDialogOpen ||
        _agentsDialogOpen || _panelTransitioning || _notificationOpening || ControlAwaitingApproval ||
        _sttCancellation is not null || (_busy && ChatSurface.Visibility == Visibility.Visible);

    private void OpenControlPanel(Guid? id = null, bool move = false, bool evening = false)
    {
        if (ControlNavigationBlocked)
        {
            if (!_exitRequested && !_busy && !_gingerRunning)
                ReplyText.Text = "Сначала заверши текущее действие или ответь на запрос подтверждения.";
            return;
        }
        if (_voiceListening) StopVoiceListening(updateUi: true, "Микрофон выключен.");
        UpdateControlLayout(Panel.ActualWidth - NavigationColumn.Width.Value);
        RenderControlPanel(id, move, evening);
        if (ControlSurface.Visibility == Visibility.Visible) ChatSurface.Visibility = Visibility.Collapsed;
        UpdateShellSection();
        if (!ControlHasUnsavedChanges && _controlDigest is not null)
        {
            ControlFeedback(_controlDigest.Text);
            ControlChanged();
        }
    }

    private async void OnControlActivation(ControlActivation activation)
    {
        if (_exitRequested) return;
        try
        {
            if (activation.Action is ControlAction.Done or ControlAction.Delay5 or
                ControlAction.Delay15 or ControlAction.Delay60)
            {
                if (!activation.Apply(_controlStore, DateTimeOffset.Now)) return;
                ControlChanged();
                RefreshControlPanelIfVisible();
                return;
            }
            _controlNavigation = activation;
            if (_controlOpening) return;
            _controlOpening = true;
            try
            {
                while (_controlNavigation != null && !_exitRequested)
                {
                    if (ControlNavigationBlocked || ControlHasUnsavedChanges || _voiceListening)
                    {
                        await Task.Delay(500, _controlLifetime.Token);
                        continue;
                    }
                    var next = _controlNavigation;
                    _controlNavigation = null;
                    if (!next.Apply(_controlStore, DateTimeOffset.Now)) continue;
                    if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Restore(false);
                    ShowFromTray();
                    if (!_expanded)
                    {
                        _panelTransitioning = true;
                        _expanded = true;
                        try { await ExpandPanelAsync(); }
                        finally { _panelTransitioning = false; }
                        // Expansion yields to the UI. Re-check the delivery and all guards
                        // before taking focus, giving a newer notification precedence.
                        _controlNavigation ??= next;
                        continue;
                    }
                    OpenControlPanel(next.Id == Guid.Empty ? null : next.Id,
                        next.Action == ControlAction.Move, next.Action == ControlAction.Evening);
                    if (!_navigationReady && !_busy)
                    {
                        SetBusy(true);
                        try { await RefreshStatusAsync(); }
                        catch (Exception ex) { ShowBridgeError(ex); }
                        finally { SetBusy(false); }
                    }
                }
            }
            finally { _controlOpening = false; }
        }
        catch (OperationCanceledException) when (_controlLifetime.IsCancellationRequested) { }
        catch (InvalidOperationException) { ControlChanged(); }
        catch (Exception ex) { ControlUnavailable(ex); }
    }
}

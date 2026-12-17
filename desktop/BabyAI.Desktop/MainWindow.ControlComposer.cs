using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    // Independent pending question and consent: a "yes" here never approves a chat or Ginger action.
    private readonly ControlConversation _quickConversation = new();
    private TextBox? _controlQuickInput;
    private TextBlock? _controlQuickHint;
    private Button? _controlQuickMic, _controlQuickSend;
    private bool _controlRecording, _controlTranscribing, _controlPreviewBusy;
    private int _controlQuickEpoch;
    private string _controlQuickDraft = "";
    private string? _controlQuickPrompt;

    private FrameworkElement BuildControlComposer()
    {
        var input = new TextBox
        {
            Text = _controlQuickDraft,
            PlaceholderText = "Напомни завтра в 10:00 позвонить поставщику",
            PlaceholderForeground = ControlBrush(0xffc7c6d6),
            Foreground = ControlBrush(0xfff6f5ff),
            Background = ControlBrush(0x00000000),
            BorderThickness = new Thickness(0), Padding = new Thickness(3, 5, 3, 5),
            MaxLength = 500, MinWidth = 0, FontSize = 15, VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var key in new[] { "TextControlBackgroundFocused", "TextControlBackgroundPointerOver",
            "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver" })
            input.Resources[key] = ControlBrush(0x00000000);
        AutomationProperties.SetName(input, "Введите напоминание или ответ на уточнение");
        input.KeyDown += async (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown && !_controlPreviewBusy && ReferenceEquals(input, _controlQuickInput))
                await SubmitControlComposerAsync();
        };
        _controlQuickInput = input;
        _controlQuickMic = ComposerButton(false);
        _controlQuickMic.Click += (_, _) =>
        {
            if (_controlRecording) StopVoiceListening(updateUi: true);
            else if (_controlTranscribing) _sttCancellation?.Cancel();
            else if (!_busy && !_voiceListening && !ControlComposerBlocked())
            {
                StartVoiceListening(forControl: true);
                SetComposerHint(ReplyText.Text, error: !_controlRecording);
            }
            RefreshControlComposerActions();
        };
        _controlQuickSend = ComposerButton(true);
        _controlQuickSend.Click += async (_, _) =>
        {
            if (_controlPreviewBusy) _chatCancellation?.Cancel();
            else await SubmitControlComposerAsync();
        };
        var line = new Grid { ColumnSpacing = 9 };
        FrameworkElement[] items = [ControlOrb(27), new Border
        {
            Width = 1, Height = 25, Background = ControlBrush(0x70c7c7d8), Margin = new Thickness(5, 0, 3, 0),
        }, input, _controlQuickMic, _controlQuickSend];
        foreach (var item in items)
        {
            Grid.SetColumn(item, line.ColumnDefinitions.Count);
            line.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = item == input ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });
            line.Children.Add(item);
        }
        var box = new Border
        {
            Background = ControlBrush(0xff1c1d29), BorderBrush = ControlBrush(0x709a8dd6),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(15, 8, 9, 8), Child = line,
        };
        input.GotFocus += (_, _) => box.BorderBrush = ControlBrush(0xffac99ff);
        input.LostFocus += (_, _) => box.BorderBrush = ControlBrush(0x709a8dd6);
        var hint = ControlLabel("", 13, 0xffd5ceff);
        hint.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Polite);
        _controlQuickHint = hint;
        RefreshControlComposerActions();
        return new StackPanel { Spacing = 6, Children = { hint, box } };
    }

    private static Button ComposerButton(bool primary) => new()
    {
        Content = ControlIcon(primary ? "\uE724" : "\uE720", primary ? 17 : 19,
            primary ? 0xffffffffu : 0xffcbc7dd),
        Background = primary ? ControlPrimaryBrush() : ControlBrush(0x00000000),
        BorderBrush = ControlBrush(primary ? 0x55ddd8ffu : 0x00000000u),
        CornerRadius = new CornerRadius(9), Padding = new Thickness(0),
        Width = primary ? 42 : 34, Height = 36, VerticalAlignment = VerticalAlignment.Center,
    };

    private void RefreshControlComposerActions()
    {
        if (_controlQuickInput is null || _controlQuickMic is null || _controlQuickSend is null) return;
        bool listening = _controlRecording || _controlTranscribing;
        _controlQuickInput.IsReadOnly = listening || _controlPreviewBusy;
        _controlQuickMic.IsEnabled = listening || (!_busy && !_voiceListening && !_gingerRunning);
        _controlQuickSend.IsEnabled = !listening && !_voiceListening && !_gingerRunning;
        SetIcon(_controlQuickMic, listening ? "\uE71A" : "\uE720",
            listening ? "Остановить голосовой ввод" : "Продиктовать текст без отправки");
        SetIcon(_controlQuickSend, _controlPreviewBusy ? "\uE71A" : "\uE724",
            _controlPreviewBusy ? "Отменить разбор" : "Отправить напоминание (Enter)");

        static void SetIcon(Button button, string glyph, string title)
        {
            ((FontIcon)button.Content).Glyph = glyph;
            AutomationProperties.SetName(button, title);
            ToolTipService.SetToolTip(button, title);
        }
    }

    private bool ControlComposerBlocked()
    {
        if (_exitRequested || ControlSurface.Visibility != Visibility.Visible) return true;
        if (!ControlHasUnsavedChanges && !_gingerRunning && !_gingerDialogOpen && !_agentsDialogOpen &&
            ApprovalCard.Visibility != Visibility.Visible && GingerChatConfirmationCard.Visibility != Visibility.Visible)
            return false;
        SetComposerHint("Сначала заверши текущее действие. Черновик напоминания сохранён в поле ввода.", true);
        return true;
    }

    private async Task SubmitControlComposerAsync()
    {
        if (_controlQuickInput is null || _controlPreviewBusy || _voiceListening ||
            _controlTranscribing || ControlComposerBlocked()) return;
        var text = _controlQuickInput.Text.Trim();
        if (text.Length == 0)
        {
            _controlQuickInput.Focus(FocusState.Programmatic);
            SetComposerHint(_controlQuickPrompt is null ? "Укажи, что и когда напомнить." : "");
            return;
        }
        _controlQuickPrompt = null;
        if (GingerChatIntent.IsStart(text.TrimEnd('?')))
        {
            _quickConversation.Reset();
            SetComposerHint("Команды Ginger отправляй в чате. Здесь можно только создать напоминание.", true);
            return;
        }
        var chat = _selectedChatId;
        var now = _controlClock.GetLocalNow();
        var prefs = _controlPreferences;
        var result = _quickConversation.Read(text, chat, now, prefs);
        if (result.Kind == ControlParseKind.None)
        {
            SetComposerHint("Укажи действие и время, например «Напомни через час позвонить курьеру».", true);
            return;
        }
        bool fromModel = result.Kind == ControlParseKind.Complex;
        if (fromModel)
        {
            if (_busy)
            {
                SetComposerHint("Модель занята. Попробуй позже или начни с «Напомни завтра в 10:00…».", true);
                return;
            }
            var epoch = _controlQuickEpoch;
            _controlPreviewBusy = true;
            SetComposerHint("Уточняю формулировку с локальной моделью…");
            try { result = await AskControlModelAsync(text, chat, now, prefs, _quickConversation); }
            finally
            {
                _controlPreviewBusy = false;
                RefreshControlComposerActions();
            }
            if (_controlQuickEpoch != epoch || chat != _selectedChatId || ControlComposerBlocked())
            {
                _quickConversation.Reset();
                return;
            }
        }

        var response = ApplyControlReply(result, out var addedId);
        bool ask = result.Kind is ControlParseKind.Suggest or ControlParseKind.Clarify;
        if (addedId.HasValue || ask || (result.Kind == ControlParseKind.Cancel && !fromModel))
            _controlQuickInput.Text = "";
        if (ask) _controlQuickPrompt = response;
        SetComposerHint(ask ? "" : response, error: result.Kind == ControlParseKind.Ready && !addedId.HasValue);
        if (addedId.HasValue) RenderControlPanel(addedId);
        _controlQuickInput?.Focus(FocusState.Programmatic);
    }

    private void SetComposerHint(string message, bool error = false)
    {
        if (_controlQuickHint is null) return;
        _controlQuickHint.Text = _controlQuickPrompt is null ? message : (_controlQuickPrompt + "\n" + message).Trim();
        _controlQuickHint.Visibility = _controlQuickHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _controlQuickHint.Foreground = ControlBrush(error ? 0xffffb29fu : 0xffd5ceffu);
    }

    private void InsertComposerDictation(string transcript, int epoch)
    {
        if (epoch != _controlQuickEpoch || _controlQuickInput is null || _exitRequested) return;
        var draft = (_controlQuickInput.Text.TrimEnd() + " " + transcript.Trim()).Trim();
        if (draft.Length <= _controlQuickInput.MaxLength)
        {
            _controlQuickInput.Text = draft;
            _controlQuickInput.SelectionStart = draft.Length;
            ReplyText.Text = "Проверь текст и нажми Enter для отправки.";
        }
        else ReplyText.Text = "Слишком длинная фраза. Черновик сохранён, продиктуй короче.";
        CoreStatusText.Text = "Core: подключён";
        ApplyState(OrbState.Idle);
    }

    private void StopControlComposer()
    {
        ++_controlQuickEpoch;
        if (_controlRecording) StopVoiceListening(updateUi: true);
        if (_controlTranscribing) _sttCancellation?.Cancel();
        if (_controlPreviewBusy) _chatCancellation?.Cancel();
        _quickConversation.Reset();
        _controlQuickPrompt = null;
        _controlQuickDraft = _controlQuickInput?.Text ?? _controlQuickDraft;
        _controlQuickInput = null;
        _controlQuickHint = null;
        _controlQuickSend = _controlQuickMic = null;
    }
}

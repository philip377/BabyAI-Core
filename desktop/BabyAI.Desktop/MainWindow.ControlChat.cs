using Microsoft.UI.Xaml;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private async Task<bool> TryControlChatAsync(string message)
    {
        if (_chatAgent is not null || _gingerRunning || GingerChatIntent.IsStart(message))
        {
            _controlConversation.Reset();
            return false;
        }
        var chat = _selectedChatId;
        var now = DateTimeOffset.Now;
        var prefs = _controlPreferences;

        bool approval = ApprovalCard.Visibility == Visibility.Visible ||
            GingerChatConfirmationCard.Visibility == Visibility.Visible;
        if (approval)
        {
            _controlConversation.Reset();
            prefs = prefs with { Suggestions = false };
        }
        var result = _controlConversation.Read(message, chat, now, prefs);
        if (result.Kind == ControlParseKind.None) return false;
        if (ApprovalCard.Visibility == Visibility.Visible)
        {
            _controlConversation.Reset();
            ReplyText.Text = "Сначала реши текущий запрос разрешения. Текст напоминания оставил в поле ввода.";
            return true;
        }
        StopVoiceListening(updateUi: false);
        InvalidateGingerChatContext();
        ClearGingerFollowUp();
        AppendConversation("Вы", message);
        MessageBox.Text = string.Empty;

        if (result.Kind == ControlParseKind.Complex)
        {
            result = approval || message.Length > 500
                ? new(ControlParseKind.Cancel, Message: ControlConversation.Rephrase)
                : await AskControlModelAsync(message, chat, now, prefs);
            if (chat != _selectedChatId || _exitRequested) return true;
        }

        string response;
        if (result.Kind == ControlParseKind.Ready && result.Draft is { } draft)
        {
            try
            {
                _controlStore.Add(draft, DateTimeOffset.Now);
                response = $"Напоминание создано. {ControlDescription(draft)}";
                ControlChanged();
            }
            catch (Exception ex)
            {
                ControlUnavailable(ex);
                response = "Не удалось сохранить задачу. Проверь доступ к локальному хранилищу в разделе «Контроль».";
            }
        }
        else if (result.Kind == ControlParseKind.Suggest && result.Draft is { } offer)
            response = $"Хочешь, я напомню? {ControlDescription(offer)} Ответь «да» или «нет».";
        else
            response = result.Message ?? "Напоминание не создано.";

        AppendConversation("UNIX", response);
        if (chat is not null && message.Length <= 500) _ = RecordControlTurnAsync(chat, message, response);
        if (_expanded && ChatSurface.Visibility == Visibility.Visible) MessageBox.Focus(FocusState.Programmatic);
        return true;
    }

    private static string ControlDescription(ControlDraft draft)
    {
        var time = draft.Due.LocalDateTime.ToString("ddd, d MMMM yyyy 'в' HH:mm", ControlCulture);
        var repeat = draft.Repeat == ControlRepeat.None ? "" : $" · {ControlRepeatLabel(draft.Repeat)}";
        return $"«{draft.Title}» — {time}{repeat}{(draft.Important ? " · Важно" : "")}.";
    }

    private async Task RecordControlTurnAsync(string chat, string message, string response)
    {
        // This is a desktop history event. Saving the task never waits on the worker.
        try { await _bridge.RecordControlChatAsync(chat, message, response); }
        catch (Exception ex) { StartupDiagnostics.Log("Control chat history unavailable: " + ex.GetType().Name); }
    }

    private async Task<ControlParse> AskControlModelAsync(
        string message, string? chat, DateTimeOffset now, ControlPreferences prefs)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_controlLifetime.Token);
        _chatCancellation = cancellation;
        try
        {
            SetBusy(true, canStop: true);
            ReplyText.Text = "Уточняю формулировку с локальной моделью…";
            ApplyState(OrbState.Thinking);
            var phrase = await _bridge.PreviewReminderAsync(message, now, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (chat == _selectedChatId)
                return _controlConversation.ReviewPreview(phrase, chat, now, prefs);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new(ControlParseKind.Cancel);
        }
        catch (TimeoutException)
        {
            return new(ControlParseKind.Cancel, Message:
                "Локальная модель не успела ответить. Задача не создана. Укажи срок в начале сообщения, например «Напомни завтра в 15:00 проверить документы».");
        }
        catch (Exception ex) { StartupDiagnostics.Log("Control preview unavailable: " + ex.GetType().Name); }
        finally
        {
            if (ReferenceEquals(_chatCancellation, cancellation)) _chatCancellation = null;
            SetBusy(false);
            ApplyState(OrbState.Idle);
            ReplyText.Text = "Разбор напоминания завершён.";
        }
        return new(ControlParseKind.Cancel, Message: ControlConversation.Rephrase);
    }
}

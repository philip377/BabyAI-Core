namespace BabyAI.Desktop;

// Single-turn, per-chat clarification. Neither learning nor any permissions
// flow through this object. Model output can only become a pending proposal.
internal sealed class ControlConversation
{
    private string? _chat;
    private DateTimeOffset _until;
    private string? _pending;
    private ControlDraft? _offer;
    private bool _initiative;

    internal void Reset()
    {
        _pending = null;
        _offer = null;
        _initiative = false;
        _chat = null;
    }

    internal ControlParse Read(string message, string? chat, DateTimeOffset now, ControlPreferences prefs)
    {
        if (chat != _chat || now >= _until || (_initiative && !prefs.Suggestions)) Reset();
        var answer = message.Trim().TrimEnd('.', '!').ToLowerInvariant();
        if (_offer is { } offered)
        {
            Reset();
            if (answer is "да" or "давай" or "согласен" or "согласна" or "подтверждаю" or "да, напомни" or "напомни" or "создай")
                return offered.Due > now ? new(ControlParseKind.Ready, offered) :
                    new(ControlParseKind.Cancel, Message: "Это время уже прошло. Укажи задачу и новое время.");
            if (answer is "нет" or "отмена" or "не надо" or "не нужно" or "отмени")
                return new(ControlParseKind.Cancel);
        }
        var result = ControlParser.Parse(message, now, prefs, _pending);
        Reset();
        if (result.Kind == ControlParseKind.Clarify)
        {
            _pending = result.Pending;
            _chat = chat;
            _until = now.AddMinutes(10);
        }
        if (result.Kind == ControlParseKind.Suggest && result.Draft is { } draft)
            return Offer(draft, chat, now, initiative: true);
        return result;
    }

    internal ControlParse ReviewPreview(string phrase, string? chat, DateTimeOffset now, ControlPreferences prefs)
    {
        Reset();
        if (phrase.Length <= 500 && phrase.StartsWith("Напомни ", StringComparison.OrdinalIgnoreCase) &&
            ControlParser.Parse(phrase, now, prefs) is { Kind: ControlParseKind.Ready, Draft: { } draft })
            return Offer(draft, chat, now, initiative: false);
        return new(ControlParseKind.Cancel, Message: Rephrase);
    }

    internal const string Rephrase = "Не смог точно определить задачу и время. Напиши, например, «Напомни завтра в 10:00 проверить отправления». Напоминание не создано.";

    private ControlParse Offer(ControlDraft draft, string? chat, DateTimeOffset now, bool initiative)
    {
        _offer = draft;
        _initiative = initiative;
        _chat = chat;
        _until = now.AddMinutes(10);
        return new(ControlParseKind.Suggest, draft);
    }
}

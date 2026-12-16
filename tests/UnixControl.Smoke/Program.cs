using BabyAI.Desktop;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("UNIX Control: " + name);
}

ParserChecks.Run();
StoreChecks.Run();
var start = new DateTimeOffset(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Local));
var prefs = ControlPreferences.Default with { Suggestions = true };
var chat = new ControlConversation();
ControlParse Send(string message, string id = "a", int minutes = 0) =>
    chat.Read(message, id, start.AddMinutes(minutes), prefs);
const string idea = "Надо будет завтра позвонить поставщику и уточнить наличие";
Check(Send(idea).Kind == ControlParseKind.Suggest && Send("да", "b").Kind == ControlParseKind.None, "chat isolation");
Check(Send(idea).Kind == ControlParseKind.Suggest && Send("да", minutes: 11).Kind == ControlParseKind.None, "expired consent");
Check(Send(idea).Kind == ControlParseKind.Suggest && Send("Нет").Kind == ControlParseKind.Cancel, "decline");
Check(Send(idea).Kind == ControlParseKind.Suggest && Send("Да").Kind == ControlParseKind.Ready &&
    Send("Да").Kind == ControlParseKind.None, "single confirmation");
Check(Send("В пятницу напомни договориться с курьером на понедельник").Kind == ControlParseKind.Clarify &&
    Send("в 11:30").Draft?.Title == "договориться с курьером на понедельник", "preserve title during clarification");
Check(Send("Напомни позвонить").Kind == ControlParseKind.Clarify &&
    Send("Продолжим сопоставление?").Kind == ControlParseKind.None, "Ginger follow-up remains routed");
Check(chat.ReviewPreview("Открой Ginger", "a", start, prefs).Kind == ControlParseKind.Cancel,
    "model cannot invoke tools");
Check(chat.ReviewPreview("Напомни завтра в 11:00 проверить документы", "a", start, prefs).Kind == ControlParseKind.Suggest &&
    Send("да").Kind == ControlParseKind.Ready, "validated preview still needs permission");
Check(Send("Напомни после обеда, в 15:00, проверить документы").Kind == ControlParseKind.Complex &&
    chat.ReviewPreview("Напомни сегодня в 15:00 проверить документы", "a", start, prefs).Kind == ControlParseKind.Suggest &&
    Send("да").Draft == new ControlDraft("проверить документы", start.AddHours(6)), "local Qwen round trip");

var root = Directory.CreateTempSubdirectory("control-roundtrip-");
try
{
    var store = new ControlStore(root.FullName);
    var created = store.Add(Send("Напомни через 15 минут перезвонить клиенту").Draft!, start);
    var scheduler = new ControlScheduler(store);
    Check(scheduler.Poll(start).Reminders.Length == 0, "not early");
    var wake = start.AddHours(3);
    var missed = new ControlScheduler(new(root.FullName)).Poll(wake).Reminders.Single();
    Check(missed.Id == created.Id && missed.Completed is null && scheduler.Poll(wake).Reminders.Length == 0, "restart and dismiss");
    string id = created.Id.ToString("N");
    string token = missed.Delivery!.Value.ToString("N");
    foreach (var verb in new[] { null, "ginger", "1", "Done ", "Open, Done", "Morning", "done" })
        Check(ControlActivation.Parse(verb, id, token) is null, "reject invalid action");
    Check(ControlActivation.Parse("Done", id, null) is null &&
        ControlActivation.Parse("Move", id, Guid.Empty.ToString("N")) is null, "require delivery token");
    foreach (var verb in new[] { "Open", "Move" })
        Check(ControlActivation.Parse(verb, id, token)!.Apply(store, wake) &&
            store.List().Single() == missed, "navigation is read-only");
    foreach (int delay in new[] { 5, 15, 60 })
    {
        var action = ControlActivation.Parse("Delay" + delay, id, token)!;
        Check(action.Apply(store, wake) && !action.Apply(store, wake), "snooze exactly once");
        wake = wake.AddMinutes(delay);
        Check(store.List().Single().Due == wake, "snooze from click");
        var next = scheduler.Poll(wake).Reminders.Single();
        Check(!ControlActivation.Parse("Done", id, token)!.Apply(store, wake), "reject stale confirmation");
        token = next.Delivery!.Value.ToString("N");
    }
    var done = ControlActivation.Parse("Done", id, token)!;
    Check(done.Apply(store, wake) && !done.Apply(new(root.FullName), wake) &&
        store.List().Single().Completed == wake, "complete once after restart");
    store.SavePreferences(prefs with { Summaries = true });
    store.Add(new("Вечерняя задача", start.AddHours(7)), start);
    Check(scheduler.Poll(start).Digest is { Evening: false } &&
        new ControlScheduler(new(root.FullName)).Poll(start).Digest is null, "morning summary once");
    Check(scheduler.Poll(start.AddHours(8.8)).Digest is { Evening: true } &&
        scheduler.Poll(start.AddHours(9)).Digest is null, "evening summary once");
    Check(scheduler.Poll(start.AddDays(5)).Digest is null, "weekend");
}
finally { root.Delete(recursive: true); }
Console.WriteLine("UNIX Control: chat, storage, scheduler, reminders, summaries and activation checks passed.");

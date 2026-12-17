namespace BabyAI.Desktop;

internal static class ParserChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException("UNIX Control: " + description);
        }

        // Monday in the local time zone, before the beginning of work.
        var now = new DateTimeOffset(new DateTime(2026, 12, 14, 8, 15, 0, DateTimeKind.Local));
        var prefs = ControlPreferences.Default;
        ControlParse Read(string text, string? pending = null) => ControlParser.Parse(text, now, prefs, pending);
        ControlDraft Ready(string text, string? pending = null)
        {
            var result = Read(text, pending);
            Check(result.Kind == ControlParseKind.Ready && result.Draft?.Due > now, "expected a future reminder: " + text);
            return result.Draft!;
        }

        string Clarify(string text, string? pending = null)
        {
            var result = Read(text, pending);
            Check(result.Kind == ControlParseKind.Clarify && result.Draft == null &&
                !string.IsNullOrEmpty(result.Pending) && !string.IsNullOrEmpty(result.Message), "expected clarification: " + text);
            return result.Pending!;
        }

        Check(Ready("Напомни через 15 минут перезвонить клиенту.") ==
            new ControlDraft("перезвонить клиенту", now.AddMinutes(15)), "relative minutes");
        Check(Ready("Завтра в 10 утра проверить отправления СДЭК.") ==
            new ControlDraft("проверить отправления СДЭК", now.AddDays(1).AddMinutes(105)), "preserve title casing");
        Check(Ready("Через два часа проверить, пришёл ли товар.") ==
            new ControlDraft("проверить, пришёл ли товар", now.AddHours(2)), "embedded question");
        Check(Ready("Через два часа проверить, пришёл ли товар?").Title.EndsWith('?'), "keep embedded question mark");
        Check(Ready("Каждый понедельник в 12 часов делать сверку.") ==
            new ControlDraft("делать сверку", now.AddMinutes(225), ControlRepeat.Weekly), "weekly");
        Check(Ready("Напомни перед уходом проверить неоплаченные накладные.") ==
            new ControlDraft("проверить неоплаченные накладные", now.AddMinutes(570)), "before leaving");

        var friday = Clarify("В пятницу напомни договориться с курьером на понедельник.");
        var task = Ready("в 11:30", friday);
        Check(task.Title == "договориться с курьером на понедельник" &&
            task.Due == now.AddDays(4).AddMinutes(195), "date in title stays in title");
        Check(Read("отмена", friday).Kind == ControlParseKind.Cancel && Read("отмена").Kind == ControlParseKind.None,
            "only cancel a pending clarification");
        var missing = Clarify("Напомни завтра в 11:30");
        Check(Ready("Позвонить в офис", missing).Title == "Позвонить в офис", "missing text");
        Check(Ready("текст: Сверка", missing).Title == "Сверка", "explicit short title");
        Check(Ready("12", friday).Due == now.AddDays(4).AddMinutes(225), "hour-only reply");
        Check(Ready("в 11:30", Clarify("Напомни завтра утром позвонить")).Due ==
            now.AddDays(1).AddMinutes(195), "replace an imprecise time");
        var afterMidnight = ControlParser.Parse("в 11:30", now.AddDays(1), prefs, Clarify("Напомни завтра позвонить"));
        Check(afterMidnight.Draft?.Due == now.AddDays(1).AddMinutes(195), "resolved day survives midnight");
        Check(Ready("в 16:00", Clarify("завтра", Clarify("Напомни сделать отчёт"))).Due ==
            now.AddDays(1).AddMinutes(465), "separate day and time");
        Check(Ready("Напомни купить хлеб завтра в 7 вечера").Due == now.AddDays(1).AddMinutes(645), "trailing date and time");
        Check(Ready("Важно! Напомни 21 декабря в 9:05 проверить отчёт").Important, "important");
        Check(Ready("Напомни 21.12.2026 в 9 часов 5 минут проверить отчёт").Due ==
            now.AddDays(7).AddMinutes(50), "numeric date and minute words");
        Check(Ready("Напомни через полтора часа отправить документы").Due == now.AddMinutes(90), "half-hour phrase");
        Check(Ready("Напомни через 1 час 30 минут отправить документы").Due == now.AddMinutes(90), "combined duration");
        Check(Ready("Ежедневно в 7:00 делать зарядку") ==
            new ControlDraft("делать зарядку", now.AddDays(1).AddMinutes(-75), ControlRepeat.Daily), "daily rollover");
        Check(Ready("По будням в 10:00 звонить").Repeat == ControlRepeat.Weekdays, "weekdays");
        var custom = prefs with { WorkDays = 1 << (int)DayOfWeek.Wednesday, WorkEnd = new TimeOnly(16, 0) };
        Check(ControlParser.Parse("Напомни перед уходом позвонить", now, custom).Draft?.Due ==
            now.AddDays(2).AddMinutes(450), "custom work schedule");
        Check(ControlParser.Parse("Каждый понедельник в 8:00 сделать отчёт", now, custom).Draft?.Due ==
            now.AddDays(7).AddMinutes(-15), "next weekly occurrence");
        Check(Ready("завтра", Clarify("Напомни сегодня в 06:00 позвонить")).Due ==
            now.AddDays(1).AddMinutes(-135), "past time needs an explicit new date");
        Clarify("Напомни завтра в 25:00 позвонить");
        Clarify("Напомни завтра в 12:92 позвонить");
        Clarify("Напомни через 0 минут позвонить");
        Clarify("Напомни 30.02.2027 в 11:00 позвонить");
        Clarify("Напомни 20-го в 11:00 позвонить");
        Clarify("Напомни 10.01 в 11:00 позвонить");
        Clarify("Напомни 01.02.2024 в 12:00 позвонить");
        Clarify("Напомни завтра утром позвонить");
        var suggestion = "Надо будет завтра позвонить поставщику и уточнить наличие";
        Check(Read(suggestion).Kind == ControlParseKind.None, "suggestions off");
        var proposed = ControlParser.Parse(suggestion, now, prefs with { Suggestions = true });
        Check(proposed.Kind == ControlParseKind.Suggest && proposed.Draft ==
            new ControlDraft("позвонить поставщику и уточнить наличие", now.AddDays(1).AddMinutes(45)), "opt-in suggestion");
        foreach (var phrase in new[] { "Продолжим сопоставление?", "Открой Ginger", "В чём проблема?",
            "Не напоминай завтра в 10 позвонить", "Напомни, как работает Ginger?", "Когда завтра в 10 придёт товар?",
            "Завтра в 10 будет дождь?", "Давай продолжим", "Мне сказали напомнить завтра", "Привет", "Что нового?",
            "Завтра в 10 стоимость часа изменится", "Завтра в 10 нужно позвонить", "Напомни, что у меня завтра" })
        {
            Check(Read(phrase).Kind == ControlParseKind.None && Read(phrase, friday).Kind == ControlParseKind.None &&
                Read(phrase, missing).Kind == ControlParseKind.None, "ordinary chat: " + phrase);
        }
        Check(Read("Напомни за 30 минут до встречи позвонить").Kind == ControlParseKind.Complex, "complex condition");
        Check(Read("Напомни в следующую пятницу в 10:00 проверить документы").Kind == ControlParseKind.Complex,
            "ambiguous week never becomes a draft");
        Check(Read("Напомни после обеда, в 15:00, проверить документы").Kind == ControlParseKind.Complex,
            "complex time phrase");
        Console.WriteLine("PASS UNIX Control reminder parsing and clarifications");
    }
}

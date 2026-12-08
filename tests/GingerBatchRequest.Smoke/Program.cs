using BabyAI.Desktop;
using System.Globalization;

BatchRequestTests.Run();

internal static class BatchRequestTests
{
    private static int _checks;
    private const string Thirty = "Сопоставь 30 позиций текущего прайса автоматически";
    private const string Expired = "Автоматическое задание не запущено: указанный срок на сегодня уже истёк. " +
        "Отправь новую команду с будущим временем в пределах ближайших 4 часов.";
    private const string TooDistant = "Автоматическое задание не запущено: указанный срок больше чем через 4 часа. " +
        "Отправь новую команду со сроком в пределах ближайших 4 часов.";
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 1, 35, 0, TimeSpan.FromHours(3));

    private static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new Exception(message);
    }
    private static void Accepted(string text, DateTimeOffset now, int count, DateTimeOffset deadline)
    {
        Check(GingerBatchRequest.TryParse(text, now, out var request) && request is not null, "Explicit request rejected: " + text);
        Check(request!.Count == count && request.Count is >= 1 and <= 30, "Count changed or escaped limit");
        Check(request.DeadlineUtc == deadline.ToUniversalTime() && request.DeadlineUtc.Offset == TimeSpan.Zero, "Deadline lost local date/offset or UTC conversion");
        Check(request.DeadlineUtc > now, "Parser accepted an expired request");
        var rejection = "previous rejection";
        Check(GingerBatchRequest.TryParse(text, now, out var explained, out rejection) && explained == request && rejection is null,
            "Accepted request differs between overloads or retained a rejection");
    }
    private static void Rejected(string? text, DateTimeOffset? now = null, string? expectedRejection = null)
    {
        // An invalid follow-up must also clear a caller's previously parsed value.
        Check(GingerBatchRequest.TryParse(Thirty, Now, out var request), "Valid setup request failed");
        Check(!GingerBatchRequest.TryParse(text, now ?? Now, out request), "Unexpected matching authorization: " + text);
        Check(request is null, "Rejected request retained prior authorization-shaped data");
        Check(GingerBatchRequest.TryParse(Thirty, Now, out request), "Valid setup request failed");
        var rejection = "previous rejection";
        Check(!GingerBatchRequest.TryParse(text, now ?? Now, out request, out rejection) && request is null,
            "Explained rejection retained or created a request");
        Check(rejection == expectedRejection, "Incorrect deadline classification or non-command consumed: " + text);
    }

    internal static void Run()
    {
        Accepted(Thirty, Now, 30, Now.AddHours(2));
        Check(GingerBatchRequest.TryParse("Контрольный проход: Сопоставь 10 позиций текущего прайса автоматически", Now, out var control)
            && control!.LimitVisitedRows && control.Count == 10, "Explicit visited-row limit missing");
        Check(GingerBatchRequest.TryParse(Thirty, Now, out var ordinary) && !ordinary!.LimitVisitedRows, "Changed ordinary success quota");
        const string bounded = "Контрольный проход: Сопоставь 10 позиций текущего прайса автоматически";
        Check(GingerBatchRequest.TryParse(bounded + " со строки 18", Now, out var exact) &&
            exact!.LimitVisitedRows && exact.ExpectedFirstPosition == 18, "Explicit start lost");
        exact!.RequireStartingPosition(18);
        bool blocked = false;
        try { exact.RequireStartingPosition(13); }
        catch (InvalidDataException) { blocked = true; }
        Check(blocked, "Control run accepted another starting position");
        ordinary!.RequireStartingPosition(13);
        Rejected(Thirty + " со строки 18");
        Rejected(bounded + " со строки 0");
        Rejected(bounded + " со строки 501");
        Rejected("Не запускай контрольный проход: " + Thirty);
        Accepted(Thirty + " до 05:00", Now, 30, new(2026, 11, 29, 5, 0, 0, Now.Offset));
        Accepted("  СОПОСТАВЬ  30  ТОВАРОВ ТЕКУЩЕГО ПРАЙСА АВТОМАТИЧЕСКИ!  ", Now, 30, Now.AddHours(2));
        Accepted(Thirty + ".", Now, 30, Now.AddHours(2));
        for (var count = 1; count <= 30; count++)
        {
            var noun = count is 1 or 21 ? "позицию" : count is 2 or 3 or 4 or 22 or 23 or 24 ? "позиции" : "позиций";
            var goods = count is 1 or 21 ? "товар" : count is 2 or 3 or 4 or 22 or 23 or 24 ? "товара" : "товаров";
            Accepted($"Сопоставь {count} {noun} текущего прайса автоматически", Now, count, Now.AddHours(2));
            Accepted($"Сопоставь {count} {goods} текущего прайса автоматически до 03:00", Now, count, new(2026, 11, 29, 3, 0, 0, Now.Offset));
        }
        foreach (var text in new string?[]
        {
            null, "", " ", "продолжим", "продолжим сопоставление?", "Продолжи автоматически", "ну как?", "Да", "Подтверждаю",
            Thirty + "?", "Не " + Thirty, "не надо " + Thirty, Thirty + ", но не запускай", "Можно " + Thirty + "?",
            "Модель сказала: " + Thirty, "Пользователь: " + Thirty, "Разрешаю: " + Thirty,
            '"' + Thirty + '"', '«' + Thirty + '»', "'" + Thirty + "'", "`" + Thirty + "`", "```\n" + Thirty + "\n```", "> " + Thirty,
            Thirty + "\nПродолжим", Thirty.Replace("прайса", "прайса\n"), Thirty.Replace("прайса", "прайса\t"), Thirty + "\0",
            Thirty.Replace("30", "0"), Thirty.Replace("30", "31"), Thirty.Replace("30", "300"), Thirty.Replace("30", "-30"),
            Thirty.Replace("30", "+30"), Thirty.Replace("30", "030"), Thirty.Replace("30", "30.0"), Thirty.Replace("30", "тридцать"),
            Thirty.Replace("30", "３０"), Thirty.Replace("30", "1"), Thirty.Replace("позиций", "товары"),
            Thirty.Replace("текущего", "другого"), Thirty.Replace("автоматически", "вручную"), Thirty.Replace(" автоматически", ""),
            Thirty.Replace("Сопоставь", "Сопоставить"), Thirty.Replace("Сопоставь", "Сопоставьте"), Thirty.Replace("Сопоставь", "Сопоставь\u200b"),
            Thirty + " до 5:00", Thirty + " до 24:00", Thirty + " до 05:60", Thirty + " до 05:0", Thirty + " до 05:00 завтра",
            Thirty + " до 05:00 МСК", Thirty + " до 05:00 UTC", Thirty + " до 05:00 до 06:00", Thirty + " до 05:00?",
            Thirty + " до 05:00:00", Thirty + " до 05:00, затем ещё 30", new string(' ', 513) + Thirty
        }) Rejected(text);

        Rejected(Thirty + " до 01:35", expectedRejection: Expired); // Exactly now is not future.
        Rejected(Thirty + " до 01:34", expectedRejection: Expired);
        Rejected(Thirty + " до 00:05", expectedRejection: Expired); // Never interpret an earlier time as tomorrow.
        Rejected(Thirty + " до 05:36", expectedRejection: TooDistant); // More than four hours.
        var atOne = new DateTimeOffset(2026, 11, 29, 1, 0, 0, Now.Offset);
        Accepted(Thirty + " до 05:00", atOne, 30, atOne.AddHours(4));
        Rejected(Thirty + " до 05:00", atOne.AddTicks(-1), TooDistant);
        var deadline = atOne.AddHours(4);
        Accepted(Thirty + " до 05:00", deadline.AddTicks(-1), 30, deadline);
        Rejected(Thirty + " до 05:00", deadline, Expired);
        Rejected(Thirty + " до 05:00", deadline.AddTicks(1), Expired);
        var midnight = new DateTimeOffset(2026, 11, 29, 23, 30, 0, Now.Offset);
        Accepted(Thirty, midnight, 30, midnight.AddHours(2));
        Rejected(Thirty + " до 01:30", midnight, Expired);
        foreach (var offset in new[] { TimeSpan.Zero, TimeSpan.FromHours(-7), TimeSpan.FromHours(14),
            TimeSpan.FromHours(-12), TimeSpan.FromMinutes(345) })
        {
            var local = new DateTimeOffset(2026, 12, 31, 1, 35, 0, offset);
            Accepted(Thirty + " до 05:00", local, 30, new(2026, 12, 31, 5, 0, 0, offset));
            Rejected(Thirty + " до 01:35", local, Expired);
            Rejected(Thirty + " до 05:36", local, TooDistant);
            Accepted(Thirty + " до 05:35", local, 30, local.AddHours(4));
            Rejected(Thirty + " до 05:35", local.AddTicks(-1), TooDistant);
            Rejected(Thirty + " до 00:01", local, Expired);
        }
        // Expired-looking text must not become a recognized deadline rejection
        // until the entire command, count and grammatical noun have passed.
        foreach (var time in new[] { "01:34", "05:36" })
        foreach (var invalid in new[] {
            "Не " + Thirty, "\"" + Thirty, Thirty.Replace("30", "31"), Thirty.Replace("30", "1"),
            "Можно " + Thirty, Thirty.Replace("позиций", "товары"), Thirty.Replace("Сопоставь", "Сопоставить"),
            Thirty.Replace("текущего", "любого"), Thirty + "\n"
        }) Rejected(invalid + " до " + time);
        Rejected(Thirty + " до 01:34?");
        Rejected("«" + Thirty + " до 01:34»");
        Rejected(Thirty + " до 05:36 завтра");
        Rejected(Thirty, DateTimeOffset.MaxValue); // TryParse must not throw on range overflow.
        Rejected(Thirty + " до 23:59", DateTimeOffset.MaxValue, Expired);
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Accepted(Thirty.ToUpperInvariant() + " ДО 05:00", Now, 30, deadline);
            Rejected(Thirty + " до 05.00");
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
        Console.WriteLine($"PASS: {_checks} explicit batch request/count/local-deadline checks; no UI, model, clock access or persistent grants");
    }
}

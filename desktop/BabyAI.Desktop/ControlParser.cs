using System.Text.Json;
using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

internal static class ControlParser
{
    // Only consume scheduling phrases at the edges. A second date in the task
    // itself ("договориться с курьером на понедельник") belongs to the title.
    private const string Number = @"\d{1,5}|один|одну|два|две|три|четыре|пять|шесть|семь|восемь|девять|десять|одиннадцать|двенадцать|пятнадцать|двадцать|тридцать|сорок";
    private const string Months = "января|февраля|марта|апреля|мая|июня|июля|августа|сентября|октября|ноября|декабря";
    private const string Duration =
        @"(?<relative>через (?:(?<half>полчаса|полтора часа)|(?:(?<n>" + Number + @") ?)?" +
        @"(?<unit>минут[уы]?|мин\.?|час(?:а|ов)?|ч\.?|день|дня|дней|недел[юиь])(?: (?<extra>\d{1,2}) мин(?:ут[ы]?)?)?))";
    private const string Calendar =
        @"(?<daily>каждый день|ежедневно)|(?<workdays>по будням|каждый рабочий день|по рабочим дням)" +
        @"|(?<boundary>перед уходом(?: с работы)?|в конце рабочего дня|в начале рабочего дня)" +
        @"|(?:на )?(?<when>сегодня|завтра|послезавтра)" +
        @"|(?:(?<weekly>кажд(?:ый|ую|ое)|по)|во?|на) (?<weekday>понедельник(?:ам)?|вторник(?:ам)?|сред[уа]|средам|четверг(?:ам)?|пятниц[ау]|пятницам|суббот[ау]|субботам|воскресенье|воскресеньям)" +
        @"|(?:на )?(?<date>(?<d>\d{1,2})(?:\.(?<month>\d{1,2})(?:\.(?<year>\d{2,4}))?| (?<name>" + Months + @")(?: (?<year>\d{4})(?: года| г\.)?)?|-го)" +
        @"|(?<year>\d{4})-(?<month>\d{2})-(?<d>\d{2}))";
    private const string Clock =
        @"(?<clock>(?:(?:в|к|на) )?(?<h>\d{1,2}):(?<m>\d+)(?!:)|(?:в|к) (?<h>\d{1,2})\.(?<m>\d+)" +
        @"|(?:в|к|на) (?<h>" + Number + @")(?!:)(?: час(?:а|ов)?(?: (?<minutes>\d{1,2}) мин(?:ут[уы]?)?)?)?" +
        @"|в (?<one>час))(?<period> утра| дня| вечера| ночи)?" +
        @"|(?<noon>в полдень|в полночь)|(?<vague>утром|вечером|дн[её]м|ночью)";
    private const string Schedule = Duration + "|" + Calendar + "|" + Clock;

    private const string Request =
        @"(?<explicit>напомни(?:те)?(?: мне)?|(?:создай|поставь|добавь|запланируй) (?:мне )?(?:напоминание|задачу)|напоминание(?=:))" +
        @"|(?<important>очень важно|важное?|срочное?)|(?<idea>(?:надо|нужно)(?: будет)?)" +
        @"|(?<polite>пожалуйста|unix|юникс)";

    private static Regex Pattern(string expression) => new(expression,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromMilliseconds(150));

    private static readonly Regex Prefix = Pattern("^(?:" + Schedule + "|" + Request + @")(?=$|[\s,!:]|[—-] )");
    private static readonly Regex Suffix = Pattern(@"(?<=\s)(?:" + Schedule + ")$");
    private static readonly Regex Action = Pattern(
        @"^(?:не забыть )?(?!(?:новости|гости|память|печать|почти)\b)[а-яё]+(?:[аеиоуыя]ть(?:ся)?|[дзсй]ти(?:сь)?|чь(?:ся)?)\b");
    private static readonly Regex TitleReply = Pattern(@"^(?:(?:об?|про) .+|текст: .+|«.+»)$");
    private static readonly Regex Cancel = Pattern(
        @"^(?:нет|отмена|отмени(?: напоминание)?|(?:нет,? )?не надо|не нужно|не ставь|не создавай|не напоминай|передумала?|забудь)$");
    private static readonly Regex Question = Pattern(
        @"^(?:кто|что такое|как|сколько|где|почему|зачем|когда|какой|какая|какие|о ч[её]м|чем|на ч[её]м|что мы|что у меня)\b");
    private static readonly Regex OtherSchedule = Pattern(
        @"^(?:через|за \d+|кажд\w+|еженедельно|ежемесячно|раз в|на следующ\w+|после|до|по выходным|в следующ\w+|в \d+|на \d+|вчера|позавчера|если|когда|или|либо)\b");

    // The caller holds this in memory only for the lifetime of a clarification.
    // Keep the resolved date so that a reply after midnight does not shift it.
    private sealed class Fields
    {
        public string Title { get; set; } = "";
        public DateOnly? Day { get; set; }
        public TimeOnly? Time { get; set; }
        public DateTimeOffset? After { get; set; }
        public ControlRepeat Repeat { get; set; }
        public bool Important { get; set; }
        public bool Workday { get; set; }
        public bool NeedDay { get; set; }
        public bool NeedTime { get; set; }
        internal bool HasDate => Day.HasValue || NeedDay;
        internal bool HasTime => Time.HasValue || NeedTime;
        internal bool Scheduled => HasDate || HasTime || After.HasValue || Repeat != ControlRepeat.None;
    }

    internal static ControlParse Parse(string text, DateTimeOffset now,
        ControlPreferences preferences, string? pending = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2000) return new(ControlParseKind.None);
        var input = Regex.Replace(text.Trim(), @"\s+", " ").TrimEnd(' ', '.', '!');
        try
        {
            return Read(input, now.ToLocalTime(), preferences, pending);
        }
        catch (RegexMatchTimeoutException) { return new(ControlParseKind.None); }
    }

    private static ControlParse Read(string input, DateTimeOffset now, ControlPreferences prefs, string? pending)
    {
        var today = DateOnly.FromDateTime(now.DateTime);
        var fields = new Fields();
        bool request = false, idea = false, conflict = false;
        if (pending != null && Cancel.IsMatch(input)) return new(ControlParseKind.Cancel);

        while (Prefix.Match(input) is { Success: true } token)
        {
            if (token.Groups["explicit"].Success) request = true;
            else if (token.Groups["important"].Success) fields.Important = true;
            else if (token.Groups["idea"].Success) idea = true;
            else if (!token.Groups["polite"].Success && !Apply(token, fields, now, today, prefs)) conflict = true;
            input = input[token.Length..].TrimStart(' ', ',', '!', ':', '—', '-');
        }

        if (request && !fields.Scheduled && Question.IsMatch(input))
            return new(ControlParseKind.None);
        if (request || idea)
        {
            bool scheduled = fields.Scheduled;
            while (Suffix.Match(input) is { Success: true } tail &&
                !(scheduled && tail.Value.StartsWith("на ", StringComparison.OrdinalIgnoreCase)) &&
                Apply(tail, fields, now, today, prefs))
                input = input[..tail.Index].TrimEnd(' ', ',');
        }
        fields.Title = input;
        if (!request && !idea && pending != null && !conflict &&
            Reply(fields, pending) is { } updated)
            return Resolve(updated, now, today, prefs, false);

        var question = input.EndsWith('?') && !input.Contains(',');
        if (!request && (!fields.Scheduled || question || !Action.IsMatch(input) || (idea && !prefs.Suggestions)))
            return new(ControlParseKind.None);
        if (request && !fields.Scheduled && question) return new(ControlParseKind.None);

        if (conflict || OtherSchedule.IsMatch(input))
            return new(request ? ControlParseKind.Complex : ControlParseKind.None);
        return Resolve(fields, now, today, prefs, idea && !request);
    }

    private static Fields? Reply(Fields answer, string pending)
    {
        Fields? prior;
        try { prior = JsonSerializer.Deserialize<Fields>(pending); }
        catch (JsonException) { return null; }
        if (prior is null || prior.Title is null) return null;
        if (prior.Title.Length > 0 && prior.Time is null && !answer.Scheduled &&
            answer.Title.Length is 1 or 2 && int.TryParse(answer.Title, out int hour) && hour is >= 0 and < 24)
        {
            prior.Time = new TimeOnly(hour, 0);
            prior.NeedTime = false;
            return prior;
        }
        if (answer.Title.Length > 0)
        {
            if (prior.Title.Length > 0 || (!Action.IsMatch(answer.Title) && !TitleReply.IsMatch(answer.Title)) ||
                (answer.Title.EndsWith('?') && !answer.Title.Contains(','))) return null;
            prior.Title = answer.Title.StartsWith("текст: ", StringComparison.OrdinalIgnoreCase)
                ? answer.Title[7..] : answer.Title;
        }
        else if (!answer.Scheduled) return null;
        if (answer.After.HasValue)
        {
            if (prior.Repeat != ControlRepeat.None) return null;
            answer.Title = prior.Title;
            answer.Important |= prior.Important;
            return answer;
        }
        if (answer.HasDate)
        {
            prior.Day = answer.Day;
            prior.NeedDay = answer.NeedDay;
            prior.After = null;
        }
        if (answer.HasTime)
        {
            prior.Time = answer.Time;
            prior.NeedTime = answer.NeedTime;
            prior.Workday = answer.Workday;
            prior.After = null;
        }
        if (answer.Repeat != ControlRepeat.None) prior.Repeat = answer.Repeat;
        prior.Important |= answer.Important;
        return prior;
    }

    private static bool Apply(Match token, Fields f, DateTimeOffset now, DateOnly today, ControlPreferences prefs)
    {
        string Part(string name) => token.Groups[name].Value.Trim().ToLowerInvariant();
        bool Has(string name) => token.Groups[name].Success;
        if (Has("relative"))
        {
            if (f.Scheduled) return false;
            var count = Has("n") ? Value(Part("n")) : 1;
            var unit = Part("unit");
            if (count < 1) { f.NeedTime = true; return true; }
            if (unit.StartsWith('д') || unit.StartsWith('н'))
            {
                if (Has("extra")) return false;
                f.Day = today.AddDays(count * (unit.StartsWith('н') ? 7 : 1));
                return true;
            }
            var minutes = Part("half") switch
            {
                "полтора часа" => 90,
                "полчаса" => 30,
                _ => count * (unit.StartsWith('ч') ? 60 : 1)
            };
            if (Has("extra"))
            {
                if (!unit.StartsWith('ч') || Value(Part("extra")) >= 60) return false;
                minutes += Value(Part("extra"));
            }
            // Elapsed minutes and hours cross daylight-saving transitions as instants.
            f.After = now.AddMinutes(minutes).ToLocalTime();
            return true;
        }
        if (f.After.HasValue) return false;
        if (Has("daily") || Has("workdays"))
        {
            if (f.Repeat != ControlRepeat.None) return false;
            f.Repeat = Has("daily") ? ControlRepeat.Daily : ControlRepeat.Weekdays;
            return true;
        }
        if (Has("when") || Has("weekday") || Has("date"))
        {
            if (f.HasDate) return false;
            if (Has("when"))
                f.Day = today.AddDays(Part("when") switch { "завтра" => 1, "послезавтра" => 2, _ => 0 });
            else if (Has("weekday"))
            {
                if (Has("weekly") && f.Repeat != ControlRepeat.None) return false;
                var weekday = Part("weekday")[..2] switch
                {
                    "по" => 1, "вт" => 2, "ср" => 3, "че" => 4, "пя" => 5, "су" => 6, _ => 0
                };
                f.Day = today.AddDays((weekday - (int)today.DayOfWeek + 7) % 7);
                if (Has("weekly")) f.Repeat = ControlRepeat.Weekly;
            }
            else
            {
                int year = Has("year") ? Value(Part("year")) : today.Year;
                int month = Has("name") ? Array.IndexOf(Months.Split('|'), Part("name")) + 1 : Value(Part("month"));
                int day = Value(Part("d"));
                if (year < today.Year || year >= 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                    f.NeedDay = true;
                else f.Day = new(year, month, day);
            }
            return true;
        }

        if (f.HasTime) return false;
        if (Has("boundary"))
        {
            if (Part("boundary").StartsWith("перед", StringComparison.Ordinal) &&
                prefs.WorkEnd.ToTimeSpan() - prefs.WorkStart.ToTimeSpan() < TimeSpan.FromMinutes(15))
            {
                f.NeedTime = true;
                return true;
            }
            f.Workday = true;
            f.Time = Part("boundary") switch
            {
                "в начале рабочего дня" => prefs.WorkStart,
                "в конце рабочего дня" => prefs.WorkEnd,
                _ => prefs.WorkEnd.AddMinutes(-15)
            };
        }
        else if (Has("noon")) f.Time = Part("noon") == "в полдень" ? new(12, 0) : TimeOnly.MinValue;
        else if (Has("vague")) f.NeedTime = true;
        else
        {
            int hour = Has("one") ? 1 : Value(Part("h"));
            int minute = Has("m") ? Value(Part("m")) : Has("minutes") ? Value(Part("minutes")) : 0;
            if (hour is < 0 or > 23 || minute is < 0 or > 59 || (Has("m") && Part("m").Length != 2) ||
                (Has("period") && hour is < 1 or > 12))
                f.NeedTime = true;
            else
            {
                if (Has("period")) hour = hour % 12 + (Part("period") is "дня" or "вечера" ? 12 : 0);
                f.Time = new(hour, minute);
            }
        }
        return true;
    }

    private static int Value(string number) => number switch
    {
        "один" or "одну" => 1, "два" or "две" => 2, "три" => 3, "четыре" => 4, "пять" => 5,
        "шесть" => 6, "семь" => 7, "восемь" => 8, "девять" => 9, "десять" => 10,
        "одиннадцать" => 11, "двенадцать" => 12, "пятнадцать" => 15, "двадцать" => 20,
        "тридцать" => 30, "сорок" => 40, _ => int.TryParse(number, out var value) ? value : -1
    };

    private static ControlParse Resolve(Fields f, DateTimeOffset now, DateOnly today,
        ControlPreferences prefs, bool suggestion)
    {
        ControlParse Ask(string message) => suggestion ? new(ControlParseKind.None) :
            new(ControlParseKind.Clarify, Message: message, Pending: JsonSerializer.Serialize(f));

        if (f.NeedDay || f.Day < today)
        {
            f.Day = null;
            f.NeedDay = true;
            return Ask("На какую дату поставить напоминание? Укажи будущую дату в формате ДД.ММ.ГГГГ.");
        }
        if (f.Title.Length > 300 || f.Title.Any(char.IsControl))
        {
            f.Title = "";
            return Ask("Сократи текст напоминания до 300 символов.");
        }
        if (f.Title.Length == 0) return Ask("О чём напомнить? Например, «проверить отправления».");
        if (suggestion && f.Day.HasValue && !f.HasTime) f.Time = prefs.WorkStart;
        var due = f.After;
        if (due == null)
        {
            if (f.Time is not { } at)
                return Ask(f.HasDate || f.Repeat != ControlRepeat.None
                    ? "Во сколько напомнить? Например, в 11:30."
                    : "Когда напомнить? Например, завтра в 11:30 или через 15 минут.");

            bool workday = f.Workday || f.Repeat == ControlRepeat.Weekdays;
            int interval = f.Repeat == ControlRepeat.Weekly ? 7 : 1;
            for (int delta = 0; delta <= 7; delta += interval)
            {
                var day = (f.Day ?? today).AddDays(delta);
                if (workday && !prefs.IsWorkday(day))
                {
                    if (f.Day.HasValue) break;
                    continue;
                }
                var local = day.ToDateTime(at);
                if (TimeZoneInfo.Local.IsInvalidTime(local) || TimeZoneInfo.Local.IsAmbiguousTime(local))
                {
                    f.Day = day;
                    f.Time = null;
                    return Ask("Из-за перевода часов это время неоднозначно или недоступно. Во сколько ещё можно напомнить?");
                }
                var occurrence = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
                if (occurrence > now) { due = occurrence; break; }
                if (f.Repeat == ControlRepeat.None && (!workday || f.Day.HasValue))
                {
                    f.Day = null;
                    f.NeedDay = true;
                    return Ask($"Это время уже прошло. На какой день поставить напоминание в {at:HH:mm}?");
                }
            }
        }
        if (due is null || due <= now)
        {
            f.After = null;
            f.Day = null;
            f.Time = null;
            f.Workday = false;
            return Ask("На этот срок поставить напоминание не получится. Укажи будущую дату и время.");
        }

        return new(suggestion ? ControlParseKind.Suggest : ControlParseKind.Ready,
            new ControlDraft(f.Title, due.Value, f.Repeat, f.Important));
    }
}

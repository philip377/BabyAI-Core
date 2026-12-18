using System.Text.Json;
using System.Text.RegularExpressions;
using static BabyAI.Desktop.GingerTitleKey;
namespace BabyAI.Desktop;

public sealed record GingerLearnedPair(string Supplier, string Source, string Candidate, string Reason,
    bool AllowAutomatic, DateTimeOffset RecordedAt);

public sealed class GingerLearning
{
    public sealed record AutomaticDecision(string Candidate, string Basis, string Explanation);
    public sealed record AutomaticAssessment(AutomaticDecision? Decision, string Reason);
    public sealed record LanguageLesson(string Supplier, string Text, string Understanding, bool Enabled,
        DateTimeOffset RecordedAt, string LessonId = "legacy");
    public LanguageLesson? LessonForReview(string supplier, string source)
    {
        if (GingerChatItem.SupplierExclusion(source) is not null) return null;
        // Never replace an explicit pair decision (including revocation) with a model guess.
        if (Read().Any(pair => pair.Supplier == supplier && pair.Source == source)) return null;
        var active = ReadLanguageLessons(supplier).Where(lesson => lesson.Enabled).ToArray();
        if (active.Length == 0) return null;
        var text = ComposeLanguageLessons(active);
        return active.Length == 1 ? active[0] : new(supplier, text,
            "Действующие подтверждённые уроки поставщика.", true,
            active.Max(lesson => lesson.RecordedAt), "aggregate");
    }

    // Compatibility reader for callers that still expect the last published record.
    // Decisions and editors must use the complete bundle, not this single record.
    public LanguageLesson? ReadLanguageLesson(string supplier)
        => ReadLanguageLessonHistory().LastOrDefault(item => item.Supplier == supplier);

    public IReadOnlyList<LanguageLesson> ReadLanguageLessons(string supplier)
    {
        var current = new Dictionary<string, LanguageLesson>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var lesson in ReadLanguageLessonHistory().Where(item => item.Supplier == supplier))
        {
            if (!current.ContainsKey(lesson.LessonId)) order.Add(lesson.LessonId);
            current[lesson.LessonId] = lesson;
        }
        // First publication fixes order; editing or revoking a lesson cannot move it.
        return order.Select(id => current[id]).ToArray();
    }

    private IReadOnlyList<LanguageLesson> ReadLanguageLessonHistory()
    {
        var folder = Path.Combine(_directory, "language-lessons");
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal)
            .Select(path =>
            {
                var lesson = JsonSerializer.Deserialize<LanguageLesson>(File.ReadAllText(path))
                    ?? throw new InvalidDataException("Повреждён урок поставщика.");
                ValidateLanguageLesson(lesson);
                return lesson;
            }).ToArray();
    }

    public static string ComposeLanguageLessons(IEnumerable<LanguageLesson> lessons)
    {
        var bundle = lessons.ToArray();
        foreach (var lesson in bundle) ValidateLanguageLesson(lesson);
        if (bundle.Select(lesson => lesson.Supplier).Distinct(StringComparer.Ordinal).Skip(1).Any())
            throw new InvalidDataException("Нельзя объединить уроки разных поставщиков.");
        if (bundle.Select(lesson => lesson.LessonId).Distinct(StringComparer.Ordinal).Count() != bundle.Length)
            throw new InvalidDataException("В наборе несколько версий одного урока. Заново прочитай уроки поставщика.");
        var active = bundle.Where(lesson => lesson.Enabled).ToArray();
        if (active.Select(lesson => lesson.Text.Trim()).Distinct(StringComparer.Ordinal).Count() != active.Length)
            throw new InvalidDataException("Такое объяснение уже есть среди действующих уроков поставщика.");
        var text = active.Length == 1 ? active[0].Text
            : string.Join("\n\n", active.Select((lesson, index) => $"{index + 1}. {lesson.Text}"));
        if (text.Length > 4000)
            throw new InvalidDataException("Общий текст действующих уроков превышает 4000 символов. Сократи или отключи ненужные уроки; сохранённые объяснения не изменены.");
        return text;
    }

    public void SaveLanguageLesson(LanguageLesson lesson)
        => WriteLanguageLesson(lesson, null, null, compare: false);

    public void SaveLanguageLessonIfUnchanged(LanguageLesson lesson, LanguageLesson? expected)
        => WriteLanguageLesson(lesson, expected, null, compare: true);

    public void SaveLanguageLessonIfUnchanged(LanguageLesson lesson, IReadOnlyList<LanguageLesson> expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        // Snapshot the caller's list before acquiring the inter-window writer lock.
        WriteLanguageLesson(lesson, null, expected.ToArray(), compare: true);
    }

    private static void ValidateLanguageLesson(LanguageLesson lesson)
    {
        ArgumentNullException.ThrowIfNull(lesson);
        if (string.IsNullOrWhiteSpace(lesson.Supplier) || string.IsNullOrWhiteSpace(lesson.Text)
            || lesson.Text.Length > 4000 || string.IsNullOrWhiteSpace(lesson.Understanding) || lesson.Understanding.Length > 4000)
            throw new InvalidDataException("Нужны объяснение и проверенное понимание урока.");
        if (lesson.LessonId != "legacy" && !Guid.TryParseExact(lesson.LessonId, "N", out _)
            && !Guid.TryParseExact(lesson.LessonId, "D", out _))
            throw new InvalidDataException("Повреждён идентификатор урока поставщика.");
    }

    private void WriteLanguageLesson(LanguageLesson lesson, LanguageLesson? expected,
        IReadOnlyList<LanguageLesson>? expectedBundle, bool compare)
    {
        ValidateLanguageLesson(lesson);
        var folder = Path.Combine(_directory, "language-lessons");
        Directory.CreateDirectory(folder);
        // All writers, including the agent dialog, share this lock. Readers see
        // only complete immutable JSON files; an interrupted staging file is ignored.
        using var writeLock = new FileStream(Path.Combine(folder, ".write.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = ReadLanguageLessons(lesson.Supplier);
        if (compare && (expectedBundle is not null ? !current.SequenceEqual(expectedBundle)
            : ReadLanguageLesson(lesson.Supplier) != expected))
            throw new InvalidOperationException("Уроки уже изменены в другом окне. Заново прочитай прайс и проверь сохранённые уроки.");
        // Validate the whole future context before publishing anything. Disabled
        // records stay in the bundle so stale editors cannot revive revoked lessons.
        ComposeLanguageLessons(current.Where(item => item.LessonId != lesson.LessonId).Append(lesson));
        var path = Path.Combine(folder, DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff")
            + "-" + Guid.NewGuid().ToString("N") + ".json");
        var pending = path + ".pending";
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, lesson); stream.Flush(true); }
            File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
    public sealed record ConditionRule(string Supplier, bool Enabled, DateTimeOffset RecordedAt);
    public void TeachDentedTesterRule(string supplier, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(supplier)) throw new InvalidDataException("Нужен поставщик правила.");
        var folder = Path.Combine(_directory, "condition-rules");
        Directory.CreateDirectory(folder);
        using var stream = new FileStream(Path.Combine(folder, DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff") + "-" + Guid.NewGuid().ToString("N") + ".json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, new ConditionRule(supplier, enabled, DateTimeOffset.UtcNow));
        stream.Flush(true);
    }
    public bool HasDentedTesterRule(string supplier)
    {
        var folder = Path.Combine(_directory, "condition-rules");
        if (!Directory.Exists(folder)) return false;
        return Directory.GetFiles(folder, "*.json").Order(StringComparer.Ordinal)
            .Select(path => JsonSerializer.Deserialize<ConditionRule>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Повреждено правило обучения."))
            .LastOrDefault(rule => rule.Supplier == supplier)?.Enabled == true;
    }
    private readonly string _directory;
    public GingerLearning(string? directory = null) => _directory = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BabyAI", "ginger-learning");
    public IReadOnlyList<GingerLearnedPair> Read()
    {
        if (!Directory.Exists(_directory)) return [];
        return Directory.GetFiles(_directory, "*.json").Order(StringComparer.Ordinal)
            .Select(path => JsonSerializer.Deserialize<GingerLearnedPair>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Повреждена запись обучения.")) .ToArray();
    }
    public void Teach(GingerLearnedPair pair)
    {
        if (string.IsNullOrWhiteSpace(pair.Supplier) || string.IsNullOrWhiteSpace(pair.Source)
            || string.IsNullOrWhiteSpace(pair.Candidate) || pair.Reason.Length > 4000)
            throw new InvalidDataException("Для обучения нужна полная пара товаров и поставщик.");
        Directory.CreateDirectory(_directory);
        using var stream = new FileStream(Path.Combine(_directory, DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff")
            + "-" + Guid.NewGuid().ToString("N") + ".json"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, pair); stream.Flush(true);
    }
    public string? AutomaticCandidate(string supplier, string source, IEnumerable<string> candidates)
        => DecideAutomatic(supplier, source, candidates)?.Candidate;
    public AutomaticDecision? DecideAutomatic(string supplier, string source, IEnumerable<string> candidates)
        => AssessAutomatic(supplier, source, candidates).Decision;
    public AutomaticAssessment AssessAutomatic(string supplier, string source, IEnumerable<string> candidates)
    {
        // Check the raw title before punctuation is stripped or old decisions are loaded.
        if (GingerChatItem.SupplierExclusion(source) is { } mark)
            return new(null, $"Строка исключена из сопоставления по метке {mark}.");
        if (GingerTesterLabel.Read(source) is null)
            return new(null, "Метка тестера у поставщика неоднозначна. Проверь исходное название.");
        var list = candidates.ToArray();
        var learned = Read().Where(p => p.Supplier == supplier && p.Source == source).ToArray();
        if (learned.Length > 0)
        {
            var latest = learned[^1];
            if (!latest.AllowAutomatic) return new(null, "Последнее решение пользователя запрещает автоматическое применение этой пары.");
            if (GingerChatItem.IsDeferredMark(latest.Candidate))
                return new(null, "Сохранённый кандидат с пометкой МАРКА исключён из сопоставления.");
            var count = list.Count(c => c == latest.Candidate);
            if (count != 1) return new(null, count == 0 ? "Обученный кандидат отсутствует в текущем списке." : "Обученный кандидат повторяется в текущем списке.");
            if (AttributesOnly(Canonical(source)) || AttributesOnly(Canonical(latest.Candidate)))
                return new(null, "В сохранённой паре есть строка без названия товара. Проверь пару вручную.");
            if (TesterVeto(latest.Candidate, list) is { } learnedReason)
                return new(null, learnedReason);
            return new(new(latest.Candidate, "learned_pair", "Подтверждённая точная пара этого поставщика. Объяснение пользователя: " + latest.Reason), "Применена обученная пара.");
        }
        // Exact token identity only. Similarity scores, variant research and guessed aliases never authorize input.
        var key = Canonical(source);
        var conditionApplied = false;
        if (HasDentedTesterRule(supplier) && Regex.IsMatch(key, @"\bнемного подмят\b"))
        {
            if (!GingerTesterLabel.ConfirmedDentedCondition(source))
                return new(null, "Уточни пометку «немного подмят» у поставщика. Статус тестера не подтверждён.");
            conditionApplied = true;
            key = Regex.Replace(key, @"\bнемного подмят\b", "");
            key = Regex.Replace(key, @"\s+", " ").Trim();
            if (!Regex.IsMatch(key, @"\btester\b")) key += " tester";
        }
        if (!HasSingleVolume(source) || !Regex.IsMatch(key, Concentration))
            return new(null, "В исходном названии не удалось подтвердить объём и концентрацию.");
        if (AttributesOnly(key))
            return new(null, "Указаны только характеристики товара. Проверь полное название аромата.");
        var vial = Regex.IsMatch(key, Volume + @".*" + VialWord);
        if (vial && !HasExplicitVialLabel(source))
            return new(null, "Не удалось подтвердить, что обозначение у поставщика относится к упаковке «пробирка».");
        // Count aliases together before accepting even a literal hit. Keep the
        // original candidate for the writer and check punctuation on both sides.
        string ComparisonKey(string value) => vial ? Regex.Replace(value, VialWord, "пробирка") : value;
        var expected = ComparisonKey(key);
        var keys = new HashSet<string>(StringComparer.Ordinal) { expected };
        // The supplier can explain an abbreviation, not nominate an arbitrary
        // product. The complete remaining key and all vetoes still have to agree.
        // Count rivals across all spellings before accepting even a literal hit.
        var gender = !conditionApplied && source.Contains('(')
            ? GingerSupplierGender.Read(source, ComposeLanguageLessons(ReadLanguageLessons(supplier))) : null;
        if (gender is not null)
        {
            keys.Add(ComparisonKey(Canonical(gender.Replace(source, gender.Label))));
            if (gender.Code is "m" or "l")
                keys.Add(ComparisonKey(Canonical(gender.Replace(source, gender.Code == "m" ? "мужской" : "женский"))));
            if (gender.Code == "u")
            {
                keys.Add(ComparisonKey(Canonical(gender.Replace(source, "unisex"))));
                if (gender.MayOmit) keys.Add(ComparisonKey(Canonical(gender.Replace(source, ""))));
            }
        }
        var equal = list.Where(c => keys.Contains(ComparisonKey(Canonical(c)))).ToArray();
        if (equal.Length == 0) return new(null, list.Length == 0 ? "Список кандидатов пуст." :
            "Нет единственного строгого совпадения. Название для сравнения: «" + key + "». Кандидаты: " +
            string.Join("; ", list.Select(c => "«" + Canonical(c) + "»")) + ". Оставшиеся различия обозначений и порядка слов требуют проверки.");
        if (equal.Length > 1) return new(null, "В списке несколько кандидатов с одинаковыми признаками.");
        if (GingerChatItem.IsDeferredMark(equal[0])) return new(null, "Кандидат с пометкой МАРКА исключён из сопоставления.");
        var translated = gender is not null && ComparisonKey(Canonical(equal[0])) != expected;
        if (translated && !gender!.Compatible(equal[0]))
            return new(null, "Обозначение пола в каталоге не подтверждено уроком поставщика.");
        if (TesterVeto(equal[0], list) is { } reason)
            return new(null, reason);
        if (!HasSingleVolume(equal[0]))
            return new(null, "У кандидата не удалось подтвердить один точный объём.");
        if (vial && !HasExplicitVialLabel(equal[0]))
            return new(null, "У кандидата неоднозначное обозначение упаковки «пробирка».");
        if (translated)
            return new(new(equal[0], "supplier_gender_identity",
                $"По действующему уроку поставщика ({gender!.Code.ToUpperInvariant()}) означает «{gender.Label}». " +
                (gender.MayOmit ? "По уроку унисекс в каталоге может быть без метки. " : "") +
                "Остальные признаки совпали полностью. Кандидат один."), "Совпадение с учётом обозначения пола.");
        return new(new(equal[0], conditionApplied ? "dented_tester_rule" : "exact_identity",
            conditionApplied ? "Включённое правило этого поставщика: немного подмят → тестер. Остальные признаки совпали; кандидат единственный."
                : vial ? "У обоих товаров указана пробирка (tube, vial или «пробирка»). Метку тестера проверил отдельно. Остальные признаки совпали, кандидат один."
                : "Все признаки названия совпали с учётом обозначений и соседнего порядка концентрации/объёма и написания линейки Moschino Cheap And Chic; кандидат единственный."), "Найдено единственное строгое совпадение.");
    }

    private static bool HasSingleVolume(string title) =>
        GingerBottleMeasure.Read(title.Normalize(System.Text.NormalizationForm.FormKC), allowLitres: false) is not null;

    private static bool HasExplicitVialLabel(string title)
    {
        var text = NormalizeAttributes(title);
        // Only a standalone packaging suffix after a single dose. A word in
        // the name, an alternative, negation or question is not a label.
        if (Regex.Matches(text, VialWord).Count != 1 || Regex.Matches(text, Volume).Count != 1 ||
            Regex.Matches(text, Concentration).Count != 1 ||
            Regex.IsMatch(text, @"[?+/×]|\b(?:не|без|нет|или|not|non|no|without|or)\b"))
            return false;
        var suffix = Regex.Match(text, Concentration + @"\s+" + Volume + @"\s+(?:" + VialWord + @"|\(\s*" +
            VialWord + @"\s*\))(?:\s+(?:tester|\(\s*tester\s*\)))?\s*$");
        // Packaging and attributes alone cannot identify a fragrance.
        return suffix.Success && Regex.IsMatch(text[..suffix.Index], @"\b(?!tester\b)\p{L}{2,}");
    }
}

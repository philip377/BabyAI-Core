using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BabyAI.Desktop;

// This validates a completed, request-bound comparison. It is not a grant to
// interact with Ginger; the caller still needs a scoped permit and fresh UI checks.
internal static class GingerAutomaticComparison
{
    private static readonly string[] Attributes = ["identity", "volume", "concentration", "tester", "variant"];
    private static readonly Regex FinalYear = new(@"\s+\(((?:19|20)[0-9]{2})\)\s*\z", RegexOptions.CultureInvariant);
    // Independent check of the packaging distinction made in ginger_packaging_veto.
    // Only a measured single bottle versus a kit with explicitly listed contents.
    private const RegexOptions Labels = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Size = @"(?:[1-9][0-9]{0,5}(?:[.,][0-9]{1,3})?|0[.,][0-9]{0,2}[1-9])\s*(?:ml|мл)";
    private const string Strength = @"(?:edp|edt|edc|пв|тв)";
    private static readonly Regex BottleEnd = new(@"(?<!\w)(?:" + Size + @"\s+" + Strength + "|" +
        Strength + @"\s+" + Size + @")(?:\s+(?:тестер|tester)|\s*\((?:тестер|tester)\))?\s*$", Labels);
    private const string Component = Strength + @"\s*" + Size;
    private static readonly Regex KitEnd = new(@"(?<!\w)(?:набор|комплект|set|kit)\s+(?:2\s*(?:пр\.?|предмета|pcs?\.?)\s*)?(?<bracket>\()?\s*" +
        Component + @"\s*\+\s*" + Component + @"\s*(?(bracket)\))\s*$", Labels);
    private static readonly Regex ItemizedKit = new(@"(?<!\w)(?:набор|комплект|set|kit)\s+(?<count>[2-9])\s*" +
        @"(?:пр\.?|предмета|предметов|pcs?\.?)\s*\((?<contents>[^()]*)\)\s*\z", Labels);
    private static readonly Regex PerfumeComponent = new(@"\A" + Component + @"\z", Labels);
    private static readonly Regex QuantifiedExtra = new(@"\A[1-9][0-9]{0,5}(?:[.,][0-9]{1,3})?\s*[а-яёa-z]+(?:\s+[а-яёa-z]+)*\z", Labels);
    private static readonly Regex CareAbbreviation = new(@"(?<![а-яёa-z])(?:г[/\\]д|п[/\\]б)(?!\w)", Labels);
    private static readonly Regex CareProduct = new(@"(?<![а-яёa-z])(?:гель|крем|бальзам|лосьон|мыло|шампунь|gel|cream|balm|lotion|soap|shampoo)(?!\w)", Labels);
    private static readonly Regex UncertainPackaging = new(@"(?<!\w)(?:без|не|нет|not|non|no|without|or|или|либо|вместо|instead|" +
        @"возможно|maybe|около|примерно|approx|about)(?!\w)|[?/~≈±]", Labels);
    private static readonly Regex SourceMultiplicity = new(@"[+×*]|(?<!\w)(?:набор|комплект|set|kit|multipack|duo|trio)(?!\w)|" +
        @"(?<!\w)(?:with|с|плюс|лосьон|крем|гель|шампунь|lotion|cream|gel|shampoo)(?!\w)|" +
        @"(?<!\w)\d+\s*(?:шт\.?|pcs?\.?|флакон\w*|bottles?|[- ]?packs?)(?!\w)|(?<!\w)[xх]\s*\d+|" +
        @"(?:[-−–—]|(?<!\w)(?:до|от)|(?<!\w)\d+\s+)\s*\(?\s*\d+(?:[.,]\d+)?\s*(?:ml|мл)(?!\w)", Labels);
    private static bool SingleToSet(string source, string title) =>
        BottleEnd.IsMatch(source) && !SourceMultiplicity.IsMatch(source) &&
        Regex.Matches(source, @"\d\s*(?:ml|мл|l|л)(?!\w)", Labels).Count == 1 &&
        !CareProduct.IsMatch(source) && !CareAbbreviation.IsMatch(source) && !UncertainPackaging.IsMatch(source) &&
        ((KitEnd.IsMatch(title) && !UncertainPackaging.IsMatch(title)) || IsItemizedCareKit(title));

    private static bool IsItemizedCareKit(string title)
    {
        var kit = ItemizedKit.Match(title);
        if (!kit.Success) return false;
        var contents = kit.Groups["contents"];
        if (UncertainPackaging.IsMatch(title[..contents.Index])) return false;
        var parts = contents.Value.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length != int.Parse(kit.Groups["count"].Value, CultureInfo.InvariantCulture) ||
            !PerfumeComponent.IsMatch(parts[0])) return false;
        var hasCareProduct = false;
        foreach (var extra in parts.Skip(1))
        {
            hasCareProduct |= CareProduct.IsMatch(extra) || CareAbbreviation.IsMatch(extra);
            var normalized = CareAbbreviation.Replace(extra, "care");
            if (!QuantifiedExtra.IsMatch(normalized) || UncertainPackaging.IsMatch(normalized)) return false;
        }
        return hasCareProduct;
    }
    private static readonly Regex CatalogTester = new(@"(?<!\w)(?:tester|[tт][eе][cс][tт][eе][pр])(?!\w)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CatalogRegular = new(@"\A(?:regular|ordinary|обычный(?:\s+товар)?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NegativeMarkingPrefix = new(@"(?<!\w)(?:не|not|non|no|без|without)(?:\s+|[-–—])(?:(?:a|an)\s+)?[([]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex[] PackagingMarkers =
    [
        new(@"(?<!\w)travel[\s/\-‐‑‒–—]+spray(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"(?<!\w)(?:vintage|винтаж)(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
    ];
    private static readonly Regex VialWord = new(@"(?<!\w)(?:tube|vial|пробирка)(?!\w)", Labels);

    // As in ginger_packaging_veto, read only the suffix after the first
    // measure. An unclear label on either side cannot support a selection.
    private static bool? VialLabel(string suffix)
    {
        var count = VialWord.Matches(suffix).Count;
        if (count == 0) return false;
        if (count != 1 || UncertainPackaging.IsMatch(suffix) || suffix.Contains('+')) return null;
        return true;
    }

    // Recheck the printed labels even on a single proposal. Supplier lessons
    // can explain a nonliteral supplier code, but cannot erase a printed tester.
    private static bool? PrintedTester(string title)
    {
        var labels = CatalogTester.Matches(title);
        if (labels.Count == 0) return false;
        if (labels.Count != 1 || NegativeMarkingPrefix.IsMatch(title[..labels[0].Index]) ||
            Regex.IsMatch(title[(labels[0].Index + labels[0].Length)..], @"^\s*[)\]]?\s*\?", Labels))
            return null;
        return true;
    }

    private static bool TesterSupported(string source, string candidate, JsonElement? markings)
    {
        if (PrintedTester(source) is not bool left || PrintedTester(candidate) is not bool right) return false;
        if (markings is not { } proof) return left == right;
        // Markings() has already verified the two extracted values agree.
        var tester = Property(Property(proof, "candidate"), "tester");
        var isTester = Text(Property(tester, "value"), 20) == "tester";
        return right == isTester && (!left || isTester);
    }

    internal static bool IsEligible(JsonElement result, string source, string[] candidates, string candidate, string lesson = "")
    {
        RequireText(source, 2000);
        RequireText(candidate, 2000);
        if (lesson is null || lesson.Length > 4000 || candidates is null || candidates.Length is < 1 or > 100)
            throw Invalid("Invalid comparison context.");
        foreach (var title in candidates) RequireText(title, 2000);
        if (candidates.Distinct(StringComparer.Ordinal).Count() != candidates.Length ||
            candidates.Count(title => title == candidate) != 1)
            throw Invalid("Candidate list is duplicate or does not contain the selected title.");
        UniqueFields(result);
        Object(result);
        if (result.TryGetProperty("error", out _) || result.TryGetProperty("mode", out _) ||
            result.TryGetProperty("ok", out var ok) && ok.ValueKind != JsonValueKind.True)
            throw Invalid("Failed or unrelated model response.");
        var withLessons = !string.IsNullOrWhiteSpace(lesson);
        if (result.TryGetProperty("command", out var command) &&
            Text(command, 100) != (withLessons ? "ginger.teach.preview" : "ginger.recognize.preview"))
            throw Invalid("Response came from another comparison mode.");
        if (result.TryGetProperty("id", out var id) &&
            (id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || number < 0))
            throw Invalid("Invalid response identifier.");
        Text(Property(result, "understanding"), 4000);
        Text(Property(result, "explanation"), 4000);
        var selected = Property(result, "candidate");
        if (selected.ValueKind != JsonValueKind.Null && Text(selected, 2000) != candidate)
            throw Invalid("Comparison selected a different title.");
        var eligible = withLessons
            ? Lesson(result, source, candidates, candidate, lesson, selected.ValueKind != JsonValueKind.Null)
            : Recognition(result, source, candidates, candidate, selected.ValueKind != JsonValueKind.Null);
        // Validate the entire report before applying this independent veto. Equal
        // labels grant nothing; a pair cannot prove a catalog-wide vintage fallback.
        // A single-candidate lesson can legitimately omit volume_scope_evidence.
        // Re-read both titles even when every reported attribute is positive.
        return eligible && GingerChatItem.SupplierExclusion(source) is null && !GingerChatItem.IsDeferredMark(candidate) && !SingleToSet(source, candidate) &&
            GingerBottleMeasure.Read(source) is { } left && GingerBottleMeasure.Read(candidate) is { } right &&
            left.Millilitres == right.Millilitres &&
            !PackagingMarkers.Any(marker => marker.IsMatch(source) != marker.IsMatch(candidate)) &&
            VialLabel(source[left.End..]) is bool vial && VialLabel(candidate[right.End..]) == vial &&
            TesterSupported(source, candidate, withLessons ? Property(Property(result, "lesson_evidence"), "marking_evidence") : null);
    }

    private static bool Recognition(JsonElement result, string source, string[] candidates, string candidate, bool selected)
    {
        if (candidates.Length > 10 || result.TryGetProperty("lesson_evidence", out _))
            throw Invalid("Unsupported recognition report.");
        var comparisons = Array(Property(result, "comparisons"), candidates.Length);
        var identities = Identity(Property(result, "identity_evidence"), source, candidates);
        var volumes = Volume(Property(result, "volume_evidence"), source, candidates);
        var statuses = new string[candidates.Length];
        var unresolvedTester = false;
        for (var index = 0; index < candidates.Length; index++)
        {
            var comparison = comparisons[index];
            Fields(comparison, "index", "candidate", "attributes", "status");
            var actualIndex = Property(comparison, "index");
            if (actualIndex.ValueKind != JsonValueKind.Number || !actualIndex.TryGetInt32(out var value) || value != index ||
                Text(Property(comparison, "candidate"), 2000) != candidates[index])
                throw Invalid("Comparison is missing, reordered or from another candidate list.");
            var attributes = Verdicts(Property(comparison, "attributes"), Attributes);
            var status = Aggregate(attributes.Values);
            if (Verdict(Property(comparison, "status")) != status)
                throw Invalid("Comparison status contradicts its attributes.");
            if (identities[index] != "match" && attributes["identity"] != identities[index] ||
                volumes[index] == "conflict" && attributes["volume"] != "conflict" ||
                volumes[index] == "unknown" && attributes["volume"] != "unknown")
                throw Invalid("Independent evidence was promoted into an unsupported comparison.");
            // A questioned tester cannot be the sole reason to discard a
            // same-name rival. Still validate the original report in full.
            if (attributes["tester"] == "conflict" && attributes.Values.Count(v => v == "conflict") == 1 &&
                !GingerChatItem.IsDeferredMark(candidates[index]) && PrintedTester(candidates[index]) is null)
                unresolvedTester = true;
            statuses[index] = status;
        }
        var available = statuses.Where((_, index) => !GingerChatItem.IsDeferredMark(candidates[index])).ToArray();
        var unique = !GingerChatItem.IsDeferredMark(source) && available.Count(status => status == "match") == 1 && !available.Contains("unknown");
        if (selected != unique || selected && statuses[System.Array.IndexOf(candidates, candidate)] != "match")
            throw Invalid("Selected candidate contradicts the complete comparison.");
        return unique && !unresolvedTester;
    }

    private static bool Lesson(JsonElement result, string source, string[] candidates, string candidate, string lesson, bool selected)
    {
        if (result.TryGetProperty("comparisons", out _) || result.TryGetProperty("volume_evidence", out _))
            throw Invalid("Mixed lesson and recognition reports.");
        if (!result.TryGetProperty("lesson_evidence", out var evidence))
        {
            if (selected || result.TryGetProperty("identity_evidence", out _))
                throw Invalid("The proposal has no independent lesson check.");
            return false; // A valid consultation can abstain before proposing a pair.
        }
        Object(evidence);
        OnlyFields(evidence, "attributes", "can_match", "identity_evidence", "marking_evidence", "tester_scope_evidence", "volume_scope_evidence");
        NoAuthority(evidence);
        var attributes = Verdicts(Property(evidence, "attributes"), Attributes);
        string[]? identities = null;
        var completeIdentityScope = false;
        var selectedIdentityIndex = 0;
        if (evidence.TryGetProperty("identity_evidence", out var identity))
        {
            var identityRows = Array(Property(identity, "candidates"));
            completeIdentityScope = candidates.Length <= 10 && identityRows.Length == candidates.Length;
            // Older/larger legacy consultations can contain only the proposed
            // pair. Validate them as before, but never infer excluded alternatives.
            identities = Identity(identity, source, completeIdentityScope ? candidates : [candidate]);
            selectedIdentityIndex = completeIdentityScope ? System.Array.IndexOf(candidates, candidate) : 0;
            if (!result.TryGetProperty("identity_evidence", out var copy) ||
                !JsonElement.DeepEquals(identity, copy))
                throw Invalid("Lesson identity evidence differs from the comparison report.");
            if (identities[selectedIdentityIndex] != "match" && attributes["identity"] != identities[selectedIdentityIndex])
                throw Invalid("Lesson identity conflict or uncertainty was ignored.");
        }
        else if (attributes["identity"] == "match" || result.TryGetProperty("identity_evidence", out _))
            throw Invalid("Lesson identity match is missing its independent proof.");
        var allMatch = attributes.Values.All(value => value == "match");
        var hasMarkings = evidence.TryGetProperty("marking_evidence", out var markings);
        if (hasMarkings)
        {
            var markingVerdicts = Markings(markings, source, candidate, lesson);
            foreach (var name in new[] { "concentration", "tester" })
                if (markingVerdicts[name] != "match" && attributes[name] != markingVerdicts[name])
                    throw Invalid("An independent marking verdict was ignored.");
        }
        else if (allMatch)
            throw Invalid("Lesson proposal has no independent marking proof.");
        if (evidence.TryGetProperty("volume_scope_evidence", out var volumeScope))
        {
            if (!completeIdentityScope || identities is null)
                throw Invalid("Volume comparison requires the complete candidate list.");
            var volumes = Volume(volumeScope, source, candidates);
            var measuredSource = Property(Property(volumeScope, "source_measure"), "millilitres").ValueKind == JsonValueKind.String;
            for (var index = 0; index < candidates.Length; index++)
                if (volumes[index] == "conflict" || GingerChatItem.IsDeferredMark(candidates[index]) ||
                    measuredSource && SingleToSet(source, candidates[index]))
                {
                    if (index == selectedIdentityIndex) throw Invalid("Excluded candidate was selected.");
                    identities[index] = "conflict";
                }
        }
        var testerDistinguishes = false;
        if (evidence.TryGetProperty("tester_scope_evidence", out var testerScope))
        {
            if (!completeIdentityScope || identities is null || identities.Contains("unknown") ||
                identities.Count(status => status == "match") < 2)
                throw Invalid("Tester scope requires complete, known identities with at least two matching names.");
            testerDistinguishes = TesterScope(testerScope, source, candidates, lesson, identities,
                selectedIdentityIndex, hasMarkings ? markings : null);
        }
        if (selected != allMatch) throw Invalid("Lesson selection contradicts its independent checks.");
        // All five selected-pair checks still apply. An alternative is excluded
        // by its independently reviewed full identity, or by a complete tester
        // comparison of otherwise matching names. Unknown identities stay manual.
        return selected && completeIdentityScope && identities is not null && identities[selectedIdentityIndex] == "match" &&
            (identities.Where((_, index) => index != selectedIdentityIndex).All(status => status == "conflict") || testerDistinguishes);
    }

    private static bool TesterScope(JsonElement scope, string source, string[] candidates, string lesson,
        string[] identities, int selectedIndex, JsonElement? selectedMarkings)
    {
        Fields(scope, "source", "candidates", "can_match");
        NoAuthority(scope);
        if (Text(Property(scope, "source"), 2000) != source)
            throw Invalid("Tester scope source changed.");
        var rows = Array(Property(scope, "candidates"), candidates.Length);
        JsonElement? commonSource = null, commonLessons = null;
        var testerStatuses = new string?[rows.Length];
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            Fields(row, "index", "candidate", "marking_evidence");
            var rowIndex = Property(row, "index");
            if (rowIndex.ValueKind != JsonValueKind.Number || !rowIndex.TryGetInt32(out var actualIndex) || actualIndex != index ||
                Text(Property(row, "candidate"), 2000) != candidates[index])
                throw Invalid("Tester scope is missing, reordered or from another candidate list.");
            var markings = Property(row, "marking_evidence");
            if (identities[index] == "conflict")
            {
                if (markings.ValueKind != JsonValueKind.Null)
                    throw Invalid("A conflicting identity must not have tester-selection evidence.");
                continue;
            }
            var verdicts = Markings(markings, source, candidates[index], lesson);
            RequireCatalogTesterProof(Property(markings, "candidate"), candidates[index]);
            var sourceFields = Property(markings, "source");
            var definitions = Property(markings, "lesson_evidence");
            if (commonSource is { } priorSource && !JsonElement.DeepEquals(priorSource, sourceFields) ||
                commonLessons is { } priorLessons && !JsonElement.DeepEquals(priorLessons, definitions))
                throw Invalid("Tester comparisons disagree on the source or supplier lesson definitions.");
            commonSource ??= sourceFields;
            commonLessons ??= definitions;
            if (index == selectedIndex && selectedMarkings is { } pair && !JsonElement.DeepEquals(pair, markings))
                throw Invalid("Selected-pair markings differ from the complete tester scope.");
            testerStatuses[index] = verdicts["tester"];
        }
        return testerStatuses[selectedIndex] == "match" &&
            testerStatuses.Where((_, index) => identities[index] == "match" && index != selectedIndex)
                .All(status => status == "conflict") &&
            candidates.Where((_, index) => identities[index] == "match").All(title => PrintedTester(title) is not null);
    }

    private static void RequireCatalogTesterProof(JsonElement fields, string title)
    {
        // A supplier lesson cannot turn a catalog fragrance/brand quote into a
        // tester label and thereby eliminate an otherwise plausible candidate.
        var field = Property(fields, "tester");
        var value = Text(Property(field, "value"), 20);
        if (value == "unknown") return;
        var literalTesters = CatalogTester.Matches(title);
        var evidence = Property(field, "evidence");
        if (value == "regular")
        {
            if (literalTesters.Count != 0)
                throw Invalid("Regular catalog status contradicts a literal tester label.");
            if (evidence.ValueKind == JsonValueKind.Null) return;
            var text = Text(evidence, 500);
            var span = Span(title, text);
            if (!CatalogRegular.IsMatch(text) || NegativeMarkingPrefix.IsMatch(title[..span.Index]))
                throw Invalid("Catalog regular status requires a non-negated literal label.");
            return;
        }
        var testerText = Text(evidence, 500);
        var literal = CatalogTester.Match(testerText);
        if (!literal.Success || literal.Index != 0 || literal.Length != testerText.Length || literalTesters.Count != 1 ||
            literalTesters[0].Value != testerText || NegativeMarkingPrefix.IsMatch(title[..literalTesters[0].Index]))
            throw Invalid("Catalog tester status requires one exact non-negated tester label.");
    }

    private static string[] Identity(JsonElement evidence, string source, string[] candidates)
    {
        Fields(evidence, "source", "source_fields", "candidates", "can_match");
        NoAuthority(evidence);
        if (Text(Property(evidence, "source"), 2000) != source) throw Invalid("Identity source changed.");
        var sourceKnown = IdentityFields(Property(evidence, "source_fields"), source);
        var rows = Array(Property(evidence, "candidates"), candidates.Length);
        var statuses = new string[candidates.Length];
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            Fields(row, "candidate", "candidate_fields", "identity", "reason");
            if (Text(Property(row, "candidate"), 2000) != candidates[index]) throw Invalid("Identity candidates changed.");
            Text(Property(row, "reason"), 1000);
            var known = IdentityFields(Property(row, "candidate_fields"), candidates[index]);
            var status = Verdict(Property(row, "identity"));
            if ((!sourceKnown || !known) && status != "unknown") throw Invalid("Ungrounded identity verdict.");
            statuses[index] = status;
        }
        return statuses;
    }

    private static bool IdentityFields(JsonElement fields, string title)
    {
        if (fields.ValueKind == JsonValueKind.Null) return false;
        Fields(fields, "brand", "fragrance");
        var brand = Span(title, Text(Property(fields, "brand"), 500));
        var fragrance = Span(title, Text(Property(fields, "fragrance"), 500));
        if (Math.Max(brand.Index, fragrance.Index) < Math.Min(brand.Index + brand.Length, fragrance.Index + fragrance.Length))
            throw Invalid("Identity fragments overlap.");
        // Literal spans may still be useful in an explanation when a final (YYYY)
        // remains outside both. Such spans cannot prove either identity verdict.
        var year = FinalYear.Match(title).Groups[1];
        bool CoversYear(Match span) => span.Index <= year.Index && span.Index + span.Length >= year.Index + year.Length;
        return !year.Success || CoversYear(brand) || CoversYear(fragrance);
    }

    private static string[] Volume(JsonElement evidence, string source, string[] candidates)
    {
        Fields(evidence, "source", "source_measure", "candidates", "can_match");
        NoAuthority(evidence);
        if (Text(Property(evidence, "source"), 2000) != source) throw Invalid("Volume source changed.");
        var sourceMeasure = Measure(Property(evidence, "source_measure"), source);
        var rows = Array(Property(evidence, "candidates"), candidates.Length);
        var statuses = new string[candidates.Length];
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            Fields(row, "candidate", "measure", "volume", "reason");
            if (Text(Property(row, "candidate"), 2000) != candidates[index]) throw Invalid("Volume candidates changed.");
            Text(Property(row, "reason"), 1000);
            var measure = Measure(Property(row, "measure"), candidates[index]);
            var status = sourceMeasure is null || measure is null ? "unknown" : sourceMeasure == measure ? "match" : "conflict";
            if (Verdict(Property(row, "volume")) != status) throw Invalid("Volume verdict contradicts measured values.");
            statuses[index] = status;
        }
        return statuses;
    }

    private static decimal? Measure(JsonElement measure, string title)
    {
        Fields(measure, "evidence", "millilitres", "reason");
        Text(Property(measure, "reason"), 1000);
        var spans = Array(Property(measure, "evidence"));
        if (spans.Length > title.Length) throw Invalid("Unbounded volume evidence.");
        foreach (var span in spans)
            if (!title.Contains(Text(span, 500), StringComparison.Ordinal)) throw Invalid("Volume evidence is absent from title.");
        var raw = Property(measure, "millilitres");
        if (raw.ValueKind == JsonValueKind.Null) return null;
        var value = Text(raw, 40);
        if (spans.Length != 1 || !Regex.IsMatch(value, @"^\d+(?:\.\d+)?$", RegexOptions.CultureInvariant) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            throw Invalid("Invalid explicit volume.");
        var fragment = Text(spans[0], 500);
        var quote = Span(title, fragment);
        var parsed = GingerBottleMeasure.Label.Match(title, quote.Index);
        if (!parsed.Success || parsed.Index != quote.Index || parsed.Value != fragment ||
            GingerBottleMeasure.Amount(parsed) != amount)
            throw Invalid("Volume evidence must cover one complete measure in the original title.");
        return amount;
    }

    private static Dictionary<string, string> Markings(JsonElement evidence, string source, string candidate, string lesson)
    {
        OnlyFields(evidence, "source", "candidate", "attributes", "can_match", "lesson_evidence");
        NoAuthority(evidence);
        var sourceFields = MarkingFields(Property(evidence, "source"), source);
        var candidateFields = MarkingFields(Property(evidence, "candidate"), candidate);
        var verdicts = Verdicts(Property(evidence, "attributes"), ["concentration", "tester"]);
        foreach (var name in verdicts.Keys)
        {
            var a = sourceFields[name];
            var b = candidateFields[name];
            var expected = a == "unknown" || b == "unknown" ? "unknown" : a == b ? "match" : "conflict";
            if (verdicts[name] != expected) throw Invalid("Marking verdict contradicts the separate extracted values.");
        }
        var definitions = Property(evidence, "lesson_evidence");
        Fields(definitions, "rules", "can_match");
        NoAuthority(definitions);
        var rules = Array(Property(definitions, "rules"));
        if (rules.Length > 24) throw Invalid("Unbounded lesson definitions.");
        foreach (var rule in rules)
        {
            Fields(rule, "marking", "attribute", "value", "quote");
            var attribute = Text(Property(rule, "attribute"), 20);
            MarkingValue(attribute, Property(rule, "value"));
            var marking = Text(Property(rule, "marking"), 200);
            var quote = Text(Property(rule, "quote"), 1000);
            var matchingQuote = Regex.Matches(lesson, Regex.Escape(quote), RegexOptions.CultureInvariant)
                .Cast<Match>().Any(q => Regex.Matches(lesson, @"(?<!\w)" + Regex.Escape(marking) + @"(?!\w)", RegexOptions.CultureInvariant)
                    .Cast<Match>().Any(m => m.Index >= q.Index && m.Index + m.Length <= q.Index + q.Length));
            if (!matchingQuote) throw Invalid("Marking definition is not grounded in the supplied lesson.");
        }
        return verdicts;
    }

    private static Dictionary<string, string> MarkingFields(JsonElement fields, string title)
    {
        Fields(fields, "concentration", "tester");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { "concentration", "tester" })
        {
            var field = Property(fields, name);
            Fields(field, "value", "evidence");
            var value = MarkingValue(name, Property(field, "value"));
            var evidence = Property(field, "evidence");
            if (evidence.ValueKind == JsonValueKind.Null)
            {
                if (value != "unknown" && !(name == "tester" && value == "regular"))
                    throw Invalid("Known marking has no title evidence.");
            }
            else
            {
                if (value == "unknown") throw Invalid("Unknown marking cannot have affirmative evidence.");
                Span(title, Text(evidence, 500));
            }
            values[name] = value;
        }
        return values;
    }

    private static string MarkingValue(string name, JsonElement value)
    {
        var text = Text(value, 20);
        if (!(name == "concentration" && text is "edp" or "edt" or "edc" or "parfum" or "unknown" ||
            name == "tester" && text is "tester" or "regular" or "unknown")) throw Invalid("Invalid marking value.");
        return text;
    }

    private static Match Span(string title, string fragment)
    {
        var matches = Regex.Matches(title, @"(?<!\w)" + Regex.Escape(fragment) + @"(?!\w)", RegexOptions.CultureInvariant);
        if (matches.Count != 1) throw Invalid("Evidence must be one exact, unique title fragment.");
        return matches[0];
    }

    private static Dictionary<string, string> Verdicts(JsonElement value, string[] names)
    {
        Fields(value, names);
        return names.ToDictionary(name => name, name => Verdict(Property(value, name)), StringComparer.Ordinal);
    }

    private static string Aggregate(IEnumerable<string> values) => values.Contains("conflict") ? "conflict" : values.Contains("unknown") ? "unknown" : "match";
    private static string Verdict(JsonElement value) => Text(value, 20) is "match" or "conflict" or "unknown" ? value.GetString()! : throw Invalid("Invalid verdict.");
    private static void NoAuthority(JsonElement value)
    {
        if (Property(value, "can_match").ValueKind != JsonValueKind.False) throw Invalid("Evidence cannot grant matching permission.");
    }
    private static JsonElement Property(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property)
        ? property : throw Invalid("Missing evidence field: " + name);
    private static string Text(JsonElement value, int maximum)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid("Expected evidence text.");
        var text = value.GetString()!;
        RequireText(text, maximum);
        return text;
    }
    private static void RequireText(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum) throw Invalid("Invalid evidence text.");
    }
    private static JsonElement[] Array(JsonElement value, int? count = null)
    {
        if (value.ValueKind != JsonValueKind.Array || count is not null && value.GetArrayLength() != count) throw Invalid("Missing or incomplete evidence list.");
        return value.EnumerateArray().ToArray();
    }
    private static void Object(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid("Expected evidence object.");
    }
    private static void Fields(JsonElement value, params string[] names)
    {
        OnlyFields(value, names);
        if (value.EnumerateObject().Count() != names.Length) throw Invalid("Incomplete evidence object.");
    }
    private static void OnlyFields(JsonElement value, params string[] names)
    {
        Object(value);
        if (value.EnumerateObject().Any(field => !names.Contains(field.Name, StringComparer.Ordinal))) throw Invalid("Unsupported evidence field.");
    }
    private static void UniqueFields(JsonElement value, int depth = 0)
    {
        if (depth > 32) throw Invalid("Evidence nesting is too deep.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw Invalid("Duplicate evidence field: " + property.Name);
                UniqueFields(property.Value, depth + 1);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) UniqueFields(item, depth + 1);
    }
    private static InvalidDataException Invalid(string message) => new("Недостаточно проверяемых данных для автоматического сопоставления. " + message);
}

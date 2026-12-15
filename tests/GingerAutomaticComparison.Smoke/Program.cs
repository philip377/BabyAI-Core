using System.Text.Json;
using System.Text.Json.Nodes;
using BabyAI.Desktop;

const string Source = "Acme Bloom EDP 50ml";
const string Candidate = "Acme BLOOM edp 50ml";
const string Alternative = "Acme BLOOM NIGHT edp 50ml";
const string Lesson = "Регистр не меняет название аромата.";
string[] Candidates = [Candidate, Alternative];
var checks = 0;

JsonObject Attributes(string identity = "match", string volume = "match", string concentration = "match", string tester = "match", string variant = "match") =>
    new() { ["identity"] = identity, ["volume"] = volume, ["concentration"] = concentration, ["tester"] = tester, ["variant"] = variant };
JsonObject Identity(string source, params string[] titles) => new()
{
    ["source"] = source,
    ["source_fields"] = new JsonObject { ["brand"] = "Acme", ["fragrance"] = "Bloom" },
    ["can_match"] = false,
    ["candidates"] = new JsonArray(titles.Select(title => (JsonNode)new JsonObject
    {
        ["candidate"] = title,
        ["candidate_fields"] = new JsonObject { ["brand"] = "Acme", ["fragrance"] = title == Alternative ? "BLOOM NIGHT" : "BLOOM" },
        ["identity"] = title == Alternative ? "conflict" : "match", ["reason"] = "Проверено полное название."
    }).ToArray())
};
JsonObject Measure(string amount = "50", string fragment = "50ml") => new()
{
    ["evidence"] = new JsonArray(fragment), ["millilitres"] = amount, ["reason"] = "Один явный объём."
};
JsonObject Recognition() => new()
{
    ["ok"] = true, ["command"] = "ginger.recognize.preview", ["id"] = 1,
    ["candidate"] = Candidate, ["understanding"] = "Каждый кандидат проверен.", ["explanation"] = "Найден один соответствующий кандидат.",
    ["comparisons"] = new JsonArray(
        new JsonObject { ["index"] = 0, ["candidate"] = Candidate, ["attributes"] = Attributes(), ["status"] = "match" },
        new JsonObject { ["index"] = 1, ["candidate"] = Alternative, ["attributes"] = Attributes(identity: "conflict"), ["status"] = "conflict" }),
    ["identity_evidence"] = Identity(Source, Candidates),
    ["volume_evidence"] = new JsonObject
    {
        ["source"] = Source, ["source_measure"] = Measure(), ["can_match"] = false,
        ["candidates"] = new JsonArray(Candidates.Select(title => (JsonNode)new JsonObject
        {
            ["candidate"] = title, ["measure"] = Measure(), ["volume"] = "match", ["reason"] = "Объёмы совпадают."
        }).ToArray())
    }
};
JsonObject MarkingFields(string concentration = "EDP") => new()
{
    ["concentration"] = new JsonObject { ["value"] = "edp", ["evidence"] = concentration },
    ["tester"] = new JsonObject { ["value"] = "regular", ["evidence"] = null }
};
JsonObject LessonResult() => new()
{
    ["ok"] = true, ["command"] = "ginger.teach.preview", ["id"] = 2,
    ["candidate"] = Candidate, ["understanding"] = "Регистр несущественен.", ["explanation"] = "Все пять признаков проверены.",
    ["identity_evidence"] = Identity(Source, Candidate),
    ["lesson_evidence"] = new JsonObject
    {
        ["attributes"] = Attributes(), ["can_match"] = false,
        ["identity_evidence"] = Identity(Source, Candidate),
        ["marking_evidence"] = new JsonObject
        {
            ["source"] = MarkingFields(), ["candidate"] = MarkingFields("edp"),
            ["attributes"] = new JsonObject { ["concentration"] = "match", ["tester"] = "match" }, ["can_match"] = false,
            ["lesson_evidence"] = new JsonObject { ["rules"] = new JsonArray(), ["can_match"] = false }
        }
    }
};
bool Eligible(JsonNode value, string source = Source, string[]? candidates = null, string candidate = Candidate, string lesson = "") =>
    GingerAutomaticComparison.IsEligible(JsonSerializer.SerializeToElement(value), source, candidates ?? Candidates, candidate, lesson);
void Check(bool condition, string name)
{
    checks++;
    if (!condition) throw new Exception(name);
}
void Invalid(Action action, string name)
{
    checks++;
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Malformed evidence accepted: " + name);
}
void RejectRecognition(Action<JsonObject> mutation, string name)
{
    var value = Recognition();
    mutation(value);
    Invalid(() => Eligible(value), name);
}
void RejectLesson(Action<JsonObject> mutation, string name)
{
    var value = LessonResult();
    mutation(value);
    Invalid(() => Eligible(value, candidates: [Candidate], lesson: Lesson), name);
}

Check(Eligible(Recognition()), "One full match and independently conflicting alternative must be eligible.");
Check(Eligible(LessonResult(), candidates: [Candidate], lesson: Lesson), "One lesson candidate with independent identity and markings must be eligible.");
Check(!Eligible(LessonResult(), lesson: Lesson), "A lesson's chosen pair does not independently exclude other candidates.");
foreach (var (suffix, excluded) in new[] {
    ("набор 2пр.(edp50ml + edp5ml)", true), ("набор edp50ml + edp5ml", true),
    (@"набор 2пр.(тв 40мл + 20г\д)", true),
    ("комплект 3 предмета (edt 40ml + 15 бальзам п/б + 5 мыло)", true),
    ("kit 2 pcs (EDT40ml + 20ml shower gel)", true),
    ("набор 3пр.(тв 40мл + 20г/д)", false), ("набор 2пр.(тв 40мл + г/д)", false),
    ("набор 2пр.(тв 40мл + 15/20гель)", false), ("набор 2пр.(тв 40мл + 20гель либо мыло)", false),
    ("набор 2пр.(тв 40мл + 0г/д)", false), ("набор 2пр.(тв 40мл + 20руб)", false),
    ("набор 2пр.(тв 40мл + 20а/б)", false), ("не набор 2пр.(тв 40мл + 20г/д)", false),
    ("набор 2пр.(тв 40мл + 20г/д?)", false), ("набор 2пр.(тв 40мл + 20г/д", false),
    ("набор 2пр.(edp50ml + edp5ml", false), ("не набор edp50ml + edp5ml", false),
    ("золотая линия", false), ("edp50ml + edp5ml", false) })
{
    var title = "Acme BLOOM " + suffix;
    string[] titles = [Candidate, title];
    var lessonResult = LessonResult();
    var volumeScope = Recognition()["volume_evidence"]!.DeepClone();
    volumeScope["candidates"]![1]!["candidate"] = title;
    volumeScope["candidates"]![1]!["measure"] = new JsonObject {
        ["evidence"] = new JsonArray(), ["millilitres"] = null, ["reason"] = "Нет одного объёма." };
    volumeScope["candidates"]![1]!["volume"] = "unknown";
    lessonResult["identity_evidence"] = Identity(Source, titles);
    lessonResult["lesson_evidence"]!["identity_evidence"] = Identity(Source, titles);
    lessonResult["lesson_evidence"]!["volume_scope_evidence"] = volumeScope;
    Check(Eligible(lessonResult, candidates: titles, lesson: Lesson) == excluded, "Scope distinction: " + suffix);
    if (excluded)
    {
        string[] withVintage = [.. titles, Candidate + " vintage"];
        var vintageVolume = volumeScope["candidates"]![0]!.DeepClone();
        vintageVolume["candidate"] = withVintage[2];
        volumeScope["candidates"]!.AsArray().Add(vintageVolume);
        lessonResult["identity_evidence"] = Identity(Source, withVintage);
        lessonResult["lesson_evidence"]!["identity_evidence"] = Identity(Source, withVintage);
        Check(!Eligible(lessonResult, candidates: withVintage, lesson: Lesson),
            "Excluding the kit must leave an unresolved vintage alternative.");
    }
}
var abstention = LessonResult();
abstention["candidate"] = null;
abstention.Remove("lesson_evidence");
abstention.Remove("identity_evidence");
Check(!Eligible(abstention, candidates: [Candidate], lesson: Lesson), "A valid lesson abstention grants no eligibility.");

foreach (var field in new[] { "candidate", "understanding", "explanation", "comparisons", "identity_evidence", "volume_evidence" })
    RejectRecognition(value => value.Remove(field), "missing " + field);
foreach (var field in new[] { "identity", "volume", "concentration", "tester", "variant" })
{
    RejectRecognition(value => value["comparisons"]![0]!["attributes"]!.AsObject().Remove(field), "missing attribute " + field);
    RejectRecognition(value => value["comparisons"]![0]!["attributes"]![field] = true, "boolean attribute " + field);
    RejectRecognition(value => value["comparisons"]![0]!["attributes"]![field] = "verified", "unsupported attribute " + field);
}
RejectRecognition(value => value["comparisons"]![0]!["attributes"]!["bonus"] = "match", "extra attribute");
RejectRecognition(value => value["comparisons"]!.AsArray().RemoveAt(1), "truncated comparison list");
RejectRecognition(value => value["comparisons"]!.AsArray().Add(value["comparisons"]![0]!.DeepClone()), "appended comparison");
RejectRecognition(value => value["comparisons"]![1]!["index"] = 0, "duplicate index");
RejectRecognition(value => value["comparisons"]![0]!["index"] = "0", "string index");
RejectRecognition(value => value["comparisons"]![0]!["candidate"] = Alternative, "candidate order");
RejectRecognition(value => value["candidate"] = Alternative, "selected another title");
RejectRecognition(value => value["candidate"] = null, "unique comparison falsely abstained");
RejectRecognition(value => value["candidate"] = 4, "invalid candidate type");
RejectRecognition(value => value["comparisons"]![0]!["status"] = "unknown", "status inconsistent with five fields");
RejectRecognition(value => value["ok"] = false, "failed result");
RejectRecognition(value => value["command"] = "ginger.teach.preview", "wrong command");
RejectRecognition(value => value["error"] = "failed", "error result");
RejectRecognition(value => value["mode"] = "source", "source-only result");
RejectRecognition(value => value["id"] = -1, "negative request id");
RejectRecognition(value => value["comparisons"] = new JsonObject(), "wrong comparisons type");
RejectRecognition(value => value["identity_evidence"]!["can_match"] = true, "identity attempted permission");
RejectRecognition(value => value["volume_evidence"]!["can_match"] = "false", "volume permission string");
RejectRecognition(value => value["identity_evidence"]!["source"] = Source + " tester", "stale identity source");
RejectRecognition(value => value["volume_evidence"]!["source"] = Source + " tester", "stale volume source");
RejectRecognition(value => value["identity_evidence"]!["candidates"]!.AsArray().RemoveAt(1), "truncated identity list");
RejectRecognition(value => value["volume_evidence"]!["candidates"]![0]!["candidate"] = Alternative, "stale volume candidate");
RejectRecognition(value => value["identity_evidence"]!["source_fields"]!["fragrance"] = "BLOOM", "invented source capitalization");
RejectRecognition(value => value["identity_evidence"]!["source_fields"]!["fragrance"] = "Acme Bloom", "overlapping identity fragments");
RejectRecognition(value => value["identity_evidence"]!["source_fields"] = null, "unknown extraction cannot support identity match");
RejectRecognition(value => value["identity_evidence"]!["candidates"]![0]!["identity"] = "conflict", "independent identity conflict");
RejectRecognition(value => value["volume_evidence"]!["source_measure"]!["millilitres"] = "100", "volume contradicts literal span");
RejectRecognition(value => value["volume_evidence"]!["source_measure"]!["millilitres"] = null, "unknown independent volume cannot support match");
RejectRecognition(value => value["volume_evidence"]!["candidates"]![0]!["volume"] = "conflict", "volume status contradicts independent measures");
RejectRecognition(value => value["volume_evidence"]!["source_measure"]!["evidence"] = new JsonArray("100ml"), "absent volume fragment");
RejectRecognition(value => value["volume_evidence"]!["source_measure"]!["millilitres"] = true, "wrong volume type");

var unknownAlternative = Recognition();
unknownAlternative["candidate"] = null;
unknownAlternative["comparisons"]![1]!["attributes"]!["identity"] = "unknown";
unknownAlternative["comparisons"]![1]!["status"] = "unknown";
unknownAlternative["identity_evidence"]!["candidates"]![1]!["identity"] = "unknown";
Check(!Eligible(unknownAlternative), "An uncertain alternative prevents automatic selection.");
unknownAlternative["candidate"] = Candidate;
Invalid(() => Eligible(unknownAlternative), "selection while alternative unknown");
foreach (var size in new[] { "50", "30" })
{
    var title = $"Acme BLOOM edp {size}ml (2021)";
    string[] titles = [Candidate, title];
    var report = Recognition();
    report["identity_evidence"] = Identity(Source, titles);
    var identity = report["identity_evidence"]!["candidates"]![1]!;
    identity["identity"] = "unknown";
    var comparison = report["comparisons"]![1]!;
    comparison["candidate"] = title;
    comparison["attributes"]!["identity"] = "unknown";
    var volume = report["volume_evidence"]!["candidates"]![1]!;
    volume["candidate"] = title;
    if (size == "30")
    {
        volume["measure"] = Measure("30", "30ml");
        volume["volume"] = "conflict";
        comparison["attributes"]!["volume"] = "conflict";
        Check(Eligible(report, candidates: titles), "A grounded volume conflict still excludes the year-labelled rival");
        continue;
    }
    report["candidate"] = null;
    comparison["status"] = "unknown";
    Check(!Eligible(report, candidates: titles), "Readable name spans cannot exclude a same-volume rival with an unresolved year");
    report["candidate"] = Candidate;
    comparison["attributes"]!["identity"] = "conflict";
    comparison["status"] = "conflict";
    Invalid(() => Eligible(report, candidates: titles), "Broad identity conflict cannot replace narrow unknown");
    identity["identity"] = "conflict";
    Invalid(() => Eligible(report, candidates: titles), "Forged identity conflict used an unaccounted final year");
}
// The same trust boundary applies to the older proposed-pair lesson path.
var sourceYear = Source + " (2021)";
var forgedLesson = LessonResult();
forgedLesson["identity_evidence"] = Identity(sourceYear, Candidate);
forgedLesson["lesson_evidence"]!["identity_evidence"] = forgedLesson["identity_evidence"]!.DeepClone();
Invalid(() => Eligible(forgedLesson, source: sourceYear, candidates: [Candidate], lesson: Lesson),
    "Forged lesson match on the selected source with a year outside its identity spans");
const string NamedYearSource = "Acme EDP 50ml Bloom (2021)";
const string NamedYearCandidate = "Acme edp 50ml BLOOM (2021)";
var namedYearLesson = LessonResult();
var namedYearIdentity = Identity(NamedYearSource, NamedYearCandidate);
namedYearIdentity["source_fields"]!["fragrance"] = "Bloom (2021)";
namedYearIdentity["candidates"]![0]!["candidate_fields"]!["fragrance"] = "BLOOM (2021)";
namedYearLesson["candidate"] = NamedYearCandidate;
namedYearLesson["identity_evidence"] = namedYearIdentity;
namedYearLesson["lesson_evidence"]!["identity_evidence"] = namedYearIdentity.DeepClone();
Check(Eligible(namedYearLesson, source: NamedYearSource, candidates: [NamedYearCandidate], candidate: NamedYearCandidate, lesson: Lesson),
    "A year literally covered by both full name spans does not trigger the detached-year veto");
var competing = Recognition();
competing["candidate"] = null;
competing["comparisons"]![1]!["attributes"]!["identity"] = "match";
competing["comparisons"]![1]!["status"] = "match";
competing["identity_evidence"]!["candidates"]![1]!["identity"] = "match";
Check(!Eligible(competing), "Two all-match candidates must remain uncertain.");
competing["candidate"] = Candidate;
Invalid(() => Eligible(competing), "selection while two candidates match");
var rejected = Recognition();
rejected["candidate"] = null;
rejected["comparisons"]![0]!["attributes"]!["tester"] = "conflict";
rejected["comparisons"]![0]!["status"] = "conflict";
Check(!Eligible(rejected), "All candidates rejected grants no eligibility.");

Invalid(() => Eligible(Recognition(), candidates: [Candidate, Candidate]), "duplicate title input");
Invalid(() => Eligible(Recognition(), candidates: []), "empty candidate input");
Invalid(() => Eligible(Recognition(), source: ""), "empty source input");
Invalid(() => Eligible(Recognition(), candidate: "Acme missing"), "candidate absent from input");
var duplicateJson = Recognition().ToJsonString().Replace("\"candidate\":\"Acme BLOOM edp 50ml\"", "\"candidate\":\"Acme BLOOM edp 50ml\",\"candidate\":\"Acme BLOOM edp 50ml\"", StringComparison.Ordinal);
using (var duplicate = JsonDocument.Parse(duplicateJson))
    Invalid(() => GingerAutomaticComparison.IsEligible(duplicate.RootElement, Source, Candidates, Candidate), "duplicate JSON fields");

RejectLesson(value => value.Remove("lesson_evidence"), "missing lesson review");
RejectLesson(value => value["lesson_evidence"]!["attributes"]!.AsObject().Remove("variant"), "incomplete lesson attributes");
RejectLesson(value => value["lesson_evidence"]!["can_match"] = true, "lesson permission claim");
RejectLesson(value => value["lesson_evidence"]!.AsObject().Remove("identity_evidence"), "missing lesson identity");
RejectLesson(value => value.Remove("identity_evidence"), "missing copied lesson identity");
RejectLesson(value => value["identity_evidence"]!["source"] = "other source", "inconsistent copied identity");
RejectLesson(value => value["lesson_evidence"]!.AsObject().Remove("marking_evidence"), "missing lesson markings");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!["can_match"] = true, "marking permission claim");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!["source"]!["concentration"]!["evidence"] = "edp", "ungrounded marking capitalization");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!["source"]!["concentration"]!["evidence"] = null, "known marking without evidence");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!["source"]!["tester"]!["value"] = "tester", "tester without proof");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!["source"]!["tester"]!["value"] = "unknown", "unknown marking contradicts match");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!["attributes"]!["tester"] = "unknown", "marking verdict contradicts extracts");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!.AsObject().Remove("lesson_evidence"), "missing independent lesson definitions");
RejectLesson(value => value["lesson_evidence"]!["marking_evidence"]!["lesson_evidence"]!["rules"]!.AsArray().Add(new JsonObject
{
    ["marking"] = "K7", ["attribute"] = "tester", ["value"] = "tester", ["quote"] = "K7 означает тестер."
}), "definition copied from another lesson");
RejectLesson(value => value["lesson_evidence"]!["attributes"]!["tester"] = "unknown", "selected lesson with uncertain attribute");

var uncertainLesson = LessonResult();
uncertainLesson["candidate"] = null;
uncertainLesson["lesson_evidence"]!["attributes"]!["variant"] = "unknown";
uncertainLesson["lesson_evidence"]!.AsObject().Remove("marking_evidence");
Check(!Eligible(uncertainLesson, candidates: [Candidate], lesson: Lesson), "Valid incomplete lesson certainty stays manual.");

// Exercise the exact shape of a supplier code backed by a literal lesson quote.
const string codeSource = "Acme Bloom EDP 50ml K7";
const string testerCandidate = "Acme BLOOM edp 50ml tester";
const string codeLesson = "K7 означает тестер.";
var withCode = LessonResult();
withCode["candidate"] = testerCandidate;
withCode["identity_evidence"] = Identity(codeSource, testerCandidate);
withCode["lesson_evidence"]!["identity_evidence"] = Identity(codeSource, testerCandidate);
var marking = withCode["lesson_evidence"]!["marking_evidence"]!;
marking["source"]!["tester"] = new JsonObject { ["value"] = "tester", ["evidence"] = "K7" };
marking["candidate"]!["tester"] = new JsonObject { ["value"] = "tester", ["evidence"] = "tester" };
marking["lesson_evidence"]!["rules"] = new JsonArray(new JsonObject
{
    ["marking"] = "K7", ["attribute"] = "tester", ["value"] = "tester", ["quote"] = codeLesson
});
Check(Eligible(withCode, codeSource, [testerCandidate], testerCandidate, codeLesson), "Grounded supplier marking can support the sole candidate.");

// Synthetic full-scope lesson reports: host contract tests, not model-quality claims.
string[] explorerNames = ["Explorer", "Explorer Platinum", "Explorer Ultra Blue"];
const string explorerLesson = "Explorer, Explorer Platinum и Explorer Ultra Blue — разные полные названия ароматов.";
(JsonObject Result, string Source, string[] Titles, string Chosen) ExplorerFixture(int selectedIndex = 1, int[]? order = null, bool upperSource = false)
{
    order ??= [0, 1, 2];
    var sourceName = upperSource ? explorerNames[selectedIndex].ToUpperInvariant() : explorerNames[selectedIndex];
    var source = $"Mont Blanc {sourceName} (M) 30ml EDP";
    var titles = order.Select(index => $"Mont Blanc {explorerNames[index].ToUpperInvariant()} edp 30ml").ToArray();
    var chosen = $"Mont Blanc {explorerNames[selectedIndex].ToUpperInvariant()} edp 30ml";
    var identity = new JsonObject
    {
        ["source"] = source, ["source_fields"] = new JsonObject { ["brand"] = "Mont Blanc", ["fragrance"] = sourceName },
        ["can_match"] = false,
        ["candidates"] = new JsonArray(order.Select((index, position) => (JsonNode)new JsonObject
        {
            ["candidate"] = titles[position],
            ["candidate_fields"] = new JsonObject { ["brand"] = "Mont Blanc", ["fragrance"] = explorerNames[index].ToUpperInvariant() },
            ["identity"] = index == selectedIndex ? "match" : "conflict", ["reason"] = "Synthetic full fragrance comparison."
        }).ToArray())
    };
    var result = LessonResult();
    result["candidate"] = chosen;
    result["identity_evidence"] = identity.DeepClone();
    result["lesson_evidence"]!["identity_evidence"] = identity;
    return (result, source, titles, chosen);
}
bool ExplorerEligible((JsonObject Result, string Source, string[] Titles, string Chosen) fixture) =>
    Eligible(fixture.Result, fixture.Source, fixture.Titles, fixture.Chosen, explorerLesson);
void CopyExplorerIdentity(JsonObject result) => result["identity_evidence"] = result["lesson_evidence"]!["identity_evidence"]!.DeepClone();
for (var selectedIndex = 0; selectedIndex < 3; selectedIndex++)
    foreach (var order in new[] { new[] { 0, 1, 2 }, new[] { 2, 0, 1 } })
        foreach (var upper in new[] { false, true })
            Check(ExplorerEligible(ExplorerFixture(selectedIndex, order, upper)), "Full Explorer name plus independently excluded flankers: " + selectedIndex);

foreach (var status in new[] { "unknown", "match" })
{
    var fixture = ExplorerFixture();
    fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![0]!["identity"] = status;
    if (status == "unknown") fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![0]!["candidate_fields"] = null;
    CopyExplorerIdentity(fixture.Result);
    Check(!ExplorerEligible(fixture), "A plausible Explorer alternative is not excluded: " + status);
}
foreach (var field in new[] { "identity", "volume", "concentration", "tester", "variant" })
{
    var fixture = ExplorerFixture();
    fixture.Result["candidate"] = null;
    fixture.Result["lesson_evidence"]!["attributes"]![field] = "unknown";
    Check(!ExplorerEligible(fixture), "Full identity scope cannot promote selected pair uncertainty: " + field);
}
void RejectExplorerIdentity(Action<JsonObject> mutate, string name)
{
    var fixture = ExplorerFixture();
    mutate(fixture.Result["lesson_evidence"]!["identity_evidence"]!.AsObject());
    CopyExplorerIdentity(fixture.Result);
    Invalid(() => ExplorerEligible(fixture), "Explorer full scope: " + name);
}
RejectExplorerIdentity(identity => identity["source"] = "foreign source", "wrong source");
RejectExplorerIdentity(identity => identity["can_match"] = true, "authority claim");
RejectExplorerIdentity(identity => identity["candidates"]!.AsArray().RemoveAt(0), "missing alternative");
RejectExplorerIdentity(identity => identity["candidates"]!.AsArray().Add(identity["candidates"]![0]!.DeepClone()), "extra alternative");
RejectExplorerIdentity(identity => identity["candidates"]![0] = identity["candidates"]![2]!.DeepClone(), "duplicate alternative");
RejectExplorerIdentity(identity =>
{
    var rows = identity["candidates"]!.AsArray();
    var first = rows[0]!.DeepClone(); rows[0] = rows[1]!.DeepClone(); rows[1] = first;
}, "reordered evidence");
RejectExplorerIdentity(identity => identity["candidates"]![0]!["candidate_fields"]!["fragrance"] = "EXPLORER ULTRA BLUE", "fabricated fragment");
RejectExplorerIdentity(identity => identity["candidates"]![1]!["identity"] = "conflict", "chosen title is not an identity match");
var legacyExplorer = ExplorerFixture();
legacyExplorer.Result["lesson_evidence"]!["identity_evidence"]!["candidates"] = new JsonArray(
    legacyExplorer.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![1]!.DeepClone());
CopyExplorerIdentity(legacyExplorer.Result);
Check(!ExplorerEligible(legacyExplorer), "Old chosen-pair-only report stays manual among three Explorer rows.");
var duplicateExplorer = ExplorerFixture();
duplicateExplorer.Titles[0] = duplicateExplorer.Titles[1];
Invalid(() => ExplorerEligible(duplicateExplorer), "Duplicate observed Explorer titles");
var staleExplorer = ExplorerFixture();
(staleExplorer.Titles[0], staleExplorer.Titles[1]) = (staleExplorer.Titles[1], staleExplorer.Titles[0]);
Invalid(() => ExplorerEligible(staleExplorer), "Observed order changed after identity review");

// The tester fallback keeps the full identity scope; it never resolves a year,
// edition or other unknown identity by looking only at regular/tester status.
const string TesterLesson = "EDP означает edp. Регистр не меняет название аромата.";
(JsonObject Result, string Source, string[] Titles, string Chosen) TesterFixture(bool chooseTester = false, bool reversed = false)
{
    var source = Source + (chooseTester ? " tester" : "");
    string[] titles = reversed ? [Alternative, testerCandidate, Candidate] : [Candidate, testerCandidate, Alternative];
    var chosen = chooseTester ? testerCandidate : Candidate;
    var result = LessonResult();
    result["candidate"] = chosen;
    result["identity_evidence"] = Identity(source, titles);
    result["lesson_evidence"]!["identity_evidence"] = Identity(source, titles);
    var rows = new JsonArray();
    foreach (var (title, index) in titles.Select((title, index) => (title, index)))
    {
        JsonObject? proof = null;
        if (title != Alternative)
        {
            proof = result["lesson_evidence"]!["marking_evidence"]!.DeepClone().AsObject();
            if (chooseTester) proof["source"]!["tester"] = new JsonObject { ["value"] = "tester", ["evidence"] = "tester" };
            if (title == testerCandidate) proof["candidate"]!["tester"] = new JsonObject { ["value"] = "tester", ["evidence"] = "tester" };
            proof["attributes"]!["tester"] = (title == chosen) ? "match" : "conflict";
        }
        rows.Add(new JsonObject { ["index"] = index, ["candidate"] = title, ["marking_evidence"] = proof });
    }
    result["lesson_evidence"]!["marking_evidence"] = rows[System.Array.IndexOf(titles, chosen)]!["marking_evidence"]!.DeepClone();
    result["lesson_evidence"]!["tester_scope_evidence"] = new JsonObject
    {
        ["source"] = source, ["candidates"] = rows, ["can_match"] = false
    };
    return (result, source, titles, chosen);
}
bool TesterEligible((JsonObject Result, string Source, string[] Titles, string Chosen) fixture) =>
    Eligible(fixture.Result, fixture.Source, fixture.Titles, fixture.Chosen, TesterLesson);
JsonObject Scope(JsonObject result) => result["lesson_evidence"]!["tester_scope_evidence"]!.AsObject();
JsonNode ScopeMarkings(JsonObject result, int index) => Scope(result)["candidates"]![index]!["marking_evidence"]!;
void RejectTester(Action<JsonObject> mutate, string name)
{
    var fixture = TesterFixture();
    mutate(fixture.Result);
    Invalid(() => TesterEligible(fixture), "Tester scope: " + name);
}
foreach (var tester in new[] { false, true })
    foreach (var reverse in new[] { false, true })
        Check(TesterEligible(TesterFixture(tester, reverse)), "Only one regular/tester pair in full observed order.");
var noTesterScope = TesterFixture();
noTesterScope.Result["lesson_evidence"]!.AsObject().Remove("tester_scope_evidence");
Check(!TesterEligible(noTesterScope), "Same-name candidates cannot be excluded without tester scope.");
RejectTester(result => Scope(result)["source"] = "Other source", "stale source");
RejectTester(result => Scope(result)["can_match"] = true, "scope permission");
RejectTester(result => Scope(result)["action"] = "match", "extra scope field");
RejectTester(result => Scope(result).Remove("source"), "missing source");
RejectTester(result => Scope(result)["candidates"] = new JsonObject(), "nonarray candidates");
RejectTester(result => Scope(result)["candidates"]!.AsArray().RemoveAt(1), "missing row");
RejectTester(result => Scope(result)["candidates"]!.AsArray().Add(Scope(result)["candidates"]![0]!.DeepClone()), "extra row");
RejectTester(result => Scope(result)["candidates"]![1] = Scope(result)["candidates"]![0]!.DeepClone(), "duplicated row");
RejectTester(result =>
{
    var rows = Scope(result)["candidates"]!.AsArray();
    var first = rows[0]!.DeepClone(); rows[0] = rows[1]!.DeepClone(); rows[1] = first;
}, "reordered rows");
RejectTester(result => Scope(result)["candidates"]![0]!["index"] = "0", "string index");
RejectTester(result => Scope(result)["candidates"]![1]!["index"] = 0, "duplicate index");
RejectTester(result => Scope(result)["candidates"]![0]!["candidate"] = testerCandidate, "stale title");
RejectTester(result => Scope(result)["candidates"]![0]!["extra"] = true, "extra row field");
RejectTester(result => Scope(result)["candidates"]![0]!.AsObject().Remove("marking_evidence"), "missing marking field");
RejectTester(result => Scope(result)["candidates"]![0]!["marking_evidence"] = null, "identity match lacks markings");
RejectTester(result => Scope(result)["candidates"]![2]!["marking_evidence"] = ScopeMarkings(result, 0).DeepClone(), "conflicting name has markings");
RejectTester(result => ScopeMarkings(result, 1)["can_match"] = true, "marking permission");
RejectTester(result => ScopeMarkings(result, 1)["candidate"]!["tester"]!["evidence"] = "тестер", "nonliteral candidate marking");
RejectTester(result => ScopeMarkings(result, 1)["attributes"]!["tester"] = "match", "dishonest enum comparison");
RejectTester(result =>
{
    ScopeMarkings(result, 1)["source"]!["concentration"] = new JsonObject { ["value"] = "unknown", ["evidence"] = null };
    ScopeMarkings(result, 1)["attributes"]!["concentration"] = "unknown";
}, "individually valid but different source extraction");
JsonObject GroundedEdpRule() => new()
{
    ["marking"] = "EDP", ["attribute"] = "concentration", ["value"] = "edp", ["quote"] = "EDP означает edp."
};
RejectTester(result => ScopeMarkings(result, 1)["lesson_evidence"]!["rules"]!.AsArray().Add(GroundedEdpRule()), "different grounded lesson definitions");
RejectTester(result => ScopeMarkings(result, 1)["lesson_evidence"]!["rules"]!.AsArray().Add(new JsonObject
{
    ["marking"] = "K7", ["attribute"] = "tester", ["value"] = "tester", ["quote"] = codeLesson
}), "definitions copied from other lesson");
RejectTester(result => result["lesson_evidence"]!["marking_evidence"]!["lesson_evidence"]!["rules"]!.AsArray().Add(GroundedEdpRule()), "selected pair differs from scope");
foreach (var row in new[] { 0, 1, 2 })
{
    RejectTester(result =>
    {
        result["lesson_evidence"]!["identity_evidence"]!["candidates"]![row]!["identity"] = "unknown";
        if (row == 0) result["lesson_evidence"]!["attributes"]!["identity"] = "unknown";
        result["candidate"] = null;
        CopyExplorerIdentity(result);
    }, "unknown identity cannot enter tester fallback: " + row);
}
RejectTester(result =>
{
    result["lesson_evidence"]!["identity_evidence"]!["candidates"]![1]!["identity"] = "conflict";
    Scope(result)["candidates"]![1]!["marking_evidence"] = null;
    CopyExplorerIdentity(result);
}, "fallback with fewer than two matching identities");
foreach (var field in new[] { "identity", "volume", "concentration", "tester", "variant" })
    foreach (var status in new[] { "unknown", "conflict" })
    {
        var fixture = TesterFixture();
        fixture.Result["candidate"] = null;
        fixture.Result["lesson_evidence"]!["attributes"]![field] = status;
        fixture.Result["lesson_evidence"]!.AsObject().Remove("marking_evidence");
        Check(!TesterEligible(fixture), "Tester scope never promotes failed five-attribute check: " + field + "/" + status);
    }
foreach (var status in new[] { "unknown", "match" })
{
    var fixture = TesterFixture();
    var other = ScopeMarkings(fixture.Result, 1);
    other["candidate"]!["tester"] = new JsonObject { ["value"] = status == "unknown" ? "unknown" : "regular", ["evidence"] = null };
    other["attributes"]!["tester"] = status;
    if (status == "match")
    {
        fixture.Titles[1] = "Acme BLOOM edp 50ml ordinary";
        fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![1]!["candidate"] = fixture.Titles[1];
        Scope(fixture.Result)["candidates"]![1]!["candidate"] = fixture.Titles[1];
        CopyExplorerIdentity(fixture.Result);
    }
    Check(!TesterEligible(fixture), "Unexcluded same-name tester alternative: " + status);
}
foreach (var inventedTesterEvidence in new[] { "Acme", "BLOOM", "edp" })
{
    var fixture = TesterFixture();
    fixture.Titles[1] = "Acme BLOOM edp 50ml ordinary";
    fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![1]!["candidate"] = fixture.Titles[1];
    Scope(fixture.Result)["candidates"]![1]!["candidate"] = fixture.Titles[1];
    ScopeMarkings(fixture.Result, 1)["candidate"]!["tester"]!["evidence"] = inventedTesterEvidence;
    CopyExplorerIdentity(fixture.Result);
    Invalid(() => TesterEligible(fixture), "A name/brand/concentration quote must not turn an ordinary alternative into tester: " + inventedTesterEvidence);
}
RejectTester(result =>
{
    ScopeMarkings(result, 1)["candidate"]!["tester"] = new JsonObject { ["value"] = "regular", ["evidence"] = null };
    ScopeMarkings(result, 1)["attributes"]!["tester"] = "match";
}, "regular by absence while literal tester is present");
foreach (var allegedRegularEvidence in new[] { "Acme", "BLOOM", "edp" })
{
    var fixture = TesterFixture(chooseTester: true);
    ScopeMarkings(fixture.Result, 0)["candidate"]!["tester"]!["evidence"] = allegedRegularEvidence;
    Invalid(() => TesterEligible(fixture), "An unrelated exact quote cannot prove regular status: " + allegedRegularEvidence);
}
foreach (var label in new[] { "tester", "TESTER", "тестер", "TECTEP", "ТECТЕР" })
{
    var fixture = TesterFixture();
    fixture.Titles[1] = "Acme BLOOM edp 50ml (" + label + ")";
    fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![1]!["candidate"] = fixture.Titles[1];
    Scope(fixture.Result)["candidates"]![1]!["candidate"] = fixture.Titles[1];
    ScopeMarkings(fixture.Result, 1)["candidate"]!["tester"]!["evidence"] = label;
    CopyExplorerIdentity(fixture.Result);
    Check(TesterEligible(fixture), "Exact literal catalog tester proof: " + label);
}
foreach (var (tail, quote) in new[]
{
    ("не tester", "tester"), ("not a tester", "tester"), ("not (TECTEP)", "TECTEP"),
    ("без тестер", "тестер"), ("tester tester", "tester"), ("tester TESTER", "tester"),
    ("testerbrand", "tester"), ("XTECTEP", "TECTEP"), ("tester", "TESTER"), ("(tester)", "(tester)")
})
{
    var fixture = TesterFixture();
    fixture.Titles[1] = "Acme BLOOM edp 50ml " + tail;
    fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![1]!["candidate"] = fixture.Titles[1];
    Scope(fixture.Result)["candidates"]![1]!["candidate"] = fixture.Titles[1];
    ScopeMarkings(fixture.Result, 1)["candidate"]!["tester"]!["evidence"] = quote;
    CopyExplorerIdentity(fixture.Result);
    Invalid(() => TesterEligible(fixture), "Catalog tester quote must be literal, unique and nonnegated: " + tail);
}
foreach (var label in new[] { "regular", "ordinary", "обычный", "обычный товар" })
    foreach (var prefix in new[] { "", "not ", "не " })
    {
        var fixture = TesterFixture(chooseTester: true);
        fixture.Titles[0] = "Acme BLOOM edp 50ml " + prefix + label;
        fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]![0]!["candidate"] = fixture.Titles[0];
        Scope(fixture.Result)["candidates"]![0]!["candidate"] = fixture.Titles[0];
        ScopeMarkings(fixture.Result, 0)["candidate"]!["tester"]!["evidence"] = label;
        CopyExplorerIdentity(fixture.Result);
        if (prefix.Length == 0) Check(TesterEligible(fixture), "Literal regular catalog proof: " + label);
        else Invalid(() => TesterEligible(fixture), "Negated regular catalog proof: " + prefix + label);
    }
foreach (var count in new[] { 10, 11 })
{
    var fixture = TesterFixture();
    var titles = fixture.Titles.ToList();
    var identityRows = fixture.Result["lesson_evidence"]!["identity_evidence"]!["candidates"]!.AsArray();
    var testerRows = Scope(fixture.Result)["candidates"]!.AsArray();
    for (var index = titles.Count; index < count; index++)
    {
        var fragrance = "BLOOM NIGHT " + index;
        var title = "Acme " + fragrance + " edp 50ml";
        titles.Add(title);
        identityRows.Add(new JsonObject
        {
            ["candidate"] = title, ["candidate_fields"] = new JsonObject { ["brand"] = "Acme", ["fragrance"] = fragrance },
            ["identity"] = "conflict", ["reason"] = "Independent different full name."
        });
        testerRows.Add(new JsonObject { ["index"] = index, ["candidate"] = title, ["marking_evidence"] = null });
    }
    CopyExplorerIdentity(fixture.Result);
    fixture.Titles = titles.ToArray();
    if (count == 10) Check(TesterEligible(fixture), "Complete ten-row tester fallback is bounded and eligible.");
    else Invalid(() => TesterEligible(fixture), "Eleven-row tester fallback is not accepted.");
}
RejectTester(result =>
{
    var chosenIdentity = result["lesson_evidence"]!["identity_evidence"]!["candidates"]![0]!.DeepClone();
    result["lesson_evidence"]!["identity_evidence"]!["candidates"] = new JsonArray(chosenIdentity);
    CopyExplorerIdentity(result);
}, "legacy selected-only identity cannot justify full tester scope");
var duplicateTesterJson = TesterFixture();
var testerJson = duplicateTesterJson.Result.ToJsonString().Replace("\"index\":0", "\"index\":0,\"index\":0", StringComparison.Ordinal);
using (var parsed = JsonDocument.Parse(testerJson))
    Invalid(() => GingerAutomaticComparison.IsEligible(parsed.RootElement, duplicateTesterJson.Source, duplicateTesterJson.Titles,
        duplicateTesterJson.Chosen, TesterLesson), "Duplicate scope field");

// Model-shaped positive reports deliberately overclaim variant equivalence.
// The host must independently withhold approval for known unilateral labels.
JsonObject PackagingReport(bool lessons, string source, string chosen)
{
    var result = lessons ? LessonResult() : Recognition();
    result["candidate"] = chosen;
    result["identity_evidence"] = Identity(source, lessons ? [chosen] : [chosen, Alternative]);
    if (lessons)
        result["lesson_evidence"]!["identity_evidence"] = Identity(source, chosen);
    else
    {
        result["comparisons"]![0]!["candidate"] = chosen;
        result["volume_evidence"]!["source"] = source;
        result["volume_evidence"]!["candidates"]![0]!["candidate"] = chosen;
    }
    return result;
}
foreach (var (source, chosen) in new[] { ("EDP 50ml", Candidate), (Source, "EDP 50ml") })
{
    var report = PackagingReport(false, source, chosen);
    var fields = source == Source ? report["identity_evidence"]!["candidates"]![0]!["candidate_fields"]!
        : report["identity_evidence"]!["source_fields"]!;
    fields["brand"] = "EDP";
    fields["fragrance"] = "50ml";
    Check(!Eligible(report, source, [chosen, Alternative], chosen), "A model cannot use concentration and volume as a brand and fragrance.");
}
foreach (var alias in new[] { "TECTEP", "ТЕCТEР", "тестер" })
{
    var source = Source + " tester";
    var chosen = Candidate + " (tester)";
    var rival = Candidate + " (" + alias + ")";
    var report = PackagingReport(false, source, chosen);
    report["identity_evidence"] = Identity(source, chosen, rival);
    report["comparisons"]![1]!["candidate"] = rival;
    report["volume_evidence"]!["candidates"]![1]!["candidate"] = rival;
    foreach (var verdict in new[] { Attributes(tester: "conflict"), Attributes(variant: "conflict") })
    {
        report["comparisons"]![1]!["attributes"] = verdict;
        Check(!Eligible(report, source, [chosen, rival], chosen),
            "A model conflict cannot discard another spelling of the selected tester: " + alias);
    }
    report["comparisons"]![1]!["index"] = 0;
    Invalid(() => Eligible(report, source, [chosen, rival], chosen), "Duplicate tester veto must still validate report order.");
}
foreach (var suffix in new[] { " (тестер)", " (тестер?)" })
{
    var rival = Candidate + suffix;
    var report = Recognition();
    report["identity_evidence"] = Identity(Source, Candidate, rival);
    report["comparisons"]![1]!["candidate"] = rival;
    report["comparisons"]![1]!["attributes"] = Attributes(tester: "conflict");
    report["volume_evidence"]!["candidates"]![1]!["candidate"] = rival;
    Check(Eligible(report, Source, [Candidate, rival]) == !suffix.Contains('?'),
        "A questioned tester label alone cannot exclude a same-name rival.");
}
foreach (var spelling in new[] { "1.50ml", "0,50ml", ".50ml", "1.3.50ml" })
{
    var changedSource = Source.Replace("50ml", spelling);
    var changedTarget = Candidate.Replace("50ml", spelling);
    Invalid(() => Eligible(PackagingReport(false, changedSource, Candidate), changedSource),
        "A quoted 50ml cannot be the fractional tail of " + spelling);
    Invalid(() => Eligible(PackagingReport(false, Source, changedTarget), Source, [changedTarget, Alternative], changedTarget),
        "A candidate quote must cover the entire original measure: " + spelling);
}
foreach (var spelling in new[] { "1.50ml", "0,50ml", "100ml", "2*50ml", "50ml + 5ml", "20-50ml", "50ml x2", "0ml", "" })
{
    var changedSource = Source.Replace("50ml", spelling);
    var changedTarget = Candidate.Replace("50ml", spelling);
    Check(!Eligible(PackagingReport(true, changedSource, Candidate), changedSource, [Candidate], Candidate, Lesson),
        "A positive lesson cannot substitute a different or unclear source volume: " + spelling);
    Check(!Eligible(PackagingReport(true, Source, changedTarget), Source, [changedTarget], changedTarget, Lesson),
        "A positive lesson cannot substitute a different or unclear candidate volume: " + spelling);
}
foreach (var spelling in new[] { "2*50ml", "50ml + 5ml", "20-50ml", "50ml x2" })
{
    var changedSource = Source.Replace("50ml", spelling);
    Check(!Eligible(PackagingReport(false, changedSource, Candidate), changedSource),
        "A real 50ml quote cannot turn a composite into a single bottle: " + spelling);
}
foreach (var spelling in new[] { "0.05L", "0,05 л", "50,0 мл" })
{
    var measured = Source.Replace("50ml", spelling);
    var report = PackagingReport(false, measured, Candidate);
    report["volume_evidence"]!["source_measure"] = Measure("50", spelling);
    Check(Eligible(report, measured), "Full recognition measure converts to millilitres: " + spelling);
    Check(Eligible(PackagingReport(true, measured, Candidate), measured, [Candidate], Candidate, Lesson),
        "The same independently verified lesson measure remains usable: " + spelling);
}
(string SourceSuffix, string CandidateSuffix, bool Veto)[] packagingCases =
[
    ("", " (тестер)", true), (" TECTEP", "", true),
    (" tester", " (не тестер)", true), (" (тестер?)", " tester", true),
    (" tester", " tester tester", true), (" TECTEP？", " tester", true),
    (" tube", "", true), ("", " (ПРОБИРКА)", true), (" VIAL", " (тестер)", true),
    (" tube", " (пробирка)", false), (" ПРОБИРКА", " Vial", false),
    (" (3 пробирки)", "", true), ("", " (5 пробирок)", true),
    (" tube", " vial (3 vials)", true), (" (2 TUBES)", "", true),
    ("", " 3‑vials", true), (" 2-пробирки", "", true),
    (" tube?", " пробирка", true), (" tube", " без пробирки (vial)", true),
    (" vial tube", " vial", true), (" tube", " (пробирка) или флакон", true),
    (" microtube", "", false), ("", " пробирка2", false),
    (" vintage tube", " пробирка", true), (" tube", " vial Travel Spray", true),
    (" Travel Spray", "", true), ("", " Travel Spray", true),
    ("", " kit 2 pcs (EDP50ml + 15ml shower gel)", true),
    (" TRAVEL  SPRAY", "", true), ("", " travel\tSpray", true),
    (" (Travel-Spray)", "", true), ("", " Travel—Spray", true),
    (" Travel / Spray", "", true), ("", " Travel\u00a0Spray", true),
    (" vintage", "", true), ("", " vintage", true),
    (" ВИНТАЖ", "", true), ("", " винтаж", true),
    (" Vintage Travel Spray", " винтаж", true),
    (" Travel Spray", " Vintage Travel Spray", true),
    (" vintage", " Travel Spray", true),
    ("", "", false), (" (Travel Spray)", " TRAVEL-SPRAY", false),
    (" Travel\nSpray", " Travel / Spray", false),
    (" vintage", " ВИНТАЖ", false), (" Винтаж", " (VINTAGE)", false),
    (" Vintage Travel Spray", " TRAVEL-SPRAY ВИНТАЖ", false),
    (" Vintageous", "", false), ("", " Previntage", false),
    (" vintage2", "", false), ("", " vintage_name", false),
    (" винтажный", "", false), ("", " супервинтаж", false),
    (" aвинтаж", "", false), (" Travel Sprayer", "", false),
    ("", " Pretravel Spray", false), (" Travel Spray2", "", false),
    ("", " Travel Spray_name", false), (" TravelSpray", "", false),
    ("", " Travel new Spray", false), (" travel_size", "", false),
    (" Travel", "", false), ("", " Spray", false), (" vintagé", "", false)
];
foreach (var lessons in new[] { false, true })
{
    var testedSource = Source + " TECTEP";
    var testedTitle = Candidate + " (тестер)";
    var tested = PackagingReport(lessons, testedSource, testedTitle);
    if (lessons)
    {
        Check(!Eligible(tested, testedSource, [testedTitle], testedTitle, Lesson),
            "Lesson regular/null fields cannot contradict two printed tester labels.");
        var proof = tested["lesson_evidence"]!["marking_evidence"]!;
        proof["source"]!["tester"] = new JsonObject { ["value"] = "tester", ["evidence"] = "TECTEP" };
        proof["candidate"]!["tester"] = new JsonObject { ["value"] = "tester", ["evidence"] = "тестер" };
    }
    Check(Eligible(tested, testedSource, lessons ? [testedTitle] : [testedTitle, Alternative], testedTitle, lessons ? Lesson : ""),
        "Two independently supported tester labels are compatible.");
    var named = "Acme Tube Bloom EDP 50ml";
    Check(Eligible(PackagingReport(lessons, named, Candidate), named, lessons ? [Candidate] : Candidates,
        Candidate, lessons ? Lesson : ""), "Tube in the fragrance name is not packaging evidence.");
    foreach (var (suffix, excluded) in new[] { (" *", true), ("\t* ", true), (" L*eau", false) })
    {
        var source = Source + suffix;
        var report = PackagingReport(lessons, source, Candidate);
        Check(Eligible(report, source, lessons ? [Candidate] : Candidates, Candidate, lessons ? Lesson : "") == !excluded,
            "The supplier exclusion applies only to a standalone star.");
    }
    foreach (var item in packagingCases)
    {
        var source = Source + item.SourceSuffix;
        var chosen = Candidate + item.CandidateSuffix;
        Check(Eligible(PackagingReport(lessons, source, chosen), source,
            lessons ? [chosen] : [chosen, Alternative], chosen, lessons ? Lesson : "") == !item.Veto,
            $"Packaging veto in {(lessons ? "lesson" : "recognition")}: {item.SourceSuffix} / {item.CandidateSuffix}");
    }
    var markedSource = Source + " Travel Spray";
    var malformed = PackagingReport(lessons, markedSource, Candidate);
    (lessons ? malformed["lesson_evidence"]!["attributes"]! : malformed["comparisons"]![0]!["attributes"]!).AsObject().Remove("tester");
    Invalid(() => Eligible(malformed, markedSource, lessons ? [Candidate] : Candidates, Candidate, lessons ? Lesson : ""),
        "Packaging veto must not hide malformed comparison evidence.");
    foreach (var status in new[] { "unknown", "conflict" })
    {
        // Equal markers cannot promote an otherwise uncertain/conflicting pair.
        var chosen = Candidate + " TRAVEL-SPRAY";
        var withheld = PackagingReport(lessons, markedSource, chosen);
        withheld["candidate"] = null;
        if (lessons) withheld["lesson_evidence"]!["attributes"]!["variant"] = status;
        else
        {
            withheld["comparisons"]![0]!["attributes"]!["variant"] = status;
            withheld["comparisons"]![0]!["status"] = status;
        }
        Check(!Eligible(withheld, markedSource, lessons ? [chosen] : [chosen, Alternative], chosen, lessons ? Lesson : ""),
            "Equal packaging labels never promote a " + status + " verdict.");
    }
}
var vintageFallback = PackagingReport(true, Source + " vintage", Candidate);
Check(!Eligible(vintageFallback, Source + " vintage", [Candidate], Candidate,
    "Если позиции с меткой vintage нет, сопоставляй без метки."),
    "A fallback lesson cannot prove complete catalog absence from one candidate.");
var multiPackaging = PackagingReport(true, Source + " Travel Spray", Candidate);
multiPackaging["identity_evidence"] = Identity(Source + " Travel Spray", Candidates);
multiPackaging["lesson_evidence"]!["identity_evidence"] = Identity(Source + " Travel Spray", Candidates);
Check(!Eligible(multiPackaging, Source + " Travel Spray", Candidates, Candidate, Lesson),
    "Independently excluded alternatives do not excuse a unilateral packaging marker.");

// These reports were generated by the production Python consult() with a
// deterministic synthetic provider; they exercise the actual bridge shape.
var fixturePaths = args.Length > 0 ? args : new[] { "actual-recognition.json", "actual-lesson.json", "actual-lesson-multiple.json" }
    .Select(name => Path.Combine(AppContext.BaseDirectory, name)).ToArray();
foreach (var path in fixturePaths)
{
    using var fixture = JsonDocument.Parse(File.ReadAllText(path));
    var root = fixture.RootElement;
    var request = root.GetProperty("request");
    var candidate = root.GetProperty("result").GetProperty("candidate").GetString()!;
    Check(GingerAutomaticComparison.IsEligible(root.GetProperty("result"), request.GetProperty("source").GetString()!,
        request.GetProperty("candidates").EnumerateArray().Select(item => item.GetString()!).ToArray(), candidate,
        request.GetProperty("lesson").GetString()!), "Actual Python report: " + path);
}
Console.WriteLine($"Automatic comparison evidence: {checks} checks passed; no UI, model calls or matching authority.");

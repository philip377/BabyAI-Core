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

// These reports were generated by the production Python consult() with a
// deterministic synthetic provider; they exercise the actual bridge shape.
var fixturePaths = args.Length > 0 ? args : new[] { "actual-recognition.json", "actual-lesson.json" }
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

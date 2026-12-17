using BabyAI.Desktop;
using System.Text.Json;
var root = Path.Combine(Path.GetTempPath(), "babyai-agent-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS: " + label); }
var store = new AgentProfileStore(Path.Combine(root, "agents.json"));
var catalog = store.Load();
catalog.Agents.Add(new("custom", "Analyst", "Check reports", "mint", -100, 20));
store.Save(catalog);
Check(store.Load().Agents.Single(a => a.Id == "custom").X == -100, "profiles and multi-monitor position round trip");
var original = File.ReadAllText(Path.Combine(root,"agents.json"));
try { store.Save(catalog with { Agents = [AgentProfileStore.Ginger, AgentProfileStore.Ginger] }); throw new Exception("invalid accepted"); } catch (InvalidDataException) { }
Check(File.ReadAllText(Path.Combine(root,"agents.json")) == original, "invalid profile preserves persisted data");
var learning = new GingerLearning(Path.Combine(root, "learning"));
learning.SaveLanguageLesson(new("supplier", "Моё объяснение", "Понял объяснение", true, DateTimeOffset.UtcNow));
var lessonReloaded = new GingerLearning(Path.Combine(root, "learning"));
Check(lessonReloaded.ReadLanguageLesson("supplier")?.Enabled == true, "language lesson survives restart");
Check(lessonReloaded.ReadLanguageLesson("other") is null, "language lesson supplier scope");
Check(lessonReloaded.AutomaticCandidate("supplier", "different source", ["candidate"]) is null, "language lesson alone cannot authorize matching");
learning.SaveLanguageLesson(lessonReloaded.ReadLanguageLesson("supplier")! with { Enabled = false });
Check(lessonReloaded.ReadLanguageLesson("supplier")?.Enabled == false, "language lesson revocation survives restart");
learning.SaveLanguageLesson(new("lesson-supplier", "Правило", "Понимание", true, DateTimeOffset.UtcNow));
Check(learning.LessonForReview("lesson-supplier", "new source") is not null, "active lesson available for review on new source");
Check(learning.LessonForReview("other-supplier", "new source") is null, "review cannot borrow another supplier lesson");
learning.Teach(new("lesson-supplier", "blocked source", "candidate", "отзыв", false, DateTimeOffset.UtcNow));
Check(learning.LessonForReview("lesson-supplier", "blocked source") is null, "model review cannot bypass exact pair revocation");
learning.SaveLanguageLesson(learning.ReadLanguageLesson("lesson-supplier")! with { Enabled = false });
Check(learning.LessonForReview("lesson-supplier", "new source") is null, "revoked lesson unavailable to automatic pass review");
var multiple = new GingerLearning(Path.Combine(root, "multiple-lessons"));
var firstLesson = new GingerLearning.LanguageLesson("Демопоставщик", "Немного подмят означает тестер.",
    "Обозначение поставщика относится к тестеру.", true, DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"));
var secondLesson = new GingerLearning.LanguageLesson("Демопоставщик", "Название аромата в нашем каталоге записано заглавными буквами.",
    "Регистр названия не означает другой аромат.", true, DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"));
multiple.SaveLanguageLessonIfUnchanged(firstLesson, Array.Empty<GingerLearning.LanguageLesson>());
var firstBundle = multiple.ReadLanguageLessons("Демопоставщик");
Check(GingerLearning.ComposeLanguageLessons(firstBundle) == firstLesson.Text, "single lesson keeps exact original text");
multiple.SaveLanguageLessonIfUnchanged(secondLesson, firstBundle);
var bothLessons = multiple.ReadLanguageLessons("Демопоставщик");
Check(bothLessons.SequenceEqual(new[] { firstLesson, secondLesson }), "independent lessons accumulate in publication order");
var combined = GingerLearning.ComposeLanguageLessons(bothLessons);
Check(combined == "1. " + firstLesson.Text + "\n\n2. " + secondLesson.Text,
    "active lesson context includes both explanations without replacing the first");
Check(multiple.LessonForReview("Демопоставщик", "Новая позиция")?.Text == combined,
    "review receives complete supplier lesson context");
Check(multiple.ReadLanguageLessons("Другой поставщик").Count == 0
    && multiple.LessonForReview("Другой поставщик", "Новая позиция") is null,
    "lesson bundle never crosses supplier");
multiple.Teach(new("Демопоставщик", "Запрещённая пара", "Кандидат", "Запрет пользователя", false, DateTimeOffset.UtcNow));
Check(multiple.LessonForReview("Демопоставщик", "Запрещённая пара") is null,
    "combined lesson context cannot bypass explicit pair veto");
var revokedFirst = firstLesson with { Enabled = false, RecordedAt = DateTimeOffset.UtcNow };
multiple.SaveLanguageLessonIfUnchanged(revokedFirst, bothLessons);
var afterRevoke = multiple.ReadLanguageLessons("Демопоставщик");
Check(afterRevoke.SequenceEqual(new[] { revokedFirst, secondLesson })
    && GingerLearning.ComposeLanguageLessons(afterRevoke) == secondLesson.Text,
    "one lesson revoked independently while another remains active and order remains stable");
Check(multiple.LessonForReview("Демопоставщик", "Новая позиция")?.Text == secondLesson.Text,
    "revoked lesson excluded from review context");
try
{
    multiple.SaveLanguageLessonIfUnchanged(secondLesson with { Text = "Изменение из устаревшего окна" }, bothLessons);
    throw new Exception("stale supplier bundle accepted");
}
catch (InvalidOperationException) { }
Check(multiple.ReadLanguageLessons("Демопоставщик").SequenceEqual(afterRevoke),
    "change to another lesson invalidates the entire stale editor bundle without data loss");
try
{
    multiple.SaveLanguageLessonIfUnchanged(secondLesson with { LessonId = Guid.NewGuid().ToString("N"), Text = " " + secondLesson.Text + " " }, afterRevoke);
    throw new Exception("duplicate active lesson accepted");
}
catch (InvalidDataException) { }
Check(multiple.ReadLanguageLessons("Демопоставщик").SequenceEqual(afterRevoke),
    "duplicate active text cannot grow memory under a new identity");
var otherSupplier = secondLesson with { Supplier = "Другой поставщик", LessonId = Guid.NewGuid().ToString("N") };
multiple.SaveLanguageLessonIfUnchanged(otherSupplier, Array.Empty<GingerLearning.LanguageLesson>());
Check(multiple.ReadLanguageLessons("Другой поставщик").Single() == otherSupplier,
    "same explanation may be explicitly taught to another supplier");
try
{
    GingerLearning.ComposeLanguageLessons(new[] { secondLesson, otherSupplier });
    throw new Exception("mixed supplier context accepted");
}
catch (InvalidDataException) { }
Check(new GingerLearning(Path.Combine(root, "multiple-lessons")).ReadLanguageLessons("Демопоставщик").SequenceEqual(afterRevoke),
    "all lesson identities and independent revocation survive restart");

var legacyDirectory = Path.Combine(root, "legacy-lessons");
var legacyFolder = Path.Combine(legacyDirectory, "language-lessons");
Directory.CreateDirectory(legacyFolder);
// These are the old on-disk shape, deliberately without a LessonId field.
File.WriteAllText(Path.Combine(legacyFolder, "0001.json"), JsonSerializer.Serialize(new
    { Supplier = "Старый поставщик", Text = "Устаревшее объяснение", Understanding = "Первое понимание", Enabled = true, RecordedAt = DateTimeOffset.UtcNow }));
File.WriteAllText(Path.Combine(legacyFolder, "0002.json"), JsonSerializer.Serialize(new
    { Supplier = "Старый поставщик", Text = "Последнее старое объяснение", Understanding = "Исправленное понимание", Enabled = false, RecordedAt = DateTimeOffset.UtcNow }));
var legacyLearning = new GingerLearning(legacyDirectory);
var legacyBundle = legacyLearning.ReadLanguageLessons("Старый поставщик");
Check(legacyBundle.Count == 1 && legacyBundle[0].LessonId == "legacy" && !legacyBundle[0].Enabled
    && legacyBundle[0].Text == "Последнее старое объяснение" && GingerLearning.ComposeLanguageLessons(legacyBundle) == "",
    "old history migrates as one latest lesson and never reactivates superseded text");
var additionalLegacyLesson = firstLesson with { Supplier = "Старый поставщик", LessonId = Guid.NewGuid().ToString("N") };
legacyLearning.SaveLanguageLessonIfUnchanged(additionalLegacyLesson, legacyBundle);
Check(legacyLearning.ReadLanguageLessons("Старый поставщик").Count == 2
    && legacyLearning.LessonForReview("Старый поставщик", "Новая строка")?.Text == additionalLegacyLesson.Text,
    "new separate lesson coexists with revoked legacy history without reviving it");

var bounded = new GingerLearning(Path.Combine(root, "bounded-lessons"));
var longLesson = firstLesson with { Text = new string('а', 4000), LessonId = Guid.NewGuid().ToString("N") };
bounded.SaveLanguageLessonIfUnchanged(longLesson, Array.Empty<GingerLearning.LanguageLesson>());
var boundedBefore = bounded.ReadLanguageLessons("Демопоставщик");
var boundedFiles = Directory.GetFiles(Path.Combine(root, "bounded-lessons", "language-lessons"), "*.json");
try
{
    bounded.SaveLanguageLessonIfUnchanged(secondLesson, boundedBefore);
    throw new Exception("oversized combined context accepted");
}
catch (InvalidDataException ex) { Check(ex.Message.Contains("4000"), "context limit provides actionable explanation"); }
Check(bounded.ReadLanguageLessons("Демопоставщик").SequenceEqual(boundedBefore)
    && Directory.GetFiles(Path.Combine(root, "bounded-lessons", "language-lessons"), "*.json").SequenceEqual(boundedFiles)
    && GingerLearning.ComposeLanguageLessons(boundedBefore).Length == 4000,
    "context overflow preserves every published record and never truncates existing explanation");
bounded.SaveLanguageLessonIfUnchanged(longLesson with { Enabled = false }, boundedBefore);
bounded.SaveLanguageLessonIfUnchanged(secondLesson, bounded.ReadLanguageLessons("Демопоставщик"));
Check(GingerLearning.ComposeLanguageLessons(bounded.ReadLanguageLessons("Демопоставщик")) == secondLesson.Text,
    "disabled lesson does not consume active context budget");
var volumeFirst = "Acme Bloom (муж) 30ml EDP";
var concentrationFirst = "Acme Bloom (муж) edp 30 мл";
var markedLearning = new GingerLearning(Path.Combine(root, "exclusion-fixtures"));
markedLearning.SaveLanguageLesson(new("demo", "Demo lesson", "Understood", true, DateTimeOffset.UtcNow));
foreach (var marked in new[] { volumeFirst + " *", "* " + volumeFirst, volumeFirst + " (МАРКА)" })
{
    Check(markedLearning.AutomaticCandidate("demo", marked, [concentrationFirst, marked]) is null,
        "Excluded source cannot authorize a pair");
    Check(markedLearning.AutomaticCandidate("demo", marked, [concentrationFirst]) is null,
        "Normalization cannot discard the supplier's exclusion");
    Check(markedLearning.LessonForReview("demo", marked) is null, "Excluded source cannot start lesson review");
    markedLearning.Teach(new("demo", marked, concentrationFirst, "Old decision", true, DateTimeOffset.UtcNow));
    Check(markedLearning.AutomaticCandidate("demo", marked, [concentrationFirst]) is null,
        "Previously learned pair cannot override source exclusion");
}
var markedTarget = concentrationFirst + " (марка)";
markedLearning.Teach(new("demo", volumeFirst, markedTarget, "Old decision", true, DateTimeOffset.UtcNow));
Check(markedLearning.AutomaticCandidate("demo", volumeFirst, [markedTarget, concentrationFirst]) is null,
    "Excluded learned candidate cannot cause a write or an automatic fallback");
var literalStar = "Demo L*eau Ярмарка edt 50ml";
Check(markedLearning.AutomaticCandidate("demo", literalStar, [literalStar]) == literalStar,
    "Embedded asterisk and letters inside another word remain ordinary product text");
Check(learning.AutomaticCandidate("supplier", volumeFirst, [concentrationFirst]) == concentrationFirst,
    "single adjacent volume concentration order normalized");
foreach (var candidate in new[] { "Acme Bloom (муж) edt 30ml", "Acme Bloom (муж) edp 50ml",
    "Acme Bloom (жен) edp 30ml", concentrationFirst + " tester", concentrationFirst + " vintage",
    concentrationFirst + " Travel Spray", "Bloom Acme (муж) edp 30ml" })
    Check(learning.AutomaticCandidate("supplier", volumeFirst, [candidate]) is null, "attribute reordering preserves identity: " + candidate);
Check(learning.AutomaticCandidate("supplier", "Acme Bloom 30ml edp + 50ml edt", ["Acme Bloom edp 30ml + edt 50ml"]) is null,
    "multi component set is not reordered");
Check(learning.AutomaticCandidate("supplier", "Acme Bloom 30ml Travel Spray edp", ["Acme Bloom edp 30ml Travel Spray"]) is null,
    "attributes never move across intervening words");
Check(learning.AutomaticCandidate("supplier", volumeFirst, [concentrationFirst, volumeFirst]) is null,
    "equivalent spellings remain duplicate candidates");
var tube = "Acme Bloom 2ml EDP tube";
var vial = "Acme Bloom пв 2 мл (ПРОБИРКА)";
var vialTester = vial + " (тестер)";
var ordinaryBloom = "Acme Bloom EDP 50ml";
var testerBloom = ordinaryBloom + " tester";
var notation = new GingerLearning(Path.Combine(root, "notation"));
var glossary = new GingerLearning.LanguageLesson("fixture", "Метки означают пол, где (L) - жен, (U) - унисекс, (M) - муж.\n" +
    "Унисекс в каталоге не указан.", "Пояснение", true, DateTimeOffset.UtcNow);
const string coded = "Nova D^Or NOVA (M) 50ml edt ТЕСТЕР";
const string standard = "Nova D'Or NOVA (муж) тв 50ml";
const string sample = standard + " (тестер)";
Check(notation.AutomaticCandidate("fixture", coded, [standard, sample]) is null, "unexplained gender abbreviation is not a rule");
notation.SaveLanguageLesson(glossary);
Check(notation.DecideAutomatic("fixture", coded, [standard, sample]) is { Candidate: sample, Basis: "supplier_gender_identity" }
    && notation.AutomaticCandidate("fixture", coded, [sample, standard]) == sample,
    "scoped gender explanation preserves a repeated name and selects only a printed tester");
Check(notation.AutomaticCandidate("other", coded, [sample]) is null &&
    notation.AutomaticCandidate("fixture", coded, [standard]) is null &&
    notation.AutomaticCandidate("fixture", coded, [sample, sample]) is null &&
    notation.AutomaticCandidate("fixture", coded, [sample, coded]) is null,
    "no cross-supplier, tester fallback, or duplicate across aliases");
foreach (var alternative in new[] { sample.Replace("(муж)", "(жен)"), sample.Replace("(муж)", ""),
    sample.Replace("(муж)", "(муж)?"), sample.Replace("50ml", "51ml"), sample + " vintage",
    sample.Replace("тв", "пв"), sample + " МАРКА", sample + "?", sample.Replace("NOVA", "NOVA BLUE") })
    Check(notation.AutomaticCandidate("fixture", coded, [alternative]) is null, "gender mapping preserves every other distinction");
Check(notation.AutomaticCandidate("fixture", "Acme Bloom (L) 50ml EDP", [ordinaryBloom]) is null &&
    notation.AutomaticCandidate("fixture", "Acme Bloom (U) 50ml EDP", [ordinaryBloom]) == ordinaryBloom &&
    notation.AutomaticCandidate("fixture", "Acme Bloom (U) 50ml EDP", [ordinaryBloom, "Acme Bloom (унисекс) EDP 50ml"]) is null,
    "only explicitly taught unisex omission and no ambiguity");
Check(notation.AutomaticCandidate("fixture", coded, [sample.Replace("(муж)", "(мужской)")]) is not null &&
    notation.AutomaticCandidate("fixture", coded, [sample, sample.Replace("(муж)", "(мужской)")]) is null &&
    notation.AutomaticCandidate("fixture", "(женский) 50ml Extrait de Parfum", ["(женский) extrait de parfum 50 ml"]) is null,
    "full labels count as aliases, never as product names");
foreach (var ambiguous in new[] { "Унисекс в каталоге не указан?", "Унисекс в каталоге не указан.\nУнисекс указан в каталоге." })
{
    notation.SaveLanguageLesson(glossary with { Text = "(U) - унисекс.\n" + ambiguous });
    Check(notation.AutomaticCandidate("fixture", "Acme Bloom (U) 50ml EDP", [ordinaryBloom]) is null,
        "question or contradiction prevents unisex omission");
}
notation.SaveLanguageLesson(glossary);
Check(notation.AutomaticCandidate("fixture", "Acme Bloom (L) 50ml Extrait de Parfum",
        ["Acme Bloom (жен) extrait de parfum 50 ml"]) is not null &&
    notation.AutomaticCandidate("fixture", "Acme Bloom (L) 50ml Extrait de Parfum",
        ["Acme Bloom (жен) extrait 50 ml", "Acme Bloom (жен) parfum 50 ml", "Acme Bloom (жен) edp 50 ml"]) is null,
    "move the full multiword concentration, never change its meaning");
Check(notation.AutomaticCandidate("fixture", "Acme Bloom ТЕСТЕР 50ml EDP", [ordinaryBloom, testerBloom]) == testerBloom &&
    notation.AutomaticCandidate("fixture", "Acme Bloom (тестер) EDP 50ml", [ordinaryBloom]) is null &&
    notation.AutomaticCandidate("fixture", "Acme Bloom ТЕСТЕР 50ml EDP", [testerBloom, "Acme Bloom tester 50ml edp"]) is null &&
    notation.AutomaticCandidate("fixture", "Acme ТЕСТЕР Bloom 50ml EDP", [testerBloom]) is null,
    "only trailing adjacent tester attributes reorder, never the name or a competing duplicate");
notation.SaveLanguageLesson(glossary with { Text = "(M) - жен", LessonId = Guid.NewGuid().ToString("N") });
Check(notation.AutomaticCandidate("fixture", coded, [sample]) is null, "contradictory gender lessons abstain");
notation.SaveLanguageLesson(glossary with { Enabled = false });
Check(notation.AutomaticCandidate("fixture", coded, [sample]) is null, "disabled definition and unsupported inverse do not match");
notation.SaveLanguageLesson(glossary with { Text = "(U) - унисекс" });
Check(notation.AutomaticCandidate("fixture", "Acme Bloom (U) 50ml EDP", [ordinaryBloom]) is null, "unisex definition does not imply omission");
var printedTesters = new GingerLearning(Path.Combine(root, "printed-testers"));
printedTesters.Teach(new("demo", "Approved Bloom", testerBloom, "Original choice", true, DateTimeOffset.UtcNow));
foreach (var spelling in new[] { "TECTEP", "ТЕCТEР", "тестер" })
{
    var equivalent = ordinaryBloom + " (" + spelling + ")";
    Check(learning.AutomaticCandidate("demo", equivalent, [ordinaryBloom, testerBloom]) == testerBloom
        && learning.AutomaticCandidate("demo", testerBloom, [equivalent, ordinaryBloom]) == equivalent,
        "printed tester alias keeps the original title on either side: " + spelling);
    Check(learning.AutomaticCandidate("demo", testerBloom, [testerBloom, equivalent]) is null
        && learning.AutomaticCandidate("demo", equivalent, [equivalent, testerBloom]) is null,
        "two positive tester spellings cannot establish uniqueness: " + spelling);
    Check(printedTesters.AutomaticCandidate("demo", "Approved Bloom", [equivalent, testerBloom]) is null
        && printedTesters.AutomaticCandidate("demo", "Approved Bloom", [equivalent]) is null
        && printedTesters.AutomaticCandidate("demo", "Approved Bloom", [ordinaryBloom, testerBloom]) == testerBloom,
        "a learned pair cannot choose between tester aliases or silently change its target: " + spelling);
    Check(learning.AutomaticCandidate("demo", ordinaryBloom, [testerBloom, equivalent, ordinaryBloom]) == ordinaryBloom,
        "duplicates of a different presentation do not veto the ordinary bottle: " + spelling);
}
Check(learning.AutomaticCandidate("demo", tube + " TECTEP", [vial, vialTester]) == vialTester,
    "printed tester spelling also works on a vial");
Check(learning.AutomaticCandidate("demo", testerBloom, [testerBloom, "Acme Bloom TECTEP 50,00 мл пв"]) is null
    && learning.AutomaticCandidate("demo", testerBloom, [testerBloom, "Acme Bloom TECTEP 100 мл пв"]) == testerBloom
    && learning.AutomaticCandidate("demo", testerBloom, [testerBloom, "Acme Bloom NIGHT EDP 50ml TECTEP"]) == testerBloom,
    "tester position alone does not distinguish products, unlike a different dose or fragrance");
printedTesters.Teach(new("demo", "EDP 50ml", ordinaryBloom, "Old fragment", true, DateTimeOffset.UtcNow));
printedTesters.Teach(new("demo", "Original source", "EDP 50ml", "Old fragment", true, DateTimeOffset.UtcNow));
Check(printedTesters.AutomaticCandidate("demo", "EDP 50ml", [ordinaryBloom]) is null
    && printedTesters.AutomaticCandidate("demo", "Original source", ["EDP 50ml"]) is null,
    "an old approval cannot reuse a title consisting only of bottle attributes");
Check(learning.AutomaticCandidate("demo", ordinaryBloom + " XTECTEP", [testerBloom]) is null
    && learning.AutomaticCandidate("demo", ordinaryBloom + " TECTEPbrand", [testerBloom]) is null,
    "tester alias normalization respects word boundaries");
foreach (var fragment in new[] { "EDP 50ml", "EDP 50ml tester", "тестер пв 50 мл", "TECTEP EDP 50ml", "EDP 50ml (жен)" })
    Check(learning.AutomaticCandidate("demo", fragment, [fragment]) is null,
        "attributes alone do not identify a product: " + fragment);
foreach (var spelling in new[] { " (тестер?)", " tester ?", " (TECTEP) ?", " НЕ тестер", " (not a tester)", " tester tester", " (тестер？)" })
{
    var questioned = ordinaryBloom + spelling;
    Check(learning.AutomaticCandidate("demo", questioned, [testerBloom]) is null
        && learning.AutomaticCandidate("demo", questioned, [questioned]) is null,
        "uncertain printed supplier label must survive punctuation cleanup: " + spelling);
    Check(learning.AutomaticCandidate("demo", testerBloom, [questioned]) is null,
        "uncertain printed catalog label is not a tester: " + spelling);
    Check(learning.AutomaticCandidate("demo", ordinaryBloom, [ordinaryBloom, questioned]) is null
        && learning.AutomaticCandidate("demo", ordinaryBloom, [questioned, ordinaryBloom]) is null,
        "an unresolved tester cannot exclude a same-product rival: " + spelling);
}
Check(learning.AssessAutomatic("demo", ordinaryBloom + " tester?", [testerBloom]).Reason.Contains("поставщика")
    && learning.AssessAutomatic("demo", testerBloom, [testerBloom + "?"]).Reason.Contains("кандидат"),
    "the reason identifies which side needs the tester check");
Check(learning.AutomaticCandidate("demo", ordinaryBloom, [ordinaryBloom, testerBloom]) == ordinaryBloom
    && learning.AutomaticCandidate("demo", testerBloom, [ordinaryBloom, testerBloom]) == testerBloom,
    "ordinary and clearly marked tester remain distinct");
foreach (var other in new[] { "Acme Bloom Night EDP 50ml", "Acme Bloom EDP 100ml", "Acme Bloom EDT 50ml",
    ordinaryBloom + " МАРКА", ordinaryBloom + " vintage" })
    Check(learning.AutomaticCandidate("demo", ordinaryBloom, [other + " tester?", ordinaryBloom]) == ordinaryBloom,
        "unrelated or excluded questioned candidate is not a veto: " + other);
Check(learning.AutomaticCandidate("demo", tube, [vial, "Acme Bloom 2,00ml EDP tube (тестер?)"]) is null,
    "an unclear tester on another vial spelling cannot establish uniqueness");
var ambiguousLearning = new GingerLearning(Path.Combine(root, "uncertain-labels"));
ambiguousLearning.Teach(new("demo", testerBloom + "?", testerBloom, "Old choice", true, DateTimeOffset.UtcNow));
ambiguousLearning.Teach(new("demo", "Old source", testerBloom + "?", "Old choice", true, DateTimeOffset.UtcNow));
ambiguousLearning.Teach(new("demo", "Old ordinary", ordinaryBloom, "Old choice", true, DateTimeOffset.UtcNow));
Check(ambiguousLearning.AutomaticCandidate("demo", testerBloom + "?", [testerBloom]) is null
    && ambiguousLearning.AutomaticCandidate("demo", "Old source", [testerBloom + "?"]) is null
    && ambiguousLearning.AutomaticCandidate("demo", "Old ordinary", [ordinaryBloom, testerBloom + "?"]) is null,
    "old exact approvals cannot bypass unclear tester checks");
Check(ambiguousLearning.AutomaticCandidate("demo", "Old ordinary", [ordinaryBloom, testerBloom]) == ordinaryBloom,
    "a confirmed learned choice remains available when the uncertainty is gone");
var vialDecision = learning.DecideAutomatic("demo", tube, [vialTester, vial]);
Check(vialDecision?.Candidate == vial && vialDecision.Basis == "exact_identity"
    && vialDecision.Explanation.Contains("пробирк", StringComparison.OrdinalIgnoreCase),
    "tube matches the original catalog vial label and explains the packaging");
Check(learning.AutomaticCandidate("demo", vial, [tube]) == tube
    && learning.AutomaticCandidate("demo", tube.Replace("tube", "VIAL"), [vial]) == vial,
    "vial packaging is symmetric and case insensitive");
Check(learning.AutomaticCandidate("demo", tube + " tester", [vial, vialTester]) == vialTester,
    "a separate tester label is retained on both sides");
Check(learning.AutomaticCandidate("demo", tube, [tube, vial]) is null
    && learning.AutomaticCandidate("demo", vial, [tube, vial]) is null,
    "two equivalent vial labels are ambiguous even with a literal match");
foreach (var other in new[] { vialTester, "Acme Bloom edp 2ml", "Acme Bloom edp 2ml tubeless",
    vial.Replace("2 мл", "3 мл"), vial.Replace("пв", "тв"), vial + " vintage", vial + " МАРКА",
    vial + "?", vial + "/", vial + "+", vial.Replace("ПРОБИРКА", "не пробирка") })
    Check(learning.AutomaticCandidate("demo", tube, [other]) is null
        && learning.AutomaticCandidate("demo", other, [tube]) is null, "unsafe vial inference rejected: " + other);
foreach (var uncertain in new[] { "Acme Tube Bloom edp 2ml", "Acme Bloom edp 2ml Tube Tube",
    "Acme Bloom 5ml + edp 2ml Tube", "Acme Bloom edp 2ml без Tube", "Acme Bloom edp 2ml Tube?",
    "Acme Bloom edp 2ml Tube / tester", "Acme Bloom edp 2ml MicroTube", "Acme Bloom edp 2ml Tube-Pack" })
    Check(learning.AutomaticCandidate("demo", uncertain, [uncertain.Replace("Tube", "пробирка")]) is null,
        "only a single explicit packaging label can be translated: " + uncertain);
Check(learning.AutomaticCandidate("demo", tube + " *", [vial]) is null, "vial spelling cannot bypass supplier exclusion");
var tubeName = "Acme Tube Bloom edp 2ml";
Check(learning.AutomaticCandidate("demo", tubeName, [tubeName]) == tubeName,
    "a word inside a fragrance name remains literal");
Check(learning.AutomaticCandidate("demo", "Acme Flux 0.5ml EDP tube", ["Acme Flux пв 0.5мл пробирка"]) is not null,
    "a complete positive decimal is preserved");
var decimalTube = "Acme Bloom 1.5ml EDP tube";
var decimalVial = "Acme Bloom пв 1,50 мл (пробирка)";
var decimalAlias = "Acme Bloom пв 1.5 мл (пробирка)";
Check(learning.AutomaticCandidate("demo", decimalTube, [decimalAlias, decimalVial]) is null
    && learning.AutomaticCandidate("demo", decimalTube, [decimalVial, decimalAlias]) is null,
    "equivalent decimal doses count as duplicates in either order");
Check(learning.AutomaticCandidate("demo", decimalTube, [decimalVial]) == decimalVial
    && learning.AutomaticCandidate("demo", decimalVial, [decimalTube]) == decimalTube,
    "the original catalog spelling is retained for a unique equivalent decimal dose");
Check(learning.AutomaticCandidate("demo", decimalTube, [decimalVial.Replace("1,50", "1,05")]) is null
    && learning.AutomaticCandidate("demo", decimalTube, [decimalVial + " (тестер)"]) is null
    && learning.AutomaticCandidate("demo", decimalTube, [decimalVial + " (тестер)", decimalVial]) == decimalVial,
    "decimal dose normalization preserves significant digits and tester status");
Check(learning.AutomaticCandidate("demo", "Acme 1,5 Bloom EDP 50.00ml", ["Acme 1,5 Bloom пв 50 мл"]) == "Acme 1,5 Bloom пв 50 мл"
    && learning.AutomaticCandidate("demo", "Acme 1,5 Bloom EDP 50.00ml", ["Acme 1.5 Bloom пв 50 мл"]) is null,
    "decimal notation is normalized in a measured dose only, never in the fragrance name");
Check(learning.AutomaticCandidate("demo", "Acme Bloom EDP 0.000001ml", ["Acme Bloom пв 0,000001 мл"]) is not null
    && learning.AutomaticCandidate("demo", "Acme Bloom EDP 0.000001ml", ["Acme Bloom пв 0,000002 мл"]) is null,
    "the smallest supported decimal doses do not round together");
Check(learning.AutomaticCandidate("demo", "Acme Bloom, 2ml EDP tube", [vial]) == vial,
    "a separator after the fragrance name is not a fractional dose");
Check(learning.AutomaticCandidate("demo", "EDP 2ml tube", ["пв 2мл пробирка"]) is null
    && learning.AutomaticCandidate("demo", "tester EDP 2ml tube", ["тестер пв 2мл пробирка"]) is null,
    "matching packaging and attributes alone do not identify a fragrance");
foreach (var (bad, other) in new[] {
    ("Acme .5ml EDP", "Acme EDP 5ml"), ("Acme ,5ml EDP", "Acme EDP 5ml"),
    ("Acme 2*2ml EDP", "Acme 2 EDP 2ml"), ("Acme 1-2ml EDP", "Acme 1 EDP 2ml"),
    ("Acme 2 x 2ml EDP", "Acme 2 x EDP 2ml"), ("Acme EDP 2ml × 3", "Acme EDP 2ml 3"),
    ("Acme 1L EDP 2ml", "Acme 1L EDP 2ml"), ("Acme EDP 0ml", "Acme EDP 0ml"),
    ("Acme 2 шт EDP 2ml", "Acme 2 шт EDP 2ml") })
{
    Check(learning.AutomaticCandidate("demo", bad + " tube", [other + " пробирка"]) is null
        && learning.AutomaticCandidate("demo", other + " пробирка", [bad + " tube"]) is null,
        "vial spelling cannot hide a composite or malformed dose: " + bad);
    Check(learning.AutomaticCandidate("demo", bad, [other]) is null
        && learning.AutomaticCandidate("demo", other, [bad]) is null,
        "raw volume ambiguity must survive token cleanup: " + bad);
}
var veto = new GingerLearning(Path.Combine(root, "vial-revocation"));
veto.Teach(new("demo", tube, vial, "Review this pair", false, DateTimeOffset.UtcNow));
Check(veto.AutomaticCandidate("demo", tube, [vial]) is null, "vial spelling cannot override a revoked pair");
var travelReview = learning.AssessAutomatic("Демопоставщик", "Mont Blanc Explorer (M) 30ml EDP Travel Spray",
    ["Mont Blanc EXPLORER (муж) edp 30ml ", "Mont Blanc EXPLORER (муж) edp 30ml (тестер)"]);
Check(travelReview.Decision is null && travelReview.Reason.Contains("travel spray") && travelReview.Reason.Contains("муж"),
    "real Mont Blanc ambiguity retains distinguishing words and explains review");
Check(learning.AssessAutomatic("supplier", "Acme edt 30ml", []).Reason == "Список кандидатов пуст.", "empty candidate list explained");
var moschino = "MOSCHINO CHEAPANDCHIC LIGHT CLOUDS edt 50 ml";
var moschinoExpanded = "Moschino CHEAP AND CHIC LIGHT CLOUDS тв 50ml";
Check(learning.AutomaticCandidate("supplier", moschino, [moschinoExpanded]) == moschinoExpanded, "Moschino joined line spelling accepted");
foreach (var variant in new[] { moschinoExpanded + " tester", moschinoExpanded + " vintage", moschinoExpanded + " lux", moschinoExpanded.Replace("50ml", "100ml"), moschinoExpanded.Replace("тв", "пв"), moschinoExpanded.Replace("CLOUDS", "CLOUDS Intense"), moschinoExpanded.Replace("тв", "(жен) тв") })
    Check(learning.AutomaticCandidate("supplier", moschino, [variant]) is null, "Moschino spelling preserves distinguishing tokens: " + variant);
Check(learning.AutomaticCandidate("supplier", moschino, [moschinoExpanded, moschinoExpanded]) is null, "Moschino spelling rejects duplicate matches");
Check(learning.AutomaticCandidate("supplier", moschino.Replace("MOSCHINO", "Other"), [moschinoExpanded.Replace("Moschino", "Other")]) is null, "Joined spelling does not generalize to other brands");
Check(learning.AutomaticCandidate("supplier", "Acme Bloom edt 100 ml tester", ["Acme Bloom тв 100ml (тестер)"]) is not null, "exact semantics accepts concentration and unit aliases");
foreach(var title in new[] { "Acme Bloom edt 50ml tester", "Acme Bloom Intense edt 100ml tester", "Acme Bloom edt 100ml", "Acme Bloom edp 100ml tester" })
 Check(learning.AutomaticCandidate("supplier", "Acme Bloom edt 100 ml tester", [title]) is null, "different variant rejected: " + title);
Check(learning.AutomaticCandidate("supplier", "Acme Bloom edt 100 ml tester", ["Acme Bloom edt 100 ml tester", "Acme Bloom edt 100 ml tester"]) is null, "duplicate candidates rejected");
learning.Teach(new("supplier", "Supplier special title", "Exact product", "user explanation", true, DateTimeOffset.UtcNow));
Check(learning.AutomaticCandidate("supplier", "Supplier special title", ["Exact product"]) == "Exact product", "explicit scoped teaching used");
Check(learning.AutomaticCandidate("other supplier", "Supplier special title", ["Exact product"]) is null, "learning never crosses supplier");
Check(learning.AutomaticCandidate("supplier", "Changed special title", ["Exact product"]) is null, "renamed source requires review");
learning.Teach(new("supplier", "Supplier special title", "Exact product", "revoke auto", false, DateTimeOffset.UtcNow));
Check(learning.AutomaticCandidate("supplier", "Supplier special title", ["Exact product"]) is null, "later user correction revokes automatic pairing");
Check(learning.AssessAutomatic("supplier", "Supplier special title", ["Exact product"]).Reason.Contains("запрещает"), "revocation reason distinguished from name mismatch");
learning.TeachDentedTesterRule("supplier", true);
var reloaded = new GingerLearning(Path.Combine(root, "learning"));
var dented = "Acme Bloom edt 100 ml (немного подмят)";
var tester = "Acme Bloom edt 100 ml tester";
Check(reloaded.AutomaticCandidate("supplier", dented, [tester]) == tester, "condition rule persists and applies to a new source title");
foreach (var note in new[] { "немного подмят?", "немного? подмят", "немного подмят) ?", "немного подмят немного подмят" })
    Check(reloaded.AutomaticCandidate("supplier", dented.Replace("немного подмят", note), [tester]) is null,
        "unclear condition cannot activate a supplier tester rule: " + note);
Check(reloaded.DecideAutomatic("supplier", dented, [tester])?.Basis == "dented_tester_rule", "decision records applied supplier condition");
Check(reloaded.DecideAutomatic("supplier", tester, [tester])?.Basis == "exact_identity", "enabled but unused rule is not claimed as decision basis");
reloaded.Teach(new("supplier", "Learned source", tester, "Explicit user explanation", true, DateTimeOffset.UtcNow));
var explained = reloaded.DecideAutomatic("supplier", "Learned source", [tester]);
Check(explained?.Basis == "learned_pair" && explained.Explanation.Contains("Explicit user explanation"), "learned decision retains user explanation");
Check(reloaded.AutomaticCandidate("other supplier", dented, [tester]) is null, "condition rule cannot cross supplier");
Check(reloaded.AutomaticCandidate("supplier", dented, ["Acme Bloom edt 50 ml tester"]) is null, "condition rule preserves volume");
Check(reloaded.AutomaticCandidate("supplier", "Acme Bloom edt 100 ml (недолив)", [tester]) is null, "condition rule does not generalize damage descriptions");
foreach (var variant in new[] { "Acme Bloom edp 100 ml tester", "Acme Bloom edt 100 ml tester vintage", "Acme Bloom edt 100 ml tester lux", "Acme Bloom Intense edt 100 ml tester", "Acme Bloom edt 100 ml tester women" })
    Check(reloaded.AutomaticCandidate("supplier", dented, [variant]) is null, "learned condition preserves product identity: " + variant);
Check(reloaded.AutomaticCandidate("supplier", dented, [tester, tester]) is null, "condition rule rejects duplicate candidates");
var correctedSource = "Acme Other edt 100 ml (немного подмят)";
reloaded.Teach(new("supplier", correctedSource, "Acme Other edt 100 ml tester", "User revoked this specific exception", false, DateTimeOffset.UtcNow));
Check(reloaded.AutomaticCandidate("supplier", correctedSource, ["Acme Other edt 100 ml tester"]) is null, "exact user correction overrides enabled general condition");
var ruleFolder = Path.Combine(root, "learning", "condition-rules");
var historyBeforeRevoke = Directory.GetFiles(ruleFolder, "*.json").Length;
reloaded.TeachDentedTesterRule("supplier", false);
Check(reloaded.AutomaticCandidate("supplier", dented, [tester]) is null, "revoked condition rule no longer authorizes matching");
Check(Directory.GetFiles(ruleFolder, "*.json").Length == historyBeforeRevoke + 1, "revocation preserves learning history");
var damagedRule = Path.Combine(ruleFolder, "zz-invalid.json");
File.WriteAllText(damagedRule, "{invalid");
var rejectedDamagedHistory = false;
try { reloaded.AutomaticCandidate("supplier", dented, [tester]); }
catch (JsonException) { rejectedDamagedHistory = true; }
Check(rejectedDamagedHistory, "damaged rule history blocks automatic matching");
var claims = Path.Combine(root, "claims");
Directory.CreateDirectory(claims);
var claimPath = Path.Combine(claims, "reserved.json");
File.WriteAllText(claimPath, JsonSerializer.Serialize(new { identity = JsonSerializer.Serialize(new object[] { 10, 20, "doc", "supplier", 4, "source" }), status = "reserved_no_retry" }));
Check(GingerClaims.HasReservation(claims, 10, 20, "doc", "supplier", 4, "source"), "previous attempted source identified without retry");
Check(!GingerClaims.HasReservation(claims, 10, 20, "doc", "supplier", 5, "next source"), "unrelated next row may proceed");
Check(!GingerClaims.HasReservation(claims, 10, 20, "other doc", "supplier", 4, "source"), "reservation stays scoped to document");
Check(File.Exists(claimPath), "preflight preserves reservation");
File.WriteAllText(claimPath, "{invalid");
var malformedClaimBlocked = false;
try { GingerClaims.HasReservation(claims, 10, 20, "doc", "supplier", 4, "source"); }
catch (JsonException) { malformedClaimBlocked = true; }
Check(malformedClaimBlocked, "corrupt reservation blocks processing");
Directory.Delete(root, true);

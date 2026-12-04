using System.Text.Json;
using System.Text.Json.Nodes;
using BabyAI.Desktop;

// Linked production planner + explicit-state flow; temporary evidence only.
internal static class RemovalTests
{
    private const string Lesson = "(U) — унисекс, пол товара. SVC — служебная метка.";
    private static int _checks;
    private static void Check(bool value, string label) { _checks++; if (!value) throw new Exception(label); }
    private static async Task Reject(Func<Task> action, string label)
    {
        try { await action(); }
        catch (Exception e) when (e is InvalidDataException or IOException or OperationCanceledException or GingerSearchReviewRequiredException)
        { _checks++; return; }
        throw new Exception("Accepted " + label);
    }
    private static GingerDesktopObservation Observation(string directory, int count = 0)
        => new(directory, JsonSerializer.SerializeToElement(new {
            status = "observed", directory, search_completion_verified = false, process_id = 1234L, row_count = 20,
            source = new { Title = "INITIO Oud For Greatness (U) 90ml EDP SVC", Supplier = "Synthetic", DocumentNumber = "A",
                PriceText = "100", LinkedProductText = "<не указано>", TableHandle = 99L, ObservedRowPosition = 10,
                IdentityVerified = false, CanMatch = false },
            words = new[] { "INITIO", "Oud", "Greatness", "U", "90", "EDP", "SVC" }.Select((word, i) => new {
                Title = word, DescriptionText = word, Checked = true, StateImage = 2, ObservedPosition = i + 1, IdentityVerified = false }),
            candidates = Enumerable.Range(1, count).Select(i => new { Title = "Candidate " + i, ObservedPosition = i, IdentityVerified = false })
        }));
    private static GingerDesktopObservation Change(GingerDesktopObservation input, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(input.Data.GetRawText())!.AsObject(); change(node);
        return new(input.Directory, JsonSerializer.SerializeToElement(node));
    }
    private static GingerDesktopObservation Applied(GingerDesktopObservation input, string word, bool enabled, int count)
        => Change(input, node => {
            var row = node["words"]!.AsArray().Single(row => row!["Title"]!.GetValue<string>() == word)!;
            row["Checked"] = enabled; row["StateImage"] = enabled ? 2 : 0;
            node["candidates"] = JsonSerializer.SerializeToNode(Enumerable.Range(1, count).Select(i => new {
                Title = "Candidate " + i, ObservedPosition = i, IdentityVerified = false }));
        });
    private static JsonElement Response(JsonElement request, string word = "U", string role = "gender")
        => JsonSerializer.SerializeToElement(new {
            ok = true, command = "ginger.search.word.preview", mode = "search_word", enabled = false,
            request_id = request.GetProperty("request_id").GetString(), word, reason = "Расширяю поиск по цитате урока.", can_match = false,
            search_evidence = new {
                version = 2, blocked_reason = (string?)null,
                definitions = new[] {
                    new { term = "(U)", role = "gender", quote = "(U) — унисекс, пол товара." },
                    new { term = "SVC", role = "service", quote = "SVC — служебная метка." }
                },
                proposal = new { request_id = request.GetProperty("request_id").GetString(), word, role, reason = "Цитата объясняет метку." },
                source_evidence = new { origin = "observed_source", derived_by = "host", quote = word }
            }
        });

    internal static async Task RunAsync(string parent)
    {
        var directory = Path.Combine(parent, "removal"); Directory.CreateDirectory(directory);
        var observed = Observation(directory);
        var lessons = new[] { new GingerLearning.LanguageLesson("Synthetic", Lesson, "Пояснения меток.", true,
            DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N")) };
        var current = true;
        GingerSearchWordPlanner Planner(Func<JsonElement, JsonElement> response) => new(
            (request, token) => Task.FromResult(response(request)), _ => lessons,
            token => current ? Task.CompletedTask : throw new OperationCanceledException(), "chat", "run");
        var planner = Planner(request => Response(request));
        var decision = await planner.ChooseAsync(observed, [], default);
        Check(decision.Word == "U" && !decision.Enabled && decision.RequireCurrent is not null, "Grounded gender removal lost binding");
        var saved = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(directory, "search-decision-*.json").Single())).RootElement;
        Check(saved.GetProperty("result").GetProperty("enabled").ValueKind == JsonValueKind.False, "Removal direction not persisted");
        foreach (var mutation in new Action<JsonObject>[] {
            node => node["enabled"] = "false", node => node["enabled"] = null,
            node => node["can_match"] = true, node => node["word"] = "missing",
            node => node["search_evidence"]!["source_evidence"]!["quote"] = "u",
            node => node["search_evidence"]!["proposal"]!["role"] = "variant",
            node => node["search_evidence"]!["proposal"]!["role"] = "unknown",
            node => node["search_evidence"]!["definitions"]![0]!["role"] = "variant",
            node => node["search_evidence"]!["definitions"]![0]!["role"] = "unknown",
            node => node["search_evidence"]!["definitions"]![0]!["quote"] = "(U) — fabricated quote",
            node => node["search_evidence"]!["definitions"] = new JsonArray(),
            node => node["search_evidence"]!["proposal"]!["request_id"] = new string('0', 32)
        }) {
            var count = Directory.GetFiles(directory, "search-decision-*").Length;
            var bad = Planner(request => { var node = JsonNode.Parse(Response(request).GetRawText())!.AsObject(); mutation(node); return JsonSerializer.SerializeToElement(node); });
            await Reject(async () => { await bad.ChooseAsync(observed, [], default); }, "bad removal evidence");
            Check(Directory.GetFiles(directory, "search-decision-*").Length == count, "Invalid removal was persisted");
        }
        foreach (var input in new[] {
            Observation(directory, 2), Applied(observed, "U", false, 0),
            Change(observed, node => node["source"]!["Title"] = "INITIO U Oud For Greatness (U) 90ml EDP SVC"),
            Change(observed, node => { var rows = node["words"]!.AsArray(); var extra = rows[3]!.DeepClone(); extra["ObservedPosition"] = 8; rows.Add(extra); })
        }) await Reject(async () => { await planner.ChooseAsync(input, [], default); }, "count/state/coverage/unique guard");
        await Reject(async () => { await planner.ChooseAsync(observed, [new("U", 0, 0, false)], default); }, "removal replay");
        current = false;
        await Reject(() => decision.RequireCurrent!(default), "stale chat"); current = true;
        var originalLessons = lessons;
        lessons = [lessons[0] with { Enabled = false }];
        await Reject(() => decision.RequireCurrent!(default), "revoked lesson"); lessons = originalLessons;
        var missing = Observation(Path.Combine(directory, "missing"));
        await Reject(async () => { await planner.ChooseAsync(missing, [], default); }, "evidence write failure");

        int choices = 0, inputs = 0, refreshes = 0;
        var histories = new List<JsonElement>();
        var adaptive = Planner(request => { histories.Add(request.Clone()); return ++choices == 1 ? Response(request) : Response(request, "SVC", "service"); });
        var flow = new GingerReasonedFilterFlow();
        var result = await flow.PrepareAsync(observed, adaptive.ChooseAsync,
            (before, token) => { refreshes++; return Task.FromResult(Change(before, _ => { })); },
            (before, word, enabled, token) => { inputs++; Check(!enabled, "Removal became additive input");
                return Task.FromResult(Applied(before, word, enabled, inputs == 1 ? 0 : 2)); }, default);
        Check(result.CandidateCount == 2 && choices == 2 && inputs == 2 && refreshes == 2, "0->0->2 stopped after first zero or replayed input");
        Check(histories[1].GetProperty("history")[0].GetProperty("enabled").ValueKind == JsonValueKind.False, "History lost removal direction");
        Check(result.Words[0].GetProperty("Checked").GetBoolean(), "Identity star was changed");
        Check(!result.Source.GetProperty("CanMatch").GetBoolean(), "Broadening granted matching");

        // Adding an identity star can expose an over-restricting gender star.
        // The explicit-state production path must ask again after that zero.
        var mixedStart = Applied(Observation(directory, 15), "INITIO", false, 15);
        int mixedChoices = 0, mixedInputs = 0;
        var mixed = await new GingerReasonedFilterFlow().PrepareAsync(mixedStart,
            async (before, history, token) => ++mixedChoices == 1
                ? new GingerSearchWordDecision("INITIO", "Synthetic identity decision")
                : await planner.ChooseAsync(before, history, token),
            (before, token) => Task.FromResult(before),
            (before, word, enabled, token) => {
                mixedInputs++;
                Check(enabled == (mixedInputs == 1), "Mixed search lost explicit direction");
                return Task.FromResult(Applied(before, word, enabled, mixedInputs == 1 ? 0 : 2));
            }, default);
        Check(mixed.CandidateCount == 2 && mixedInputs == 2 && mixedChoices == 2, "Add->0->remove stopped at terminal empty");

        var budgetStart = Change(observed, node => {
            node["source"]!["Title"] = "Synthetic G1 G2 G3 G4 G5";
            node["words"] = JsonSerializer.SerializeToNode(Enumerable.Range(1, 5).Select(i => new {
                Title = "G" + i, DescriptionText = "G" + i, Checked = true, StateImage = 2,
                ObservedPosition = i, IdentityVerified = false }));
        });
        var budgetFlow = new GingerReasonedFilterFlow();
        var budgetCurrent = budgetStart;
        int budgetInputs = 0, budgetChoices = 0, budgetRefreshes = 0;
        Func<GingerDesktopObservation, IReadOnlyList<GingerSearchFilterEffect>, CancellationToken, Task<GingerSearchWordDecision>> budgetChoose =
            (before, history, token) => {
                budgetChoices++;
                Check(history.Count == budgetInputs && history.All(effect => !effect.Enabled), "Budget lost complete removal history");
                return Task.FromResult(budgetInputs == 2 && budgetChoices == 3
                    ? new GingerSearchWordDecision(null, "Нужна ручная проверка.", _ => Task.CompletedTask)
                    : new GingerSearchWordDecision("G" + (budgetInputs + 1), "Synthetic cited gender decision", _ => Task.CompletedTask, false));
            };
        Func<GingerDesktopObservation, CancellationToken, Task<GingerDesktopObservation>> budgetRefresh = (before, token) => {
            budgetRefreshes++; return Task.FromResult(before);
        };
        Func<GingerDesktopObservation, string, bool, CancellationToken, Task<GingerDesktopObservation>> budgetApply = (before, word, enabled, token) => {
            budgetInputs++; budgetCurrent = Applied(before, word, enabled, 0); return Task.FromResult(budgetCurrent);
        };
        try { await budgetFlow.PrepareAsync(budgetStart, budgetChoose, budgetRefresh, budgetApply, default); throw new Exception("Zero refusal became empty result"); }
        catch (GingerSearchReviewRequiredException ex) {
            Check(ex.Observation.CandidateCount == 0 && budgetInputs == 2 && budgetRefreshes == 3,
                "Valid null after zero lost its fresh review observation");
        }
        await Reject(async () => { await budgetFlow.PrepareAsync(budgetCurrent, budgetChoose, budgetRefresh, budgetApply, default); }, "four-action budget across calls");
        Check(budgetInputs == 4 && budgetChoices == 5, "Budget reset across calls or asked for fifth input");
        await Reject(async () => { await budgetFlow.PrepareAsync(budgetCurrent, budgetChoose, budgetRefresh, budgetApply, default); }, "exhausted budget reuse");
        Check(budgetInputs == 4 && budgetChoices == 5, "Exhausted budget called model again");

        foreach (var mode in new[] { "source", "words", "count", "cancel", "lesson", "chat", "transition", "other-star", "io" })
        {
            int writes = 0;
            using var cancel = new CancellationTokenSource();
            var one = new GingerReasonedFilterFlow();
            await Reject(async () => {
                await one.PrepareAsync(observed, planner.ChooseAsync,
                    (before, token) => {
                        if (mode == "cancel") cancel.Cancel();
                        if (mode == "lesson") lessons = [lessons[0] with { Enabled = false }];
                        if (mode == "chat") current = false;
                        return Task.FromResult(mode switch {
                            "source" => Change(before, node => node["source"]!["Title"] = "Another item (U)"),
                            "words" => Change(before, node => node["words"]![0]!["DescriptionText"] = "changed"),
                            "count" => Observation(directory, 1), _ => before });
                    }, (before, word, enabled, token) => {
                        writes++;
                        if (mode == "io") throw new IOException("Synthetic unknown input result");
                        return Task.FromResult(mode == "transition" ? before :
                            Change(Applied(before, word, enabled, 2), node => {
                                node["words"]![0]!["Checked"] = false; node["words"]![0]!["StateImage"] = 0;
                            }));
                    }, cancel.Token);
            }, "late removal failure: " + mode);
            Check(writes == (mode is "transition" or "other-star" or "io" ? 1 : 0), "Bad refresh/guard dispatched or retried removal");
            lessons = originalLessons; current = true;
            if (writes == 1)
            {
                await Reject(async () => { await one.PrepareAsync(observed, planner.ChooseAsync,
                    (before, token) => Task.FromResult(before), (before, word, enabled, token) => {
                        writes++; return Task.FromResult(Applied(before, word, enabled, 2)); }, default); }, "uncertain action replay");
                Check(writes == 1, "Uncertain removal was replayed");
            }
        }
        Console.WriteLine($"PASS: {_checks} grounded-removal planner/flow checks; temporary evidence only");
    }
}

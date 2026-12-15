using System.Text.Json;
using System.Text.Json.Nodes;

// Link the production orchestration, flow, evidence writer, deferred store and
// review models verbatim. Replace only external UI/bridge/session boundaries.
// Production data-directory lookups fail unless a fixture supplies a temp root.
namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public readonly record struct Duration(TimeSpan Value);
}
namespace Microsoft.UI.Xaml.Media.Animation
{
    public readonly struct RepeatBehavior { public static RepeatBehavior Forever => new(); }
    public sealed class DoubleAnimation
    {
        public double From { get; set; }
        public double To { get; set; }
        public bool AutoReverse { get; set; }
        public Microsoft.UI.Xaml.Duration Duration { get; set; }
        public TimeSpan BeginTime { get; set; }
        public RepeatBehavior RepeatBehavior { get; set; }
    }
    public sealed class Storyboard
    {
        public List<DoubleAnimation> Children { get; } = [];
        public static void SetTarget(DoubleAnimation animation, object target) { }
        public static void SetTargetProperty(DoubleAnimation animation, string property) { }
        public void Begin() => throw new InvalidOperationException("Native animation is unavailable in this smoke test.");
        public void Stop() { }
    }
}
namespace Windows.UI.ViewManagement
{
    public sealed class UISettings { public bool AnimationsEnabled => false; }
}

namespace BabyAI.Desktop
{
    internal static class Environment
    {
        internal enum SpecialFolder { LocalApplicationData }
        internal static string? SyntheticRoot { get; set; }
        internal static string GetFolderPath(SpecialFolder folder) =>
            folder == SpecialFolder.LocalApplicationData && SyntheticRoot is not null ? SyntheticRoot
                : throw new InvalidOperationException("Real user directories are unavailable in this smoke test.");
    }
    internal static class StartupDiagnostics
    {
        internal static readonly List<(string Message, Exception Error)> Errors = [];
        internal static void Log(string message, Exception error) => Errors.Add((message, error));
    }
    internal sealed class FakeControl
    {
        internal string Text { get; set; } = "";
        internal bool? IsChecked { get; set; }
        internal Microsoft.UI.Xaml.Visibility Visibility { get; set; } = Microsoft.UI.Xaml.Visibility.Collapsed;
    }
    internal enum OrbState { Idle, Thinking, Executing, Error, Done }
    internal enum GingerCompanionPhase { Cancelled, Failed, Completed, Reviewing, Checking, Reading }
    internal sealed class Scenario
    {
        internal static Scenario? Current;
        internal readonly List<GingerDesktopObservation> Rows = [];
        internal readonly List<int> NextPositions = [];
        internal readonly List<GingerDesktopObservation> FilterInputs = [];
        internal readonly Queue<Func<GingerDesktopObservation, GingerDesktopObservation>> FilterReplies = [];
        internal readonly Queue<Func<GingerDesktopObservation, GingerDesktopObservation>> RefreshReplies = [];
        internal readonly List<string> Journal = [];
        internal Action<GingerDesktopObservation>? BeforeNext;
        internal int StartReads, FilterReads, FreshReads, Disposals;
        internal int MaximumNextReads = 3;
        internal bool UseSearchPlanner;
        internal int FilterActions;
        internal GingerDeferredRow? Revisit;
        internal GingerDesktopSession? Session;
        internal GingerDesktopObservation? CurrentObservation;
        internal Func<GingerDesktopObservation, GingerDesktopObservation>? BeforeMatchRead;
        internal Func<int, int>? SelectedAfterMatch;
        internal Func<GingerDesktopObservation, GingerDesktopObservation>? ReadCursor;
        internal Action? AfterVerified;
        internal int ContinuationReads;
        internal readonly List<(int Position, string Candidate)> MatchCalls = [];
        internal readonly List<DateTimeOffset?> MatchDeadlines = [];
        internal readonly List<string> ReceiptDirectories = [];
        internal string? WriterFailure;
        internal int VerifiedCallbacks, GateReads, PriorAttemptChecks;
    }
    internal sealed class GingerDesktopSession : IDisposable
    {
        private readonly Scenario _scenario = Scenario.Current ?? throw new InvalidOperationException("Missing synthetic scenario");
        private readonly GingerReasonedFilterFlow _reasonedFilters = new();
        internal Action<string>? FilterProgress { get; set; }
        internal Action<GingerDesktopObservation, string, string>? MatchVerified { get; set; }
        internal DateTimeOffset? MatchInputDeadlineUtc { get; set; }
        internal int? FilterCandidateTarget { get; init; }
        internal Func<GingerDesktopObservation, IReadOnlyList<GingerSearchFilterEffect>, CancellationToken, Task<GingerSearchWordDecision>>? ChooseSearchWord { get; set; }
        internal string DirectoryPath => Path.GetDirectoryName(_scenario.Rows[0].Directory)!;
        internal GingerDesktopSession() => _scenario.Session = this;
        internal void Record(string text) => _scenario.Journal.Add(text);
        internal Task<GingerDesktopObservation> PrepareFiltersAsync(GingerDesktopObservation observation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _scenario.FilterReads++;
            _scenario.FilterInputs.Add(observation);
            if (_scenario.UseSearchPlanner)
                return _reasonedFilters.PrepareAsync(observation, ChooseSearchWord!,
                    (before, refreshToken) => {
                        refreshToken.ThrowIfCancellationRequested();
                        _scenario.FreshReads++;
                        return Task.FromResult(_scenario.RefreshReplies.Count == 0 ? before : _scenario.RefreshReplies.Dequeue()(before));
                    },
                    (before, word, enabled, actionToken) => {
                        _scenario.FilterActions++;
                        return Task.FromResult(_scenario.FilterReplies.Dequeue()(before));
                    }, token, FilterProgress);
            return Task.FromResult(_scenario.FilterReplies.Count == 0 ? observation : _scenario.FilterReplies.Dequeue()(observation));
        }
        internal Task<GingerDesktopObservation> ObserveAsync(CancellationToken token,
            GingerDesktopObservation? before = null, int? position = null, bool prepareFiltersOnOverflow = false, bool allowScanSearchReview = false)
        {
            token.ThrowIfCancellationRequested();
            if (before is null && position is null && _scenario.CurrentObservation is { } current)
            {
                _scenario.GateReads++;
                return Task.FromResult(_scenario.BeforeMatchRead?.Invoke(current) ?? current);
            }
            if (before is null || position is null)
                throw new InvalidOperationException("Unexpected fresh/empty read in this nonempty-candidate test");
            _scenario.NextPositions.Add(position.Value);
            if (_scenario.NextPositions.Count > _scenario.MaximumNextReads) throw new InvalidOperationException("Unbounded scan");
            _scenario.BeforeNext?.Invoke(before);
            var observed = _scenario.Rows.Single(row => row.Position == position);
            _scenario.CurrentObservation = observed;
            if (observed.SourceQueryMismatch && allowScanSearchReview)
                throw new GingerSearchReviewRequiredException(observed, "Synthetic query mismatch", observed.Directory);
            return observed.NeedsFilters && prepareFiltersOnOverflow
                ? PrepareFiltersAsync(observed, token) : Task.FromResult(observed);
        }
        internal bool HasPriorAttempt(GingerDesktopObservation observation)
        { _scenario.PriorAttemptChecks++; return _scenario.MatchCalls.Any(call => call.Position == observation.Position); }
        internal Task<(GingerChatMatchSnapshot Matched, string ReceiptDirectory)> MatchAsync(
            GingerDesktopObservation before, string candidate, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _scenario.MatchDeadlines.Add(MatchInputDeadlineUtc);
            if (MatchInputDeadlineUtc is not { } deadline || deadline <= DateTimeOffset.UtcNow)
                throw new InvalidOperationException("Batch writer did not receive its current input deadline");
            // The real route must reserve durably before reaching this fake input boundary.
            var reservation = Path.Combine(DirectoryPath, "batch", $"attempt-{before.Position:D4}.json");
            if (!File.Exists(reservation)) throw new InvalidOperationException("Writer reached before durable reservation");
            _scenario.MatchCalls.Add((before.Position, candidate));
            var receipt = Path.Combine(DirectoryPath, "match-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(receipt);
            _scenario.ReceiptDirectories.Add(receipt);
            var oldRows = _scenario.Rows.Select(row => new {
                Selected = row.Position == before.Position, Observation = row.Source
            }).ToArray();
            File.WriteAllText(Path.Combine(receipt, "before.json"), JsonSerializer.Serialize(new {
                process_id = before.ProcessId, rows = oldRows,
                context = new { Products = new { Candidates = before.Candidates.Select(title => new { Title = title }) } }
            }));
            var afterData = JsonNode.Parse(before.Data.GetRawText())!;
            afterData["source"]!["LinkedProductText"] = candidate;
            var after = new GingerDesktopObservation(before.Directory, JsonSerializer.SerializeToElement(afterData));
            var selected = _scenario.SelectedAfterMatch?.Invoke(before.Position) ?? before.Position;
            var newRows = _scenario.Rows.Select(row => new {
                Selected = row.Position == selected,
                Observation = row.Position == before.Position ? after.Source : row.Source
            }).ToArray();
            // Mirror PS pipeline serialization: one row is an object, multiple rows an array.
            File.WriteAllText(Path.Combine(receipt, "after.json"), newRows.Length == 1
                ? JsonSerializer.Serialize(newRows[0]) : JsonSerializer.Serialize(newRows));
            var result = JsonSerializer.SerializeToElement(new {
                status = _scenario.WriterFailure == "unknown-result" ? "unknown" : "matched_verified",
                source_position = before.Position, candidate, verified_in_ginger = true, document_closed = false
            });
            File.WriteAllText(Path.Combine(receipt, "result.json"), result.GetRawText());
            if (_scenario.WriterFailure == "other-row-changed")
            {
                var corrupted = JsonNode.Parse(File.ReadAllText(Path.Combine(receipt, "after.json")))!;
                corrupted[1]!["Observation"]!["LinkedProductText"] = "Unrelated write";
                File.WriteAllText(Path.Combine(receipt, "after.json"), corrupted.ToJsonString());
            }
            // Exercise real result and full-table validators, not a canned success callback.
            GingerBatchPermit.RequireWriterReceipt(receipt, result, before.Position, candidate);
            GingerBatchPermit.VerifyReceipt(ReceiptRow(before), candidate, receipt, before.Source.GetProperty("PriceText").GetString());
            _scenario.VerifiedCallbacks++;
            MatchVerified?.Invoke(before, candidate, receipt);
            _scenario.Rows[before.Position - 1] = after;
            _scenario.CurrentObservation = _scenario.Rows.Single(row => row.Position == selected);
            _scenario.AfterVerified?.Invoke();
            return Task.FromResult((MainWindow.MatchSnapshot(after), receipt));
        }
        internal Task<GingerDesktopObservation> ReadAfterMatchAsync(GingerDesktopObservation before,
            string receiptDirectory, CancellationToken token, bool allowScanSearchReview = false)
        {
            _scenario.ContinuationReads++;
            token.ThrowIfCancellationRequested();
            if (_scenario.WriterFailure == "after-verified")
                throw new IOException("Synthetic follow-up observation failed after verified writer receipt");
            var current = _scenario.CurrentObservation!;
            var fresh = _scenario.ReadCursor?.Invoke(current) ?? current;
            var observedRows = _scenario.Rows.Select(row => new {
                Selected = row.Position == fresh.Position,
                Observation = row.Position == fresh.Position ? fresh.Source : row.Source
            }).ToArray();
            File.WriteAllText(Path.Combine(fresh.Directory, "before.json"), JsonSerializer.Serialize(new {
                process_id = fresh.ProcessId, rows = observedRows
            }));
            GingerBatchPermit.RequireContinuation(ReceiptRow(before), receiptDirectory, ReceiptRow(fresh),
                fresh.Source.GetProperty("PriceText").GetString(), fresh.Source.GetProperty("LinkedProductText").GetString());
            _scenario.CurrentObservation = fresh;
            if (fresh.SourceQueryMismatch && allowScanSearchReview)
                throw new GingerSearchReviewRequiredException(fresh, "Synthetic query mismatch", fresh.Directory);
            return Task.FromResult(fresh);
        }
        private static GingerChatScanRow ReceiptRow(GingerDesktopObservation value) => new(
            new(value.Supplier, value.Document, value.Position, value.Title, value.Linked,
                value.NeedsFilters || value.SourceQueryMismatch ? [] : value.Candidates),
            value.Count, value.ProcessId, value.TableHandle, value.Directory);
        public void Dispose() => _scenario.Disposals++;
    }
    internal sealed class FakeBridge
    {
        internal readonly Queue<Func<JsonElement>> Replies = [];
        internal readonly List<(string Supplier, string Source, string Lesson, string[] Candidates)> Comparisons = [];
        internal int LegacyLessonPreviews;
        internal readonly List<(string ChatId, string Message, string Reply)> History = [];
        internal readonly List<JsonElement> SearchRequests = [];
        internal Func<JsonElement, JsonElement>? SearchReply;
        internal readonly List<(string Query, string ImageUrl, bool AllowPublicWeb)> ResearchRequests = [];
        internal Func<string, CancellationToken, Task<JsonElement>>? ResearchReply;
        internal string CurrentChat = "chat-current";
        internal bool FailNavigation;
        internal int IntentCalls;
        internal Task<JsonElement> NavigationAsync(string command) => FailNavigation
            ? throw new IOException("Synthetic chat identity read failed")
            : command == "chat.current"
                ? Task.FromResult(JsonSerializer.SerializeToElement(new { active_chat_id = CurrentChat }))
                : throw new InvalidOperationException("Unexpected navigation: " + command);
        internal Task<JsonElement> PreviewGingerLessonAsync(string supplier, string source, string lesson,
            IEnumerable<string> candidates, CancellationToken token)
        {
            LegacyLessonPreviews++;
            throw new InvalidOperationException("Scan must use the explicit comparison route, not manual lesson preview");
        }
        internal Task<JsonElement> CompareGingerCandidatesAsync(string supplier, string source, string lesson,
            IEnumerable<string> candidates, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Comparisons.Add((supplier, source, lesson, candidates.ToArray()));
            return Task.FromResult(Replies.Dequeue()());
        }
        internal Task<JsonElement> PreviewGingerIntentAsync(string message, CancellationToken token)
        {
            IntentCalls++;
            throw new InvalidOperationException("Intent model is unavailable in this scan test");
        }
        internal Task<JsonElement> PreviewGingerSearchWordAsync(JsonElement request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            SearchRequests.Add(request.Clone());
            return Task.FromResult(SearchReply?.Invoke(request) ??
                throw new InvalidOperationException("Search model requires an explicit response in this scan test"));
        }
        internal Task RecordGingerChatAsync(string chatId, string message, string reply)
        {
            History.Add((chatId, message, reply));
            return Task.CompletedTask;
        }
        internal Task<JsonElement> ResearchGingerProductAsync(string query, string imageUrl,
            CancellationToken token, bool allowPublicWeb = false)
        {
            token.ThrowIfCancellationRequested();
            ResearchRequests.Add((query, imageUrl, allowPublicWeb));
            return ResearchReply?.Invoke(query, token)
                ?? throw new InvalidOperationException("No product-research response configured; real network is unavailable in this smoke test");
        }
    }
    internal sealed class GingerProgressTurn
    {
        internal readonly List<(GingerChatStage Stage, string Text)> Stages = [];
        internal string Summary = "", Details = "";
        internal bool Finished;
        internal string Transcript => Summary + "\n" + Details;
        internal void Report(GingerChatStage stage, string text) => Stages.Add((stage, text));
        internal readonly List<(GingerChatMatchStage Stage, string Text)> MatchStages = [];
        internal void Report(GingerChatMatchStage stage, string text) => MatchStages.Add((stage, text));
        internal void Finish(string summary, string details, string? failureStatus)
        { Summary = summary; Details = details; Finished = true; }
    }
    internal sealed record FakeConfirmation(GingerDesktopSession Session, GingerDesktopObservation Observation,
        string ChatId, string Candidate);

    public sealed partial class MainWindow
    {
        private bool _busy, _gingerRunning;
        private bool _gingerChatReconciling;
        private bool _gingerDialogOpen = false, _agentsDialogOpen = false;
        private CancellationTokenSource? _chatCancellation, _gingerCancellation;
        private int _chatGeneration;
        private string? _selectedChatId = "chat-current";
        private readonly FakeBridge _bridge;
        private readonly FakeControl ApprovalCard = new(), MessageBox = new(), ReplyText = new(), CoreStatusText = new();
        private readonly FakeControl GingerChatStageText = new(), GingerChatActivity = new();
        private readonly FakeControl GingerStepDot1 = new(), GingerStepDot2 = new(), GingerStepDot3 = new();
        private readonly FakeControl GingerProductAutoResearch = new();
        private FakeConfirmation? _gingerChatConfirmation;
        internal GingerChatAnswerReview? ShownReview;
        internal GingerChatLessonReview? ShownLesson;
        internal readonly List<GingerChatAnswerReview> ReviewShows = [];
        internal readonly List<GingerChatLessonReview> LessonShows = [];
        internal readonly List<FakeConfirmation> ConfirmationOffers = [];
        internal readonly List<(GingerChatTaskState State, int Deferred)> Outcomes = [];
        internal string LastStatus = "";
        internal readonly List<GingerNotificationKind> Notifications = [];
        internal readonly List<(string Role, string Text)> Conversation = [];
        internal GingerProgressTurn Progress = new();
        internal bool CaptureMode;
        internal string? ResearchSource;
        internal bool Busy => _busy;
        internal bool Running => _gingerRunning;
        internal bool Reconciling => _gingerChatReconciling;
        internal bool HasCancellation => _chatCancellation is not null || _gingerCancellation is not null;
        internal FakeConfirmation? Confirmation => _gingerChatConfirmation;
        internal void CancelRun() => _gingerCancellation?.Cancel();
        internal void EnableProductResearch(bool? value = true) => GingerProductAutoResearch.IsChecked = value;
        internal MainWindow(FakeBridge bridge) => _bridge = bridge;
        internal Task RunAsync(GingerDeferredRow? revisit = null) => RunGingerFromChatAsync(
            "Продолжи сопоставление", expectedChatId: "chat-current", revisit: revisit);
        internal Task<bool> RouteAsync(string message) => TryRouteGingerFromChatAsync(message);
        internal Task RunBatchAsync(GingerBatchRequest request) => RunGingerFromChatAsync(
            "Synthetic explicitly scoped batch", expectedChatId: "chat-current", batchRequest: request);
        internal static GingerChatMatchSnapshot MatchSnapshot(GingerDesktopObservation value) => new(
            value.ProcessId, value.TableHandle, value.Count, value.Source.GetProperty("PriceText").GetString()!,
            value.Source.GetProperty("LinkedProductText").GetString()!,
            new(value.Supplier, value.Document, value.Position, value.Title, value.Linked, value.Candidates));
        internal void SeedOldCards(GingerChatAnswerReview review, GingerChatLessonReview lesson)
        {
            ShownReview = review; ShownLesson = lesson;
            _gingerChatConfirmation = new(null!, Scenario.Current!.Rows[0], "old-chat", "Old candidate");
        }
        private void InvalidateGingerChatContext()
        {
            ShownReview?.Invalidate(); ShownLesson?.Invalidate();
            ShownReview = null; ShownLesson = null; _gingerChatConfirmation = null;
        }
        private void StopVoiceListening(bool updateUi) { }
        private void SetBusy(bool busy, bool canStop = false) => _busy = busy;
        private void AppendConversation(string role, string text) => Conversation.Add((role, text));
        private void ApplyState(OrbState state) { }
        private void SetGingerPhase(GingerCompanionPhase phase) { }
        private void SaveGingerLogLine(string text) { }
        private void SetGingerCaptureMode(bool enabled) => CaptureMode = enabled;
        private GingerProgressTurn CreateGingerProgressTurn() => Progress;
        private Task<bool> TryRouteGingerFollowUpAsync(string message) => Task.FromResult(false);
        private void ClearGingerFollowUp() { }
        private Task<GingerDesktopObservation> ReadGingerChatStartAsync(GingerDesktopSession session,
            GingerDeferredRow? revisit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var scenario = Scenario.Current!;
            scenario.StartReads++;
            scenario.Revisit = revisit;
            var observed = scenario.Rows[0];
            scenario.CurrentObservation = observed;
            return observed.NeedsFilters ? session.PrepareFiltersAsync(observed, token) : Task.FromResult(observed);
        }
        private void ShowBottleResearch(string chatId, string source) => ResearchSource = source;
        private void ShowGingerChatReview(GingerChatAnswerReview review)
        { ShownReview = review; ReviewShows.Add(review); }
        private void ShowGingerChatLesson(GingerChatLessonReview lesson)
        { ShownLesson = lesson; LessonShows.Add(lesson); }
        private string OfferGingerChatMatch(GingerDesktopSession session, GingerDesktopObservation observation,
            string chatId, string candidate)
        {
            _gingerChatConfirmation = new(session, observation, chatId, candidate);
            ConfirmationOffers.Add(_gingerChatConfirmation);
            return "Synthetic confirmation offered; no Ginger action or permission granted.";
        }
        private void RecordGingerTaskResult(string? chatId, string runId, DateTimeOffset started,
            GingerChatTaskState state, int deferred, string summary, int? verifiedCount = null)
        {
            Outcomes.Add((state, deferred));
            if (chatId is null) return;
            var result = new GingerChatTaskResult(chatId, runId, started, DateTimeOffset.UtcNow, state, deferred, summary, verifiedCount);
            LastStatus = GingerChatTaskStatusFormatter.Format(result);
        }
        private Task RefreshGingerDeferredRowsAsync() => Task.CompletedTask;
        private void NotifyGingerOutcome(GingerNotificationKind kind, string? chatId) => Notifications.Add(kind);
    }
}

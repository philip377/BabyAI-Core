using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private Storyboard? _gingerStepAnimation;

    private void ShowGingerChatStep(string text, bool active)
    {
        _gingerStepAnimation?.Stop();
        _gingerStepAnimation = null;
        GingerChatStageText.Text = text;
        GingerChatActivity.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ReplyText.Text = text;
        if (!active || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var animation = new Storyboard();
        var dots = new[] { GingerStepDot1, GingerStepDot2, GingerStepDot3 };
        for (var i = 0; i < dots.Length; i++)
        {
            var pulse = new DoubleAnimation
            {
                From = 0.25, To = 1, AutoReverse = true,
                Duration = new Duration(TimeSpan.FromMilliseconds(450)),
                BeginTime = TimeSpan.FromMilliseconds(i * 120),
                RepeatBehavior = RepeatBehavior.Forever
            };
            Storyboard.SetTarget(pulse, dots[i]);
            Storyboard.SetTargetProperty(pulse, "Opacity");
            animation.Children.Add(pulse);
        }
        _gingerStepAnimation = animation;
        animation.Begin();
    }

    private async Task<bool> TryRouteGingerFromChatAsync(string message)
    {
        // Only the current, directly submitted user message can request a batch.
        // History, model interpretations and contextual "continue" stay previews.
        if (GingerBatchRequest.TryParse(message, DateTimeOffset.Now, out var batchRequest, out var batchRejection))
        {
            await RunGingerFromChatAsync(message, batchRequest: batchRequest);
            return true;
        }
        // A recognized explicit command with an invalid deadline must never be
        // reinterpreted by the model or downgraded to a fresh preview/continuation.
        if (batchRejection is null)
        {
            if (await TryRouteGingerFollowUpAsync(message)) return true;
            if (GingerChatIntent.IsStart(message))
            {
                await RunGingerFromChatAsync(message);
                return true;
            }
            if (!GingerChatIntent.MayNeedReview(message)) return false;
        }
        if (_busy || _gingerRunning || _gingerDialogOpen || _agentsDialogOpen ||
            ApprovalCard.Visibility == Visibility.Visible)
        {
            ReplyText.Text = "Сначала заверши текущее действие или закрой окно агента.";
            return true;
        }

        StopVoiceListening(updateUi: false);
        _chatCancellation?.Dispose();
        using var cancellation = new CancellationTokenSource();
        _chatCancellation = cancellation;
        var generation = Interlocked.Increment(ref _chatGeneration);
        var selectedChat = _selectedChatId;
        string? chatId = null;
        var route = GingerChatRoute.Other;
        string? reply = null;
        SetBusy(true, canStop: true);
        ApplyState(batchRejection is null ? OrbState.Thinking : OrbState.Idle);
        CoreStatusText.Text = batchRejection is null ? "Core: понимаю задание" : "Core: подключён";
        ShowGingerChatStep(batchRejection ?? "Понимаю задание. Компьютером пока не управляю…", batchRejection is null);
        try
        {
            chatId = (await _bridge.NavigationAsync("chat.current")).GetProperty("active_chat_id").GetString();
            cancellation.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(chatId))
                throw new InvalidDataException("Не удалось определить текущий чат.");
            if (batchRejection is not null) reply = batchRejection;
            else route = await GingerChatIntent.ResolveAsync(message, _bridge.PreviewGingerIntentAsync, cancellation.Token);
            var currentChat = (await _bridge.NavigationAsync("chat.current")).GetProperty("active_chat_id").GetString();
            cancellation.Token.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _chatGeneration) || selectedChat != _selectedChatId || chatId != currentChat)
                throw new OperationCanceledException("Чат изменился; результат разбора не применяется.");
            if (route == GingerChatRoute.Clarify)
                reply = "Задание требует уточнения. Сейчас из чата можно подготовить кандидатов для текущей " +
                    "выделенной строки Ginger. Выбор другого товара, поставщика или количества строк ещё не поддержан. " +
                    "Работа с Ginger не запускалась.";
        }
        catch (OperationCanceledException)
        {
            reply = "Разбор задания остановлен. Ginger не запущен.";
        }
        catch (Exception ex)
        {
            // The deadline rejection was established locally; a history/bridge
            // failure does not make that known reason disappear.
            reply = batchRejection ?? "Не удалось разобрать задание. Ginger не запущен. " + ex.Message;
            StartupDiagnostics.Log("Ginger chat intent failed", ex);
        }
        finally
        {
            if (ReferenceEquals(_chatCancellation, cancellation)) _chatCancellation = null;
            ShowGingerChatStep(reply ?? "Разбор задания завершён.", false);
            CoreStatusText.Text = "Core: подключён";
            ApplyState(OrbState.Idle);
            SetBusy(false);
        }
        if (reply is not null)
        {
            ClearGingerFollowUp();
            // A failed, unclear or cancelled interpretation never falls through
            // to the general agent with a half-understood executable request.
            if (selectedChat != _selectedChatId) return true;
            AppendConversation("Вы", message);
            AppendConversation("UNIX", reply);
            MessageBox.Text = string.Empty;
            SetBusy(true);
            try
            {
                if (chatId is not null) await _bridge.RecordGingerChatAsync(chatId, message, reply);
            }
            catch (Exception ex) { StartupDiagnostics.Log("Ginger intent history failed", ex); }
            finally { SetBusy(false); }
            return true;
        }
        if (route == GingerChatRoute.Other) return false;
        await RunGingerFromChatAsync(message, expectedChatId: chatId);
        return true;
    }

    private async Task RunGingerFromChatAsync(string message, string? expectedChatId = null,
        GingerDeferredRow? revisit = null, GingerBatchRequest? batchRequest = null)
    {
        if (_busy || _gingerRunning || _gingerDialogOpen || _agentsDialogOpen) return;
        if (ApprovalCard.Visibility == Visibility.Visible)
        {
            ReplyText.Text = "Сначала подтверди или отклони ожидающее действие.";
            return;
        }
        using var cancellation = new CancellationTokenSource();
        if (batchRequest is not null)
        {
            var remaining = batchRequest.DeadlineUtc - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero || revisit is not null)
            {
                ReplyText.Text = "Срок задания истёк или выбран ручной разбор одной строки. Автоматический проход не запущен.";
                return;
            }
            cancellation.CancelAfter(remaining);
        }
        InvalidateGingerChatContext();
        StopVoiceListening(updateUi: false);
        _chatCancellation?.Dispose();
        _chatCancellation = _gingerCancellation = cancellation;
        _gingerRunning = true;
        var transcript = new StringBuilder();
        var taskRunId = Guid.NewGuid().ToString("N");
        var taskStarted = DateTimeOffset.UtcNow;
        var taskState = GingerChatTaskState.Failed;
        GingerProgressTurn? progress = null;
        var summary = "Подготовка остановлена. Подробности доступны ниже.";
        string? failureStatus = null;
        var deferred = new List<string>();
        string? deferredContext = null;
        GingerDesktopSession? session = null;
        GingerDesktopObservation? observation = null;
        string? proposedCandidate = null;
        GingerChatAnswerReview? review = null;
        string? reviewObservationDirectory = null;
        string? chatId = null;
        GingerBatchPermit? batchPermit = null;
        string? comparisonLearningState = null;
        string? verifiedReceipt = null;
        var notificationKind = GingerNotificationKind.Failed;
        var productResearch = new GingerProductResearchRun(GingerProductAutoResearch.IsChecked == true);
        var productResearchChat = _selectedChatId;
        var productResearchGeneration = Volatile.Read(ref _chatGeneration);
        static GingerChatItem Item(GingerDesktopObservation value) => new(
            value.Supplier, value.Document, value.Position, value.Title, value.Linked, value.Candidates);
        void Report(GingerChatStage stage, string text)
        {
            transcript.AppendLine(text);
            session?.Record(text);
            SaveGingerLogLine(text);
            progress?.Report(stage, text);
            // The card owns the active step animation; do not show the legacy dots as well.
            ShowGingerChatStep(text, false);
            SetGingerPhase(stage switch
            {
                GingerChatStage.Cancelled => GingerCompanionPhase.Cancelled,
                GingerChatStage.Failed => GingerCompanionPhase.Failed,
                GingerChatStage.Completed => GingerCompanionPhase.Completed,
                GingerChatStage.Review or GingerChatStage.Empty => GingerCompanionPhase.Reviewing,
                GingerChatStage.Comparing => GingerCompanionPhase.Checking,
                _ => GingerCompanionPhase.Reading
            });
            ApplyState(stage switch
            {
                GingerChatStage.Failed => OrbState.Error,
                GingerChatStage.Cancelled => OrbState.Idle,
                GingerChatStage.Completed => OrbState.Done,
                GingerChatStage.Review or GingerChatStage.Empty => OrbState.Done,
                GingerChatStage.Comparing => OrbState.Thinking,
                _ => OrbState.Executing
            });
        }
        async Task ResearchProduct(GingerDesktopObservation row, CancellationToken token)
        {
            if (row.Linked || !productResearch.TryReserve(row.Title, out var query)) return;
            async Task RequireCurrent()
            {
                token.ThrowIfCancellationRequested();
                if (chatId is null || productResearchChat != _selectedChatId ||
                    productResearchGeneration != Volatile.Read(ref _chatGeneration) ||
                    !ReferenceEquals(_gingerCancellation, cancellation) || observation?.Directory != row.Directory ||
                    (await _bridge.NavigationAsync("chat.current")).GetProperty("active_chat_id").GetString() != chatId)
                    throw new OperationCanceledException("Контекст интернет-проверки изменился.");
                token.ThrowIfCancellationRequested();
            }
            try
            {
                await RequireCurrent();
                SetGingerCaptureMode(false);
                Report(GingerChatStage.Comparing, $"Изучаю спорный товар в интернете: {query}. Собираю источники для разбора.");
                var raw = await _bridge.ResearchGingerProductAsync(query, "", token, allowPublicWeb: true);
                await RequireCurrent();
                var reference = GingerBottleResearch.Parse(raw, query, "ginger.product.research");
                // Local evidence is bound to this observed row, never merged into
                // lessons/comparisons/permits. Remote text stays out of task history.
                var path = Path.Combine(row.Directory, "product-research-" + Guid.NewGuid().ToString("N") + ".json");
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new {
                    chat_id = chatId, run_id = taskRunId, source = row.Title,
                    document = row.Document, position = row.Position, result = raw
                }), token);
                await RequireCurrent();
                var available = reference.Status == "sources" && reference.Excerpts.Count > 0;
                Report(GingerChatStage.Review, available
                    ? $"Справка о товаре сохранена: {reference.Sources.Count} источников, {reference.Excerpts.Count} выдержек. " +
                      $"Для просмотра отправь «Изучи товар {query}». Позиция остаётся для разбора; интернет-справка не подтверждает пару."
                    : "Интернет-проверка не дала подтверждённых выдержек. Позиция остаётся для разбора; проход продолжается по прежним условиям.");
                session?.Record("Справочные интернет-источники строки: " + path);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                token.ThrowIfCancellationRequested();
                Report(GingerChatStage.Review, "Интернет-проверка недоступна. Товар оставлен для разбора; результат сопоставления не изменён.");
                StartupDiagnostics.Log("Ginger product research failed", ex);
            }
        }
        try
        {
            SetBusy(true, canStop: true);
            AppendConversation("Вы", message);
            MessageBox.Text = string.Empty;
            progress = CreateGingerProgressTurn();
            chatId = (await _bridge.NavigationAsync("chat.current")).GetProperty("active_chat_id").GetString();
            cancellation.Token.ThrowIfCancellationRequested();
            if (expectedChatId is not null && chatId != expectedChatId)
                throw new OperationCanceledException("Чат изменился после разбора задания.");
            if (string.IsNullOrWhiteSpace(chatId))
                throw new InvalidDataException("Не удалось определить чат для сохранения отложенных строк.");
            if (revisit is not null && GingerChatItem.SupplierExclusion(revisit.Title) is { } savedMark)
            {
                summary = $"Строка {revisit.Position} пропущена по метке {savedMark} в сохранённом названии. Снимок доступен в отложенных позициях.";
                taskState = GingerChatTaskState.Skipped;
                notificationKind = GingerNotificationKind.RunFinished;
                Report(GingerChatStage.Completed, summary);
                return;
            }
            session = new GingerDesktopSession { FilterCandidateTarget = GingerChatPreparation.MaxCandidates };
            session.FilterProgress = text => Report(GingerChatStage.Filtering, text);
            var searchGeneration = Volatile.Read(ref _chatGeneration);
            var searchSelectedChat = _selectedChatId;
            async Task RequireSearchRun(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var currentChat = (await _bridge.NavigationAsync("chat.current")).GetProperty("active_chat_id").GetString();
                token.ThrowIfCancellationRequested();
                if (searchGeneration != Volatile.Read(ref _chatGeneration) || searchSelectedChat != _selectedChatId ||
                    chatId != currentChat || !ReferenceEquals(_gingerCancellation, cancellation))
                    throw new OperationCanceledException("Чат или запуск изменился. Выбор звёздочки не применяется.");
            }
            var searchPlanner = new GingerSearchWordPlanner(_bridge.PreviewGingerSearchWordAsync,
                supplier => new GingerLearning().ReadLanguageLessons(supplier), RequireSearchRun, chatId!, taskRunId);
            session.ChooseSearchWord = async (before, effects, token) =>
            {
                // Overflow can request a word before the scan sees the row. Refuse
                // the filter and let the usual fresh read verify the source first.
                if (GingerChatItem.SupplierExclusion(before.Title) is { } mark)
                    return new GingerSearchWordDecision(null, $"Поиск пропущен по метке {mark}.", RequireSearchRun);
                Report(GingerChatStage.Filtering, "Проверяю допустимые слова поиска; при необходимости обращаюсь к Qwen…");
                return await searchPlanner.ChooseAsync(before, effects, token);
            };
            static GingerChatScanRow Row(GingerDesktopObservation value) => new(Item(value), value.Count,
                value.Data.GetProperty("process_id").GetInt64(), value.Source.GetProperty("TableHandle").GetInt64(), value.Directory);
            async Task<GingerChatScanRow> ObserveForScan(Func<Task<GingerDesktopObservation>> action, CancellationToken token)
            {
                try
                {
                    observation = await action();
                    token.ThrowIfCancellationRequested();
                    return Row(observation);
                }
                catch (GingerSearchReviewRequiredException ex) when (revisit is null)
                {
                    token.ThrowIfCancellationRequested();
                    observation = ex.Observation;
                    // Initial preparation and Next may both encounter overflow.
                    // Keep the actual row from the signal, never the prior row.
                    var item = new GingerChatItem(observation.Supplier, observation.Document, observation.Position,
                        observation.Title, observation.Linked, observation.NeedsFilters || observation.SourceQueryMismatch ? [] : observation.Candidates);
                    return new(item, observation.Count, observation.ProcessId, observation.TableHandle,
                        observation.Directory, new(ex.Reason, observation.SourceQueryMismatch ? null : observation.CandidateCount, ex.EvidenceDirectory));
                }
            }
            async Task<GingerChatScanRow> Read(CancellationToken token)
            {
                SetGingerCaptureMode(true);
                return await ObserveForScan(() => ReadGingerChatStartAsync(session, revisit, token), token);
            }
            async Task<GingerChatScanRow> Filter(GingerChatScanRow before, CancellationToken token)
            {
                if (observation?.Directory != before.ObservationDirectory)
                    throw new InvalidDataException("Наблюдение строки изменилось до подготовки фильтров.");
                var current = observation;
                return await ObserveForScan(async () =>
                {
                    var prepared = await session.PrepareFiltersAsync(current, token);
                    // Even a plan with no new stars needs a fresh read before deferring.
                    return prepared.Candidates.Length == 0 ? await session.ObserveAsync(token) : prepared;
                }, token);
            }
            async Task<GingerChatComparison> Compare(GingerChatItem item, CancellationToken token)
            {
                review?.Invalidate();
                review = null;
                reviewObservationDirectory = null;
                proposedCandidate = null;
                var compared = observation ?? throw new InvalidDataException("Нет наблюдения для сравнения.");
                if (compared.Supplier != item.Supplier || compared.Document != item.Document ||
                    compared.Position != item.Position || compared.Title != item.Title ||
                    !compared.Candidates.SequenceEqual(item.Candidates, StringComparer.Ordinal))
                    throw new InvalidDataException("Наблюдение изменилось до сравнения кандидатов.");
                SetGingerCaptureMode(false);
                if (batchRequest is not null) comparisonLearningState = BatchLearningState(item.Supplier);
                var lessons = new GingerLearning().ReadLanguageLessons(item.Supplier);
                var lesson = GingerLearning.ComposeLanguageLessons(lessons);
                if (batchRequest is not null && comparisonLearningState != BatchLearningState(item.Supplier))
                    throw new InvalidDataException("Уроки изменились во время подготовки сравнения. Нужно новое чтение.");
                var candidates = item.Candidates.ToArray();
                var result = await _bridge.CompareGingerCandidatesAsync(item.Supplier, item.Title,
                    lesson, candidates, token);
                token.ThrowIfCancellationRequested();
                var report = JsonSerializer.SerializeToElement(new {
                    request = new { supplier = item.Supplier, source = item.Title, lesson, candidates, identity_first = true }, result
                });
                var formatted = FormatGingerChatProposal(result);
                // Preserve every completed answer before a possible deferral or next-row input.
                // Validation or disk failure stops the scan; it is never treated as ambiguity.
                var reportPath = await Task.Run(() => GingerChatComparisonEvidence.Save(compared.Directory, report), token);
                token.ThrowIfCancellationRequested();
                session.Record("Полный отчёт сравнения сохранён: " + reportPath);
                proposedCandidate = result.GetProperty("candidate").GetString();
                if (proposedCandidate is not null && GingerChatItem.IsDeferredMark(proposedCandidate))
                {
                    proposedCandidate = null;
                    return new("Позиция с пометкой МАРКА отложена по правилу пользователя.", null);
                }
                if (proposedCandidate is not null &&
                    GingerSupplierGender.Read(item.Title, lesson)?.Compatible(proposedCandidate) is false)
                {
                    proposedCandidate = null;
                    formatted += "\nПол в карточке не подтверждён обозначением поставщика. Пара оставлена для ручного разбора.";
                }
                if (proposedCandidate is null) await ResearchProduct(compared, token);
                if (batchRequest is not null && proposedCandidate is not null)
                {
                    var latestPair = new GingerLearning().Read().LastOrDefault(pair =>
                        pair.Supplier == item.Supplier && pair.Source == item.Title);
                    var revoked = latestPair is not null &&
                        (!latestPair.AllowAutomatic || latestPair.Candidate != proposedCandidate);
                    if (revoked || !GingerAutomaticComparison.IsEligible(result, item.Title, candidates, proposedCandidate, lesson))
                    {
                        proposedCandidate = null;
                        formatted += "\nДля автоматического сопоставления недостаточно подтверждений или сохранён запрет пользователя. Позиция оставлена для ручного разбора.";
                    }
                }
                review = new GingerChatAnswerReview(chatId!, report);
                reviewObservationDirectory = compared.Directory;
                return new(formatted, proposedCandidate);
            }
            string proposal;
            GingerChatScanResult? scan = null;
            GingerChatBatchExecution? batch = null;
            if (batchRequest is not null)
            {
                batch = new(first =>
                {
                    batchRequest.RequireStartingPosition(first.Item.Position);
                    batchPermit = GingerBatchPermit.Create(Path.Combine(session.DirectoryPath, "batch"),
                        chatId!, taskRunId, first, batchRequest.Count, batchRequest.DeadlineUtc, limitVisitedRows: batchRequest.LimitVisitedRows);
                    session.Record(batchRequest.LimitVisitedRows
                        ? $"Пользователь разрешил контрольный проход: до {batchRequest.Count} строк начиная со строки {first.Item.Position}, включая пропуски. Срок {batchRequest.DeadlineUtc.ToLocalTime():HH:mm}."
                        : $"Пользователь разрешил один автоматический проход текущего прайса: до {batchRequest.Count} проверенных сопоставлений, срок {batchRequest.DeadlineUtc.ToLocalTime():HH:mm}. Спорные строки не входят в счётчик.");
                    return batchPermit;
                }, async (before, candidate, token) =>
                {
                    await RequireSearchRun(token);
                    var original = observation ?? throw new InvalidDataException("Нет исходного наблюдения пары.");
                    if (original.Directory != before.ObservationDirectory || comparisonLearningState is null ||
                        comparisonLearningState != BatchLearningState(before.Item.Supplier))
                        throw new InvalidDataException("Наблюдение или уроки изменились после сравнения. Автоматическое сопоставление остановлено.");
                    var permit = batchPermit ?? throw new InvalidOperationException("Нет разрешения на текущий прайс.");
                    verifiedReceipt = null;
                    session.MatchVerified = (source, chosen, receipt) =>
                    {
                        if (source.Directory != original.Directory || chosen != candidate)
                            throw new InvalidDataException("Подтверждение результата относится к другой паре.");
                        permit.RecordVerified(before, chosen, receipt);
                        verifiedReceipt = receipt;
                    };
                    GingerChatMatchSnapshot? matched = null;
                    try
                    {
                        var gate = new GingerChatMatchGate(MatchSnapshot(original), chatId!, candidate);
                        await gate.RunAsync(chatId!, async readToken =>
                        {
                            await RequireSearchRun(readToken);
                            SetGingerCaptureMode(true);
                            return MatchSnapshot(await session.ObserveAsync(readToken));
                        }, () => session.HasPriorAttempt(original), async matchToken =>
                        {
                            await RequireSearchRun(matchToken);
                            permit.RequireReserved(chatId!, taskRunId, before, candidate);
                            if (comparisonLearningState != BatchLearningState(before.Item.Supplier))
                                throw new InvalidDataException("Уроки изменились перед сопоставлением.");
                            // Preserve the original permit deadline through the slow writer
                            // preflight, down to its final native input boundary.
                            session.MatchInputDeadlineUtc = permit.ExpiresUtc;
                            _gingerChatReconciling = true;
                            var result = await session.MatchAsync(original, candidate, matchToken);
                            if (result.ReceiptDirectory != verifiedReceipt)
                                throw new InvalidDataException("Проверенная квитанция отличается от учтённой в проходе.");
                            matched = result.Matched;
                            return matched;
                        }, (stage, text) =>
                        {
                            transcript.AppendLine(text);
                            session.Record(text);
                            progress?.Report(stage, text);
                            ReplyText.Text = text;
                        }, token);
                    }
                    finally
                    {
                        _gingerChatReconciling = false;
                        session.MatchVerified = null;
                        session.MatchInputDeadlineUtc = null;
                    }
                    if (matched is null || verifiedReceipt is null)
                        throw new InvalidDataException("Нет проверенного результата сопоставления. Повтор запрещён.");
                    review?.Invalidate();
                    review = null;
                    reviewObservationDirectory = null;
                    proposedCandidate = null;
                    return new(before with { Item = matched.Item }, matched.LinkedProduct, verifiedReceipt);
                });
            }
            if (revisit is not null)
            {
                // An explicit review of a saved row must stay on that row, even when still empty.
                var one = new GingerChatFlow(async token => (await Read(token)).Item,
                    async token => (await Filter(Row(observation!), token)).Item,
                    async (item, token) => (await Compare(item, token)).Proposal, Report, reportFailures: false);
                proposal = await one.RunAsync(cancellation.Token);
            }
            else
            {
                var flow = new GingerChatScanFlow(Read, Filter,
                    async (before, token) =>
                    {
                        if (observation?.Directory != before.ObservationDirectory)
                            throw new InvalidDataException("Наблюдение изменилось до перехода к следующей строке.");
                        await RequireSearchRun(token);
                        SetGingerCaptureMode(true);
                        return await ObserveForScan(async () =>
                        {
                            if (verifiedReceipt is { } receipt)
                            {
                                verifiedReceipt = null;
                                var cursor = await session.ReadAfterMatchAsync(observation!, receipt, token, allowScanSearchReview: true);
                                if (cursor.Position == before.Item.Position + 1)
                                {
                                    session.Record($"Ginger уже выделил строку {cursor.Position}. Проверил её по квитанции предыдущей пары.");
                                    return cursor.NeedsFilters ? await session.PrepareFiltersAsync(cursor, token) : cursor;
                                }
                                observation = cursor;
                            }
                            return await session.ObserveAsync(token, observation, before.Item.Position + 1,
                                prepareFiltersOnOverflow: true, allowScanSearchReview: true);
                        }, token);
                    },
                    async (before, token) =>
                    {
                        await RequireSearchRun(token);
                        if (observation?.Directory != before.ObservationDirectory)
                            throw new InvalidDataException("Строка изменилась до сохранения справки.");
                        await ResearchProduct(observation, token);
                        await Task.Run(() => before.SearchReview is { } searchReview
                            ? new GingerDeferredRows().AddSearchReview(before.Item, chatId!, searchReview.EvidenceDirectory,
                                searchReview.Reason, searchReview.CandidateCount)
                            : before.Item.Candidates.Length == 0
                            ? new GingerDeferredRows().Add(before.Item, chatId!, before.ObservationDirectory)
                            : new GingerDeferredRows().AddManualReview(before.Item, chatId!, before.ObservationDirectory), token);
                        // The inbox retains the first observation. Report this run's verified result instead.
                        var item = before.Item;
                        var reason = before.SearchReview is { } search
                            ? GingerChatPreparation.DescribeSearchReview(search.CandidateCount, search.Reason)
                            : item.Candidates.Length == 0
                                ? GingerDeferredRows.NoCandidatesReason
                                : GingerChatPreparation.DescribeSearchReview(item.Candidates.Length, GingerDeferredRows.ManualReviewReason);
                        deferredContext ??= $"{item.Supplier} · документ {item.Document}";
                        deferred.Add($"Строка {item.Position}: {item.Title}\n{reason}");
                        // A saved ambiguous answer belongs to the skipped row, never to the next one.
                        review?.Invalidate();
                        review = null;
                        reviewObservationDirectory = null;
                        proposedCandidate = null;
                    }, Compare, Report, batch);
                scan = await flow.RunAsync(cancellation.Token);
                proposal = scan.ReachedRowLimit ? "Контрольный диапазон строк пройден."
                    : scan.ReachedLimit ? "Заданный лимит проверенных сопоставлений достигнут."
                    : scan.Proposal is null ? "В открытом прайсе больше нет следующих строк."
                    : $"{scan.Row.Item.Supplier} · документ {scan.Row.Item.Document} · строка {scan.Row.Item.Position}\n{scan.Row.Item.Title}\n{scan.Proposal}";
            }
            if (observation is not null && chatId is not null && GingerChatItem.SupplierExclusion(observation.Title) is null)
            {
                if (revisit is not null && proposedCandidate is null) await ResearchProduct(observation, cancellation.Token);
                ShowBottleResearch(chatId, observation.Title);
            }
            transcript.AppendLine().AppendLine(proposal);
            if (review is not null)
            {
                if (observation is null || reviewObservationDirectory != observation.Directory ||
                    review.Supplier != observation.Supplier || review.Source != observation.Title)
                    throw new InvalidDataException("Ответ относится к другой строке; карточки не показаны.");
                ShowGingerChatReview(review);
                ShowGingerChatLesson(new GingerChatLessonReview(chatId!, Item(observation!), new GingerLearning()));
            }
            if (observation is not null && proposedCandidate is not null && chatId is not null)
                transcript.AppendLine(OfferGingerChatMatch(session, observation, chatId, proposedCandidate));
            if (review is not null)
                transcript.AppendLine("Здесь можно оценить ответ или объяснить правило поставщика. Перед сохранением урока проверь понимание модели в блоке «Объяснить UNIX».");
            session.Record(proposal);
            if (batchRequest is not null && scan is not null)
            {
                taskState = scan.ReachedRowLimit ? GingerChatTaskState.RangeComplete
                    : scan.ReachedLimit ? GingerChatTaskState.Matched : GingerChatTaskState.End;
                summary = batchRequest.LimitVisitedRows
                    ? $"Просмотрено строк: {scan.AlreadyLinkedCount + scan.DeferredCount + scan.MatchedCount + scan.ExcludedCount} из {batchRequest.Count}. " +
                      $"Сопоставлено и проверено: {scan.MatchedCount}. Уже сопоставлено: {scan.AlreadyLinkedCount}. Отложено: {scan.DeferredCount}. " +
                      (scan.ReachedRowLimit ? "Контрольный диапазон пройден." : "Достигнут конец открытого прайса.")
                    : $"Проверено сопоставлений: {batchPermit?.VerifiedCount ?? 0} из {batchRequest.Count}. " +
                    (scan.ReachedLimit ? "Лимит задания достигнут." : "Достигнут конец открытого прайса.") +
                    $" Отложено для разбора: {deferred.Count}. Документ оставлен открытым.";
                notificationKind = deferred.Count > 0 ? GingerNotificationKind.ManualReview : GingerNotificationKind.RunFinished;
            }
            else if (scan?.ReachedEnd == true)
            {
                taskState = GingerChatTaskState.End;
                summary = $"Дошёл до конца открытого прайса. Отложено для разбора: {scan.DeferredCount}. " +
                    $"Уже сопоставленных строк пройдено: {scan.AlreadyLinkedCount}.";
                notificationKind = deferred.Count > 0 ? GingerNotificationKind.ManualReview : GingerNotificationKind.RunFinished;
            }
            else
            {
                taskState = _gingerChatConfirmation is not null ? GingerChatTaskState.PairReady
                    : observation?.Linked == true ? GingerChatTaskState.AlreadyLinked : GingerChatTaskState.Review;
                notificationKind = GingerTaskNotification.ForPreparation(
                    observation?.Linked == true, _gingerChatConfirmation is not null);
                summary = _gingerChatConfirmation is not null
                    ? $"Строка {observation!.Position}: пара готова к твоему подтверждению. Сопоставление ещё не выполнено."
                    : observation?.Linked == true ? "Эта строка уже сопоставлена. Повтор не выполнялся."
                    : $"Строка {observation?.Position}: нужна ручная проверка. Однозначная пара не подтверждена.";
                if (deferred.Count > 0) summary += $" Отложено для разбора: {deferred.Count}.";
            }
            if (scan is { StarCount: > 0 })
                summary += $" Пропущено по метке *: {scan.StarCount}.";
            if (scan is { MarkCount: > 0 })
                summary += $" Пропущено по метке МАРКА: {scan.MarkCount}.";
        }
        catch (GingerSearchReviewRequiredException ex)
        {
            // Explicit revisits stay on the requested item; the normal scan
            // consumes this typed outcome before it reaches this boundary.
            observation = ex.Observation;
            taskState = GingerChatTaskState.Review;
            notificationKind = GingerNotificationKind.ManualReview;
            var searchDetail = GingerChatPreparation.DescribeSearchReview(
                observation.SourceQueryMismatch ? null : observation.CandidateCount, ex.Reason);
            summary = $"Строка {observation.Position}: поиск требует объяснения. {searchDetail}";
            // Still inside the original run/row context, before invalidation.
            // Cancellation here must not escape finally or attach a late report.
            try { await ResearchProduct(observation, cancellation.Token); }
            catch (OperationCanceledException)
            {
                taskState = GingerChatTaskState.Cancelled;
                notificationKind = GingerNotificationKind.Cancelled;
                summary = "Интернет-проверка остановлена. Поздние результаты не применены; сопоставление не выполнялось.";
                failureStatus = "остановлено";
            }
            InvalidateGingerChatContext();
            Report(taskState == GingerChatTaskState.Cancelled ? GingerChatStage.Cancelled : GingerChatStage.Review,
                summary + " Переход к следующей строке не выполнялся.");
        }
        catch (TimeoutException ex)
        {
            taskState = GingerChatTaskState.TimedOut;
            notificationKind = GingerNotificationKind.Failed;
            summary = GingerChatOutcomeText.TimedOut(deferred.Count);
            if (ex is GingerProductReadTimeout readTimeout) summary += " " + readTimeout.StageDescription;
            failureStatus = "время ожидания истекло";
            InvalidateGingerChatContext();
            Report(GingerChatStage.Failed, "Время ожидания текущего шага истекло: " + ex.Message + " " +
                GingerChatOutcomeText.Deferred(deferred.Count) + " Отправленные действия не повторяются.");
            StartupDiagnostics.Log("Ginger chat step timed out", ex);
        }
        catch (OperationCanceledException)
        {
            var deadlineExpired = batchRequest is not null && DateTimeOffset.UtcNow >= batchRequest.DeadlineUtc;
            taskState = deadlineExpired ? GingerChatTaskState.TimedOut : GingerChatTaskState.Cancelled;
            notificationKind = deadlineExpired ? GingerNotificationKind.RunFinished : GingerNotificationKind.Cancelled;
            summary = deadlineExpired
                ? "Срок автоматического задания истёк. Новые действия не запускаются. " + GingerChatOutcomeText.Deferred(deferred.Count)
                : GingerChatOutcomeText.Cancelled(cancellation.IsCancellationRequested, deferred.Count);
            failureStatus = deadlineExpired ? "срок задания истёк"
                : cancellation.IsCancellationRequested ? "остановлено пользователем" : "прервано";
            InvalidateGingerChatContext();
            Report(GingerChatStage.Cancelled, summary + " Отправленные действия не повторяются.");
        }
        catch (Exception ex)
        {
            taskState = GingerChatTaskState.Failed;
            summary = GingerChatOutcomeText.Failed(deferred.Count);
            failureStatus = "ошибка";
            InvalidateGingerChatContext();
            // Also handles failure to acquire the session, before the flow starts.
            if (!transcript.ToString().Contains("Процесс остановлен:", StringComparison.Ordinal))
                Report(GingerChatStage.Failed, "Не удалось запустить агента Ginger: " + ex.Message);
            StartupDiagnostics.Log("Ginger chat task failed", ex);
        }
        finally
        {
            if (batchRequest is not null)
            {
                if (!batchRequest.LimitVisitedRows)
                    summary += $" Учтено по проверенным результатам: {batchPermit?.VerifiedCount ?? 0}/{batchRequest.Count}.";
                else if (taskState is not (GingerChatTaskState.End or GingerChatTaskState.RangeComplete))
                    summary += $" Сопоставлено и проверено: {batchPermit?.VerifiedCount ?? 0}.";
                if (batchPermit is not null) transcript.AppendLine("Журнал автоматического прохода: " + Path.Combine(session!.DirectoryPath, "batch"));
            }
            var verified = batchPermit?.VerifiedCount;
            if (batchRequest is null && taskState == GingerChatTaskState.End) verified = 0;
            RecordGingerTaskResult(chatId, taskRunId, taskStarted, taskState, deferred.Count, summary, verified);
            try
            {
                try
                {
                    _gingerStepAnimation?.Stop();
                    _gingerStepAnimation = null;
                    GingerChatActivity.Visibility = Visibility.Collapsed;
                    SetGingerCaptureMode(false);
                }
                catch (Exception ex) { StartupDiagnostics.Log("Ginger chat display cleanup failed", ex); }
                try { session?.Dispose(); }
                catch (Exception ex) { StartupDiagnostics.Log("Ginger chat session cleanup failed", ex); }
                if (deferred.Count > 0)
                {
                    // Keep the review list in the larger, leading portion of a shortened transcript.
                    transcript.Insert(0, $"Отложенные позиции для разбора:\n{deferredContext}\n" +
                        string.Join("\n", deferred) + "\nВ «Отложенных позициях» сохранён первый снимок каждой строки.\n\n");
                }
                if (transcript.Length > GingerProgressTranscript.MaxDetailsLength && session is not null)
                    transcript.AppendLine().AppendLine("Полный журнал: " + Path.Combine(session.DirectoryPath, "journal-ru.txt"));
                var details = GingerProgressTranscript.LimitDetails(transcript.ToString());
                var savedTranscript = summary + "\n\n" + details;
                try
                {
                    progress?.Finish(summary, details, failureStatus);
                    if (progress is not null) savedTranscript = progress.Transcript;
                }
                catch (Exception ex) { StartupDiagnostics.Log("Ginger chat final display failed", ex); }
                try { await RefreshGingerDeferredRowsAsync(); }
                catch (Exception ex) { StartupDiagnostics.Log("Ginger deferred list refresh failed", ex); }
                try
                {
                    if (chatId is not null)
                        await _bridge.RecordGingerChatAsync(chatId, message, savedTranscript);
                }
                catch (Exception ex)
                {
                    StartupDiagnostics.Log("Ginger chat history failed", ex);
                    AppendConversation("Система", "Результат показан, но не записан в историю чата. " + ex.Message);
                }
            }
            finally
            {
                _gingerRunning = false;
                _gingerChatReconciling = false;
                _gingerCancellation = _chatCancellation = null;
                try { SetBusy(false); }
                finally { NotifyGingerOutcome(notificationKind, chatId); }
            }
        }
    }

    private static string BatchLearningState(string supplier)
    {
        var learning = new GingerLearning();
        return JsonSerializer.Serialize(new {
            lessons = learning.ReadLanguageLessons(supplier),
            pairs = learning.Read().Where(pair => pair.Supplier == supplier).ToArray(),
            dentedTester = learning.HasDentedTesterRule(supplier)
        });
    }

    private static string FormatGingerChatProposal(JsonElement result)
    {
        var text = new StringBuilder();
        text.AppendLine("Кандидат: " + (result.GetProperty("candidate").GetString() ?? "нужна ручная проверка"));
        text.AppendLine(result.GetProperty("explanation").GetString());
        if (result.TryGetProperty("comparisons", out var comparisons))
            foreach (var comparison in comparisons.EnumerateArray())
            {
                var title = comparison.GetProperty("candidate").GetString();
                if (comparison.TryGetProperty("index", out var index) && index.TryGetInt32(out var position) && position >= 0)
                    title = $"№{position + 1} {title}";
                text.AppendLine(title);
                foreach (var attribute in comparison.GetProperty("attributes").EnumerateObject())
                {
                    var name = attribute.Name switch { "identity" => "Название", "volume" => "Объём",
                        "concentration" => "Концентрация", "tester" => "Тестер", _ => "Версия/комплектация" };
                    var verdict = attribute.Value.GetString() switch { "match" => "совпадает",
                        "conflict" => "различается", _ => "не определено" };
                    text.Append(name).Append(": ").Append(verdict).Append("; ");
                }
                text.AppendLine();
            }
        text.Append(FormatGingerIdentityEvidence(result));
        text.Append(FormatGingerVolumeEvidence(result));
        return text.ToString().TrimEnd();
    }

    private static string FormatGingerIdentityEvidence(JsonElement result)
    {
        if (!result.TryGetProperty("identity_evidence", out var evidence))
        {
            if (!result.TryGetProperty("candidate", out var candidate) || candidate.ValueKind != JsonValueKind.Null)
                return "";
            if (!result.TryGetProperty("lesson_scope_evidence", out evidence) || evidence.ValueKind != JsonValueKind.Object ||
                !evidence.TryGetProperty("can_match", out var canMatch) || canMatch.ValueKind != JsonValueKind.False)
                return "";
        }
        static string Fields(JsonElement value) => value.ValueKind == JsonValueKind.Object
            ? $"бренд «{value.GetProperty("brand").GetString()}»; аромат «{value.GetProperty("fragrance").GetString()}»"
            : "бренд и полное название не удалось выделить";
        var text = new StringBuilder("\nСравнение полных названий\n");
        text.AppendLine("В прайсе: " + Fields(evidence.GetProperty("source_fields")));
        foreach (var item in evidence.GetProperty("candidates").EnumerateArray())
        {
            var verdict = item.TryGetProperty("identity", out var identity) ? identity.GetString() : null;
            text.AppendLine(item.GetProperty("candidate").GetString());
            text.Append(verdict switch
            {
                "match" => "Название совпадает. ",
                "conflict" => "Название различается. ",
                _ => "Название не определено. "
            });
            text.AppendLine(Fields(item.GetProperty("candidate_fields")) + ". " + item.GetProperty("reason").GetString());
        }
        return text.ToString();
    }

    private static string FormatGingerVolumeEvidence(JsonElement result)
    {
        if (!result.TryGetProperty("volume_evidence", out var evidence)) return "";
        static string Measure(JsonElement value)
        {
            var quotes = string.Join(", ", value.GetProperty("evidence").EnumerateArray()
                .Select(item => "«" + item.GetString() + "»"));
            var ml = value.GetProperty("millilitres").GetString();
            return (quotes.Length == 0 ? "Явный объём не прочитан" : quotes)
                + (ml is null ? ". " + value.GetProperty("reason").GetString() : " → " + ml + " мл");
        }
        var text = new StringBuilder("\nПроверка указанных объёмов:\n");
        text.AppendLine("В прайсе: " + Measure(evidence.GetProperty("source_measure")));
        foreach (var item in evidence.GetProperty("candidates").EnumerateArray())
        {
            text.AppendLine(item.GetProperty("candidate").GetString());
            text.AppendLine(Measure(item.GetProperty("measure")) + ". " + item.GetProperty("reason").GetString());
        }
        return text.ToString();
    }
}

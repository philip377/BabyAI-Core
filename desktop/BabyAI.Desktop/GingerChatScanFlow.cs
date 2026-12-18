namespace BabyAI.Desktop;

internal sealed record GingerChatScanRow(GingerChatItem Item, int Count, long ProcessId,
    long TableHandle, string ObservationDirectory, GingerChatSearchReview? SearchReview = null);
// An incomplete candidate read is explicitly represented here, never inferred
// from the empty array used by an overflow observation.
internal sealed record GingerChatSearchReview(string Reason, long? CandidateCount, string EvidenceDirectory);
internal sealed record GingerChatScanResult(GingerChatScanRow Row, string? Proposal,
    int DeferredCount, int AlreadyLinkedCount, bool ReachedEnd, int MatchedCount = 0, bool ReachedLimit = false,
    bool ReachedRowLimit = false, int StarCount = 0, int MarkCount = 0)
{
    internal int ExcludedCount => StarCount + MarkCount;
}
internal sealed record GingerChatComparison(string Proposal, string? Candidate);

// Preview by default. Explicit batch execution is a separate scoped capability;
// the injected writer still uses the existing one-use pair gate and native guards.
internal sealed class GingerChatScanFlow(
    Func<CancellationToken, Task<GingerChatScanRow>> read,
    Func<GingerChatScanRow, CancellationToken, Task<GingerChatScanRow>> filter,
    Func<GingerChatScanRow, CancellationToken, Task<GingerChatScanRow>> next,
    Func<GingerChatScanRow, CancellationToken, Task> defer,
    Func<GingerChatItem, CancellationToken, Task<GingerChatComparison>> compare,
    Action<GingerChatStage, string> report, GingerChatBatchExecution? batch = null)
{
    public async Task<GingerChatScanResult> RunAsync(CancellationToken token)
    {
        var deferred = 0;
        try
        {
            token.ThrowIfCancellationRequested();
            report(GingerChatStage.Started, "Активирован агент Ginger. Ищу следующую позицию для проверки пары в открытом прайсе.");
            report(GingerChatStage.Reading, "Использую компьютер: открываю панель сопоставления и читаю текущий прайс.");
            var row = await read(token);
            token.ThrowIfCancellationRequested();
            Validate(row);
            var start = row;
            var permit = batch?.Authorize(row) ?? (batch is null ? null :
                throw new InvalidDataException("Не создано разрешение на автоматический проход."));
            var seen = new HashSet<int>();
            var linked = 0;
            var stars = 0;
            var marks = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                Validate(row);
                if (!SameDocument(start, row) || !seen.Add(row.Item.Position))
                    throw new InvalidDataException("Прайс или порядок строк изменился. Автоматический переход остановлен.");
                permit?.RequireCurrent(permit.ChatId, permit.RunId, row);
                if (row.Item.Linked)
                {
                    linked++;
                    report(GingerChatStage.Skipping, $"Строка {row.Item.Position}: уже сопоставлена, повтор не выполняется.");
                }
                else if (GingerChatItem.SupplierExclusion(row.Item.Title) is { } label)
                {
                    if (label == "*") stars++;
                    else marks++;
                    report(GingerChatStage.Skipping, $"Строка {row.Item.Position}: поставщик поставил метку {label}. Сопоставление пропущено.");
                }
                else
                {
                    GingerChatComparison? comparison = null;
                    if (row.SearchReview is null && GingerChatPreparation.NeedsFilters(row.Item.Candidates.Length))
                    {
                        report(GingerChatStage.Filtering, $"Строка {row.Item.Position}: проверяю звёздочки слов слева и перечитываю кандидатов.");
                        var filtered = await filter(row, token);
                        token.ThrowIfCancellationRequested();
                        Validate(filtered);
                        if (!SameDocument(row, filtered) || !SameItem(row.Item, filtered.Item))
                            throw new InvalidDataException("Товар изменился во время подготовки поиска. Нужно новое чтение.");
                        row = filtered;
                        permit?.RequireCurrent(permit.ChatId, permit.RunId, row);
                    }
                    if (row.SearchReview is null)
                        GingerChatPreparation.RequireCandidateLimit(row.Item.Candidates.Length);
                    if (row.SearchReview is null && row.Item.Candidates.Length != 0)
                    {
                        report(GingerChatStage.Comparing, $"Строка {row.Item.Position}: сравниваю кандидатов ({row.Item.Candidates.Length}). Компьютером сейчас не управляю.");
                        comparison = await compare(row.Item, token);
                        token.ThrowIfCancellationRequested();
                        comparison = ValidateComparison(comparison, row.Item);
                        if (comparison.Candidate is not null)
                        {
                            if (batch is null)
                            {
                                report(GingerChatStage.Review, "Ответ готов к проверке. Привязка товара ещё не выполнена.");
                                return new(row, comparison.Proposal, deferred, linked, false, StarCount: stars, MarkCount: marks);
                            }
                            token.ThrowIfCancellationRequested();
                            permit!.Reserve(row, comparison.Candidate);
                            var matched = await batch.Match(row, comparison.Candidate, token);
                            // Reconcile a dispatched action even after Stop/deadline. Count only
                            // its exact verified receipt; never the model's proposal or an attempt.
                            if (matched is null) throw new InvalidDataException("Нет результата сопоставления Ginger.");
                            Validate(matched.Row);
                            if (!SameDocument(row, matched.Row) || row.Item.Position != matched.Row.Item.Position ||
                                row.Item.Title != matched.Row.Item.Title || !matched.Row.Item.Linked ||
                                matched.Row.SearchReview is not null || matched.LinkedCandidate != comparison.Candidate)
                                throw new InvalidDataException("Результат относится к другой паре. Повтор запрещён.");
                            // The writer callback normally records this before its follow-up read.
                            // This call is idempotent only for the same exact receipt.
                            permit.RecordVerified(row, comparison.Candidate, matched.ReceiptDirectory);
                            row = matched.Row;
                            report(GingerChatStage.Comparing, $"Сопоставление строки {row.Item.Position} проверено в Ginger. Выполнено в этом проходе: {permit.VerifiedCount} из {permit.Limit}.");
                            if (permit.LastAllowedPosition is null && permit.VerifiedCount == permit.Limit)
                            {
                                report(GingerChatStage.Completed, $"Лимит задания достигнут: проверено сопоставлений {permit.VerifiedCount} из {permit.Limit}. Документ оставлен открытым.");
                                return new(row, null, deferred, linked, row.Item.Position == row.Count, permit.VerifiedCount, true, StarCount: stars, MarkCount: marks);
                            }
                            token.ThrowIfCancellationRequested();
                        }
                    }
                    if (!row.Item.Linked)
                    {
                        // The durable inbox must accept this exact observation before any next-row input.
                        permit?.RequireCurrent(permit.ChatId, permit.RunId, row);
                        await defer(row, token);
                        deferred++;
                        report(GingerChatStage.Skipping, row.SearchReview is { } searchReview
                            ? $"Строка {row.Item.Position}: поиск требует объяснения. Сохранил для ручного разбора: {row.Item.Title}\n{GingerChatPreparation.DescribeSearchReview(searchReview.CandidateCount, searchReview.Reason)}"
                            : comparison is null
                            ? $"Строка {row.Item.Position}: кандидатов после фильтров нет. Сохранил для разбора: {row.Item.Title}"
                            : $"Строка {row.Item.Position}: однозначный выбор не подтверждён. Сохранил для ручного разбора: {row.Item.Title}\n{comparison.Proposal}");
                        token.ThrowIfCancellationRequested();
                    }
                }
                if (permit?.LastAllowedPosition == row.Item.Position)
                {
                    report(GingerChatStage.Completed, $"Контрольный проход завершён. Просмотрено строк: {seen.Count}. Проверено сопоставлений: {permit.VerifiedCount}.");
                    return new(row, null, deferred, linked, row.Item.Position == row.Count, permit.VerifiedCount, ReachedRowLimit: true, StarCount: stars, MarkCount: marks);
                }
                if (row.Item.Position == row.Count)
                {
                    report(GingerChatStage.Completed, $"Достигнут конец открытого прайса. Отложено для ручного разбора: {deferred}; уже сопоставлено: {linked}.");
                    return new(row, null, deferred, linked, true, permit?.VerifiedCount ?? 0, StarCount: stars, MarkCount: marks);
                }
                report(GingerChatStage.Reading, $"Использую компьютер: проверяю текущую строку и перехожу к строке {row.Item.Position + 1} из {row.Count}.");
                token.ThrowIfCancellationRequested();
                permit?.RequireCurrent(permit.ChatId, permit.RunId, row);
                var after = await next(row, token);
                token.ThrowIfCancellationRequested();
                Validate(after);
                if (!SameDocument(row, after) || after.Item.Position != row.Item.Position + 1)
                    throw new InvalidDataException("Следующая строка не подтверждена. Переход не повторяется.");
                row = after;
            }
        }
        catch (OperationCanceledException)
        {
            report(GingerChatStage.Cancelled, (batch is not null
                ? "Проход прерван. " + GingerChatOutcomeText.Deferred(deferred)
                : GingerChatOutcomeText.Cancelled(token.IsCancellationRequested, deferred)) +
                " Отправленные действия не повторяются.");
            throw;
        }
        catch (Exception ex)
        {
            report(GingerChatStage.Failed, "Процесс остановлен: " + ex.Message);
            throw;
        }
    }

    private static GingerChatComparison ValidateComparison(GingerChatComparison? comparison, GingerChatItem item)
    {
        // A missing/invalid answer is an error, never an uncertain choice. The
        // complete proposal goes to the journal; only its UI rendering is capped.
        if (comparison is null || string.IsNullOrWhiteSpace(comparison.Proposal) ||
            comparison.Proposal.Length > 1_000_000 ||
            (comparison.Candidate is not null && (string.IsNullOrWhiteSpace(comparison.Candidate) ||
                item.Candidates.Count(candidate => string.Equals(candidate, comparison.Candidate, StringComparison.Ordinal)) != 1)))
            throw new InvalidDataException("Некорректный ответ сравнения Ginger. Строка не отложена, продолжение остановлено.");
        return comparison;
    }

    private static void Validate(GingerChatScanRow row)
    {
        if (row.Count is < 1 or > 500 || row.Item.Position < 1 || row.Item.Position > row.Count ||
            row.ProcessId <= 0 || row.TableHandle <= 0 || string.IsNullOrWhiteSpace(row.Item.Supplier) ||
            string.IsNullOrWhiteSpace(row.Item.Document) || string.IsNullOrWhiteSpace(row.Item.Title) ||
            string.IsNullOrWhiteSpace(row.ObservationDirectory) || row.Item.Candidates.Length > 256)
            throw new InvalidDataException("Неполное наблюдение строки Ginger; продолжение запрещено.");
        if (row.SearchReview is { } review && (row.Item.Linked ||
            string.IsNullOrWhiteSpace(review.Reason) || review.Reason.Length > 600 ||
            !Path.IsPathFullyQualified(review.EvidenceDirectory) || review.CandidateCount < 0 ||
            (review.CandidateCount <= 256 ? review.CandidateCount != row.Item.Candidates.Length : row.Item.Candidates.Length != 0)))
            throw new InvalidDataException("Неполное основание ручной проверки поиска Ginger; продолжение запрещено.");
    }

    private static bool SameDocument(GingerChatScanRow first, GingerChatScanRow second) =>
        first.ProcessId == second.ProcessId && first.TableHandle == second.TableHandle &&
        first.Count == second.Count && first.Item.Supplier == second.Item.Supplier && first.Item.Document == second.Item.Document;
    private static bool SameItem(GingerChatItem first, GingerChatItem second) =>
        first.Position == second.Position && first.Title == second.Title && first.Linked == second.Linked;
}

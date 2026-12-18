using System.Diagnostics;
using System.Text;
using System.Text.Json;
namespace BabyAI.Desktop;

internal sealed class GingerDesktopSession : IDisposable
{
    private readonly FileStream _lock;
    public string DirectoryPath { get; }
    public Action<string>? FilterProgress { get; set; }
    // Called after verifying the writer's full-table receipt, before any navigation.
    public Action<GingerDesktopObservation, string, string>? MatchVerified { get; set; }
    // Limits authorization to send matching input, not the later read-only proof.
    public DateTimeOffset? MatchInputDeadlineUtc { get; set; }
    public int? FilterCandidateTarget { get; init; }
    public Func<GingerDesktopObservation, IReadOnlyList<GingerSearchFilterEffect>, CancellationToken, Task<GingerSearchWordDecision>>? ChooseSearchWord { get; set; }
    private readonly GingerReasonedFilterFlow _reasonedFilters = new();
    public GingerDesktopSession()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BabyAI");
        Directory.CreateDirectory(root);
        _lock = new FileStream(Path.Combine(root, "ginger-desktop.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        DirectoryPath = Path.Combine(root, "ginger-sessions", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
    }
    public void Dispose() => _lock.Dispose();
    public bool HasPriorAttempt(GingerDesktopObservation observation) => GingerClaims.HasReservation(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BabyAI", "ginger-matching-claims"),
        observation.Data.GetProperty("process_id").GetInt64(), observation.Source.GetProperty("TableHandle").GetInt64(),
        observation.Document, observation.Supplier, observation.Position, observation.Title);
    public void Record(string message) => File.AppendAllText(Path.Combine(DirectoryPath, "journal-ru.txt"), $"[{DateTimeOffset.Now:O}] {message}\n", Encoding.UTF8);
    private static ProcessStartInfo Command(string script, params string[] args)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Ginger", script);
        if (!File.Exists(path)) throw new FileNotFoundException("В сборке отсутствует драйвер Ginger.", path);
        var info = new ProcessStartInfo {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-STA", "-File", path }.Concat(args)) info.ArgumentList.Add(value);
        return info;
    }
    // The agent dialog may move past an excluded source without reading the whole
    // candidate panel. Do not relax ordinary observations or pre-match rereads.
    public async Task<GingerDesktopObservation> ReadAgentRowAsync(CancellationToken token,
        GingerDesktopObservation? previous = null, int? position = null, bool prepare = false)
    {
        var row = await ReadOnceAsync(token, previous, position, word: null, prepare: prepare);
        token.ThrowIfCancellationRequested();
        return GingerAgentPass.RequireNavigable(row);
    }

    public async Task<GingerDesktopObservation> ObserveAsync(CancellationToken token,
        GingerDesktopObservation? previous = null, int? position = null, string? word = null, bool prepare = false,
        bool prepareFiltersOnOverflow = false, bool allowScanSearchReview = false)
    {
        if (ChooseSearchWord is not null)
        {
            var observed = await ReadOnceAsync(token, previous, position, word, prepare, allowScanSearchReview: allowScanSearchReview);
            token.ThrowIfCancellationRequested();
            if (!prepareFiltersOnOverflow) observed.RequireComplete();
            return observed.NeedsFilters ? await PrepareFiltersAsync(observed, token) : observed;
        }
        return await GingerDesktopFilterFlow.ObserveAsync(
            readToken => ReadOnceAsync(readToken, previous, position, word, prepare, allowScanSearchReview: allowScanSearchReview),
            PlanFiltersAsync, ReadFilterOnceAsync, token, prepareFiltersOnOverflow, ReportFilter, FilterCandidateTarget);
    }

    // This is deliberately raw: a filter may still yield an overflow and must not
    // recursively plan, replay the original Select/Prepare, or repeat that filter.
    private Task<GingerDesktopObservation> ReadFilterOnceAsync(GingerDesktopObservation previous, string word, CancellationToken token)
        => ReadOnceAsync(token, previous, word: word);

    private Task<GingerDesktopObservation> ReadReasonedFilterOnceAsync(GingerDesktopObservation previous, string word, bool enabled, CancellationToken token)
        => ReadOnceAsync(token, previous, word: word, enabled: enabled);

    private async Task<GingerDesktopObservation> ReadOnceAsync(CancellationToken token,
        GingerDesktopObservation? previous = null, int? position = null, string? word = null, bool prepare = false, bool enabled = true,
        bool allowScanSearchReview = false)
    {
        token.ThrowIfCancellationRequested();
        if ((position.HasValue || word is not null) && previous is null || position.HasValue && word is not null)
            throw new InvalidOperationException("Выбор строки и фильтр требуют отдельного свежего наблюдения.");
        if (position.HasValue && (position.Value < 1 || position.Value > previous!.Count))
            throw new InvalidDataException("Неверная позиция строки Ginger.");
        var folder = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N"));
        var args = new List<string> { "-OutputDirectory", folder };
        if (allowScanSearchReview) args.Add("-AllowScanSearchReview");
        if (prepare)
        {
            if (previous is not null || position.HasValue || word is not null)
                throw new InvalidOperationException("Подготовка экрана не совмещается с изменением строки или фильтра.");
            args.AddRange(["-Operation", "Prepare", "-ConfirmNavigation", "-AllowSelectedPrice"]);
            Record("Проверяю открытый прайс, выбираю вкладку «Сопоставление — новые», затем подготавливаю панель кандидатов.");
        }
        if (previous is not null)
        {
            args.AddRange(["-ExpectedDirectory", previous.Directory, "-ConfirmNavigation"]);
            if (position.HasValue) args.AddRange(["-Operation", "Select", "-Position", position.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            else if (word is not null)
            {
                args.AddRange(["-Operation", "Filter", "-Word", word]);
                if (enabled) args.Add("-Enabled");
                if (ChooseSearchWord is not null) args.Add("-RequireFreshFilterContext");
            }
        }
        // A single full-table MSAA snapshot can take over two minutes. Each step
        // also rechecks the table after reading the candidate panels.
        string json;
        try
        {
            json = await GingerDiagnostics.RunAsync(Command("ginger-desktop-step.ps1", args.ToArray()), GingerMatchBudget.FullReadTimeout, token, DirectoryPath);
        }
        catch (TimeoutException ex)
        {
            // RunAsync has stopped the process. Only this invocation's journal is relevant.
            token.ThrowIfCancellationRequested();
            var detail = GingerProductReadTimeout.FromStep(folder, ex);
            token.ThrowIfCancellationRequested();
            if (detail is null) throw;
            throw detail;
        }
        token.ThrowIfCancellationRequested();
        using var document = JsonDocument.Parse(json);
        var observed = new GingerDesktopObservation(folder, document.RootElement);
        previous?.RequireSameSource(observed, position);
        if (observed.SourceQueryMismatch)
        {
            if (!allowScanSearchReview) throw new InvalidDataException("Проверка поиска не была запрошена для прохода.");
            const string reason = "После двух чтений слова поиска не соответствуют выделенной строке. Кандидаты не проверялись.";
            Record(reason);
            throw new GingerSearchReviewRequiredException(observed, reason, folder);
        }
        Record($"Прочитана строка {observed.Position}/{observed.Count}: {observed.Title}. Кандидатов: {observed.CandidateCount}" +
            (observed.NeedsFilters ? "; требуется сужение, содержимое кандидатов не прочитано." : "."));
        return observed;
    }
    public Task<GingerDesktopObservation> PrepareFiltersAsync(GingerDesktopObservation observed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ChooseSearchWord is null && GingerChatItem.SupplierExclusion(observed.Title) is { } mark)
            throw new InvalidDataException($"Для строки с меткой {mark} фильтры не применяются.");
        return ChooseSearchWord is { } choose
            ? _reasonedFilters.PrepareAsync(observed, choose,
                (before, refreshToken) => ReadOnceAsync(refreshToken, before), ReadReasonedFilterOnceAsync, token, ReportFilter)
            : GingerDesktopFilterFlow.PrepareFiltersAsync(observed, PlanFiltersAsync, ReadFilterOnceAsync, token, ReportFilter, FilterCandidateTarget);
    }

    private void ReportFilter(string message)
    {
        if (FilterProgress is not null) FilterProgress(message);
        else Record(message);
    }

    private async Task<string> PlanFiltersAsync(GingerDesktopObservation observed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var python = Environment.GetEnvironmentVariable("BABYAI_PYTHON");
        if (string.IsNullOrWhiteSpace(python)) python = "python";
        var info = new ProcessStartInfo { FileName = python, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in new[] { "-X", "utf8", Path.Combine(AppContext.BaseDirectory, "Ginger", "ginger-desktop-plan.py"),
            Path.Combine(observed.Directory, observed.NeedsFilters ? "filter-context.json" : "search-context.json") }) info.ArgumentList.Add(arg);
        if (observed.NeedsFilters) info.ArgumentList.Add("--filter-only");
        return await GingerDiagnostics.RunAsync(info, TimeSpan.FromSeconds(20), token, DirectoryPath);
    }
    private static GingerChatScanRow ReceiptRow(GingerDesktopObservation value) => new(
        new(value.Supplier, value.Document, value.Position, value.Title, value.Linked,
            value.NeedsFilters || value.SourceQueryMismatch ? [] : value.Candidates),
        value.Count, value.ProcessId, value.TableHandle, value.Directory);

    // Validate the active selection against the verified table before allowing any
    // next-row or filter input. Ginger can select the next product by itself.
    public async Task<GingerDesktopObservation> ReadAfterMatchAsync(GingerDesktopObservation before,
        string receiptDirectory, CancellationToken token, bool allowScanSearchReview = false)
    {
        void Check(GingerDesktopObservation value) => GingerBatchPermit.RequireContinuation(
            ReceiptRow(before), receiptDirectory, ReceiptRow(value), value.Source.GetProperty("PriceText").GetString(),
            value.Source.GetProperty("LinkedProductText").GetString());
        GingerDesktopObservation cursor;
        try { cursor = await ReadOnceAsync(token, allowScanSearchReview: allowScanSearchReview); }
        catch (GingerSearchReviewRequiredException ex)
        {
            Check(ex.Observation);
            throw;
        }
        Check(cursor);
        return cursor;
    }

    public async Task<(GingerChatMatchSnapshot Matched, string ReceiptDirectory)> MatchAsync(
        GingerDesktopObservation before, string candidate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        before.RequireComplete();
        if (before.Linked || before.Candidates.Count(c => c == candidate) != 1) throw new InvalidDataException("Пара не уникальна или строка уже сопоставлена.");
        if (GingerChatItem.SupplierExclusion(before.Title) is not null || GingerChatItem.IsDeferredMark(candidate))
            throw new InvalidDataException("Эта пара исключена из сопоставления по метке товара.");
        var inputDeadline = MatchInputDeadlineUtc;
        var budget = GingerMatchBudget.Create(Stopwatch.GetTimestamp(), DateTimeOffset.UtcNow, inputDeadline);
        var receipt = Path.Combine(DirectoryPath, "match-" + Guid.NewGuid().ToString("N"));
        var stopName = @"Local\BabyAI-Ginger-Stop-" + Guid.NewGuid().ToString("N");
        using var stopSignal = new EventWaitHandle(false, EventResetMode.ManualReset, stopName, out var created);
        if (!created) throw new InvalidOperationException("Не удалось создать отдельный сигнал остановки сопоставления.");
        using var stopRegistration = token.Register(() => stopSignal.Set());
        token.ThrowIfCancellationRequested();
        Record($"Для строки {before.Position} выбран кандидат «{candidate}». Проверяю синее выделение перед сопоставлением.");
        var args = new List<string> { "-ObservationDirectory", before.Directory, "-ReceiptDirectory", receipt,
            "-CandidateTitle", candidate, "-ConfirmMatch", "-ParentInputDeadlineTimestamp", budget.InputDeadlineTimestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-StopEventName", stopName,
            "-ReconciliationTimeoutSeconds", GingerMatchBudget.ReconciliationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (inputDeadline is { } deadline)
            args.AddRange(["-MatchingDeadlineUtc", deadline.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture)]);
        // Expensive fresh guards have their own input deadline. After input, Stop or
        // batch expiry must not erase a verified result; reconciliation is read-only.
        // The outer cap also bounds a native read that never returns.
        string json;
        try
        {
            json = await GingerDiagnostics.RunAsync(Command("ginger-match-once.ps1", args.ToArray()),
                budget.ProcessTimeout, CancellationToken.None, DirectoryPath);
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested)
        {
            Record(ex.Message);
            throw;
        }
        using var result = JsonDocument.Parse(json);
        GingerBatchPermit.RequireWriterReceipt(receipt, result.RootElement, before.Position, candidate);
        var source = ReceiptRow(before);
        var price = before.Source.GetProperty("PriceText").GetString()!;
        GingerBatchPermit.VerifyReceipt(source, candidate, receipt, price);
        MatchVerified?.Invoke(before, candidate, receipt);
        try { Record("Сопоставление подтверждено повторным чтением всей таблицы. Документ не закрывался."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { StartupDiagnostics.Log("Ginger verified receipt journal failed", ex); }
        return (new(before.ProcessId, before.TableHandle, before.Count, price, candidate,
            source.Item with { Linked = true }), receipt);
    }
}

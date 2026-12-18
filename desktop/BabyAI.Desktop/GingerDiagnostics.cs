using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace BabyAI.Desktop;

// Fixed, bundled read-only probes. Never accepts commands or paths from a model.
internal static class GingerDiagnostics
{
    internal static readonly string[] Probes =
    ["ginger-uia-probe.ps1", "ginger-msaa-probe.ps1", "ginger-listview-probe.ps1"];

    internal static async Task<GingerReadiness> CollectAsync(Action<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var folder = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "BabyAI", "diagnostics",
            "ginger-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        log("Самостоятельно проверяю доступность таблиц Ginger. Названия товаров не собираю.");
        var results = new List<GingerProbeResult>();
        foreach (var probe in Probes)
        {
            token.ThrowIfCancellationRequested();
            var script = Path.Combine(AppContext.BaseDirectory, "Ginger", probe);
            var status = "failed";
            GingerProbeResult? result = null;
            try
            {
                if (!File.Exists(script))
                    throw new FileNotFoundException("Bundled probe missing", probe);
                var info = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                };
                foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
                    info.ArgumentList.Add(arg);
                var json = await RunAsync(info, TimeSpan.FromSeconds(30), token);
                using var document = JsonDocument.Parse(json);
                result = GingerReadiness.Parse(probe, document.RootElement);
                await File.WriteAllTextAsync(Path.Combine(folder, Path.GetFileNameWithoutExtension(probe) + ".json"),
                    json, Encoding.UTF8, token);
                status = "collected";
                log("Отчёт о доступности интерфейса сохранён. Это ещё не подтверждение выбранного товара.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
                System.ComponentModel.Win32Exception or JsonException or OperationCanceledException or TimeoutException)
            {
                result = null;
                status = ex is TimeoutException ? "timeout" : "failed";
                log(status == "timeout" ? "Один способ чтения не ответил за 30 секунд; пробую следующий."
                    : "Один способ чтения недоступен; продолжаю диагностику.");
            }
            results.Add(result ?? new GingerProbeResult(probe, status));
        }
        var readiness = GingerReadiness.Assess(results);
        // Scalar native messages need no OCR or external model and never send input.
        var selection = await Task.Run(GingerNativeSelection.Inspect, token);
        token.ThrowIfCancellationRequested();
        await File.WriteAllTextAsync(Path.Combine(folder, "native-selection.json"),
            JsonSerializer.Serialize(selection, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8, token);
        log(selection.Tables.Any(t => t.Status == "single_index_observed")
            ? "Нативное чтение обнаружило одиночное выделение. Номер строки не является ID товара; запись запрещена."
            : "Нативное чтение не подтвердило одиночное выделение товара; запись запрещена.");
        await File.WriteAllTextAsync(Path.Combine(folder, "summary.json"),
            JsonSerializer.Serialize(new { read_only = true, selection_verified = false, can_write = false,
                state = readiness.State, can_run_ocr = readiness.CanRunOcr, results },
                new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8, token);
        log("Локальная диагностика завершена. Папка отчётов: " + folder);
        log("Отчёты никуда не отправлялись.");
        log(readiness.Message);
        return readiness;
    }

    internal static Task<string> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken token, string? failureDirectory = null) =>
        RunCoreAsync(info, timeout, token, failureDirectory, baseline: false);

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // The trusted caller supplies the fixed child. Packet contents must never enter failure reports.
    internal static async Task<byte[]> RunBaselineAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken token,
        GingerReadFrame? request = null, Func<IDisposable>? verifyPackage = null)
    {
        var started = Stopwatch.GetTimestamp();
        if (request is not null) timeout = request.Claim(timeout);
        try
        {
            token.ThrowIfCancellationRequested();
            using var package = verifyPackage?.Invoke();
            if (verifyPackage is not null)
            {
                if (request is null || package is null) throw new InvalidDataException("Комплект Ginger не проверен.");
                timeout -= Stopwatch.GetElapsedTime(started);
                if (timeout <= TimeSpan.Zero) throw new TimeoutException("Время проверки комплекта Ginger истекло.");
                request.Remaining();
            }
            if (request is not null)
            {
                token.ThrowIfCancellationRequested();
                if (info.UseShellExecute || !info.CreateNoWindow || !info.RedirectStandardOutput || !info.RedirectStandardError)
                    throw new InvalidDataException("Для чтения Ginger нужен изолированный процесс.");
                info.RedirectStandardInput = true;
                // Process constructs an auto-flushing StreamWriter even for BaseStream.
                info.StandardInputEncoding = StrictUtf8;
            }
            var text = await RunCoreAsync(info, timeout, token, failureDirectory: null, baseline: true, request,
                verifiedMain: package is not null && request is GingerBaselineRequest).ConfigureAwait(false);
            var packet = StrictUtf8.GetBytes(text);
            token.ThrowIfCancellationRequested();
            request?.Remaining();
            return packet;
        }
        finally { request?.DiscardClaim(); }
    }

    private static async Task<string> RunCoreAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken token,
        string? failureDirectory, bool baseline, GingerReadFrame? request = null, bool verifiedMain = false)
    {
        token.ThrowIfCancellationRequested();
        using var timeoutCancellation = new CancellationTokenSource(timeout);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCancellation.Token);
        using var process = new Process { StartInfo = info };
        if (!process.Start())
            throw new InvalidOperationException("Probe did not start");
        try
        {
            // Even a synchronous failure opening a pipe must reap the child.
            var stdout = baseline ? ReadBaselineAsync(process.StandardOutput.BaseStream, deadline, request?.OutputLimit ?? 4_000_000)
                : ReadBoundedAsync(process.StandardOutput, deadline);
            var stderr = request is not null ? ReadBaselineAsync(process.StandardError.BaseStream, deadline, request.OutputLimit)
                : ReadBoundedAsync(process.StandardError, deadline);
            var exit = process.WaitForExitAsync(deadline.Token);
            if (request is null)
                await Task.WhenAll(stdout, stderr, exit);
            else
            {
                // A child that never drains stdin can block the writer even when
                // the stream token is cancelled. Leave the join on deadline so
                // the outer finally can terminate our child and release the pipe.
                var send = request.SendAsync(process.StandardInput, deadline.Token);
                var transfer = Task.WhenAll(stdout, stderr, exit, send);
                try { await transfer.WaitAsync(deadline.Token).ConfigureAwait(false); }
                catch (Exception) when (token.IsCancellationRequested || timeoutCancellation.IsCancellationRequested)
                {
                    token.ThrowIfCancellationRequested();
                    throw new OperationCanceledException(deadline.Token);
                }
                catch
                {
                    // This includes child decoding errors and output overflows.
                    // Never propagate data-bearing stream exceptions.
                    throw new InvalidDataException("Не удалось передать задание для чтения Ginger.");
                }
            }
            if (baseline)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (verifiedMain && process.ExitCode == GingerBaselineRequest.RpcExit &&
                    (await stdout).Length == 0 && (await stderr).Length == 0)
                {
                    request!.Remaining();
                    throw new GingerBaselineRequest.RpcRefusal();
                }
                // A PowerShell error can be non-terminating and still leave a zero exit code.
                if (process.ExitCode != 0 || (request is not null ? (await stderr).Length != 0 : !string.IsNullOrWhiteSpace(await stderr)))
                    throw new InvalidOperationException("Считыватель Ginger сообщил об ошибке. Снимок отклонён.");
                if (string.IsNullOrWhiteSpace(await stdout))
                    throw new InvalidDataException("Считыватель Ginger не вернул снимок.");
                return await stdout;
            }
            if (process.ExitCode != 0)
            {
                var error = await stderr;
                if (failureDirectory is not null)
                {
                    Directory.CreateDirectory(failureDirectory);
                    var report = new { exit_code = process.ExitCode, stderr = error.Length > 16000 ? error[..16000] : error,
                        stdout = (await stdout) is var output && output.Length > 16000 ? output[..16000] : output };
                    await File.WriteAllTextAsync(Path.Combine(failureDirectory, "subprocess-failure-" + Guid.NewGuid().ToString("N") + ".json"),
                        JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8, CancellationToken.None);
                }
                // Windows PowerShell can wrap an exception message inside a word.
                // Match that presentation without changing the original saved stderr.
                var unwrappedError = error.Replace("\r", "").Replace("\n", "");
                var compactError = string.Concat(unwrappedError.Where(c => !char.IsWhiteSpace(c)));
                bool WriterError(string phrase) => compactError.Contains(phrase.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
                if (WriterError("Matching stopped before dispatch"))
                    throw new OperationCanceledException("Получена команда «Стоп». Двойной щелчок не отправлен.");
                var reason = error.Contains("Ginger activation blocked before observation", StringComparison.OrdinalIgnoreCase)
                    ? "Не удалось сделать Ginger активным перед чтением. Проход остановлен без автоматического повтора. Закрой мешающие окна установщиков или диалогов и открой Ginger."
                    : WriterError("Matching stop signal unavailable")
                    ? "Связь с UNIX для проверки команды «Стоп» недоступна. Двойной щелчок не отправлен. Автоматического повтора нет."
                    : WriterError("Matching authorization expired")
                    ? "Истёк срок разрешения на сопоставление. Двойной щелчок не отправлен. Автоматического повтора нет."
                    : WriterError("Matching input deadline expired")
                    ? "Истекло время проверки строки и кандидата перед сопоставлением. Двойной щелчок не отправлен. Автоматического повтора нет."
                    : WriterError("Matching dispatched once; result unresolved") || WriterError("Incomplete matching double click")
                    ? "Не удалось подтвердить результат ввода в Ginger. Требуется повторно прочитать таблицу. Повторный двойной щелчок запрещён."
                    : WriterError("Ginger x86 address budget exhausted")
                    ? "Чтение прайса остановлено. В 32-разрядном Ginger почти исчерпан запас виртуальной памяти. UNIX не будет повторять действие. Сначала проверь несохранённые изменения в Ginger."
                    : WriterError("Ginger process metrics unavailable")
                    ? "Не удалось проверить запас памяти процесса Ginger. Чтение прайса остановлено без автоматического повтора."
                    : WriterError("Ginger accessibility state unavailable")
                    ? "Ginger не передал состояние элемента. UNIX не может надёжно проверить выделение или доступность действия. Работа остановлена без автоматического повтора."
                    : WriterError("Ginger product columns changed")
                    ? "Не удалось подтвердить столбцы названия, цены и товара в Ginger. UNIX остановил чтение прайса без автоматического повтора."
                    : WriterError("Ginger process changed during product read")
                    ? "Окно или процесс Ginger изменился. Чтение прайса остановлено. При следующем запуске нужно заново проверить документ и выделение."
                    : WriterError("0x80010100")
                    ? "Windows прервала чтение интерфейса Ginger (0x80010100). Список не подтверждён. UNIX остановился без автоматического повтора."
                    : WriterError("Ginger header width changed")
                    ? "Не удалось подтвердить число столбцов в заголовке таблицы Ginger. UNIX остановил чтение без автоматического повтора."
                    : WriterError("Product rows changed")
                    ? "Не удалось подтвердить число строк в прайсе Ginger. Список нужно прочитать заново. Автоматического повтора нет."
                    : WriterError("Product row width changed") || WriterError("Unexpected product row structure")
                    ? "Не удалось подтвердить состав ячеек в строке прайса Ginger. UNIX остановил чтение без автоматического повтора."
                    : error.Contains("Foreground changed", StringComparison.OrdinalIgnoreCase)
                    ? "Активное окно сменилось во время проверки Ginger. Проход остановлен; автоматический повтор запрещён. Подробности — в журнале сессии."
                    : error.Contains("Exactly one Ginger", StringComparison.OrdinalIgnoreCase)
                    ? "Не найдено единственное доступное окно Ginger. Открой Ginger и проверь, нет ли второго экземпляра."
                    : unwrappedError.Contains("Document identity", StringComparison.OrdinalIgnoreCase) ||
                      unwrappedError.Contains("Ambiguous document", StringComparison.OrdinalIgnoreCase)
                    ? "Не удалось однозначно прочитать номер и поставщика открытого прайса Ginger. Подготовка остановлена; автоматического повтора нет. Подробности — в журнале сессии."
                    : unwrappedError.Contains("Local Windows OCR timed out", StringComparison.OrdinalIgnoreCase)
                    ? "Распознавание вкладки Ginger не завершилось вовремя. Подготовка остановлена; автоматического повтора нет. Подробности — в журнале сессии."
                    : unwrappedError.Contains("Exact new matching tab label not uniquely recognized", StringComparison.OrdinalIgnoreCase)
                    ? "Не удалось однозначно распознать вкладку «Сопоставление — новые». Нажатие на вкладку не выполнено. Подробности — в журнале сессии."
                    : unwrappedError.Contains("Tab pixels changed after OCR; no click", StringComparison.OrdinalIgnoreCase)
                    ? "Во время проверки изображение вкладок Ginger изменилось. UNIX остановился до нажатия и чтения строки."
                    : unwrappedError.Contains("Selected-tab appearance not verified", StringComparison.OrdinalIgnoreCase)
                    ? "Не удалось подтвердить, что вкладка «Сопоставление — новые» стала активной. Дальнейшие действия остановлены; автоматического повтора нет."
                    : unwrappedError.Contains("document changed", StringComparison.OrdinalIgnoreCase) ||
                      unwrappedError.Contains("New matching tab returned a different context", StringComparison.OrdinalIgnoreCase)
                    ? "Документ Ginger изменился или результат подготовки относится к другому контексту. Дальнейшие действия остановлены; нужно заново прочитать прайс."
                    : unwrappedError.Contains("Supplier price document table not verified", StringComparison.OrdinalIgnoreCase)
                    ? "Не удалось подтвердить единственную таблицу товаров открытого прайса Ginger. Проверь, что открыт сам документ нужного прайса и видна его таблица товаров; дождись загрузки и повтори чтение. Подробности сохранены в журнале сессии."
                    : error.Contains("Candidate panel missing", StringComparison.OrdinalIgnoreCase)
                    ? "Не найдена панель кандидатов Ginger. Проверь, что прайс открыт двойным кликом, выбрана вкладка «Сопоставление — новые» и включено «Дополнительно → Сопоставления снизу». Дождись загрузки и повтори чтение прайса."
                    : WriterError("Ambiguous matching panel") || WriterError("Ambiguous candidate panels") ||
                      WriterError("Search and product panels must be distinct") || WriterError("Duplicate matching panels")
                    ? "UNIX не смог однозначно определить панели слов и кандидатов в Ginger. Сравнение остановлено."
                    : WriterError("Invalid candidate child identifier")
                    ? "В панели Ginger обнаружен повтор или неверный идентификатор элемента. UNIX отклонил список."
                    : WriterError("Unsupported candidate list") || WriterError("Unsupported candidate role") ||
                      WriterError("Unexpected candidate child role")
                    ? "UNIX не распознал структуру панели Ginger. Список слов или кандидатов отклонён."
                    : WriterError("Candidate list changed or incomplete") || WriterError("Candidate panel changed") ||
                      WriterError("Candidate rows changed between observations") || WriterError("Candidate count unavailable")
                    ? "Список слов или кандидатов изменился либо прочитан не полностью. UNIX остановил сравнение."
                    : WriterError("Selected product changed between observations")
                    ? "Данные строки прайса не совпали при повторной проверке. UNIX остановил работу. Нужно заново проверить выбранный товар."
                    : WriterError("Product selection changed") || WriterError("Selected position changed")
                    ? "Выделение товара в Ginger изменилось. UNIX остановил работу. Нужно заново прочитать текущую строку."
                    : WriterError("Exactly one selected product required")
                    ? "Не удалось подтвердить выделение одной исходной строки Ginger."
                    : WriterError("Expected filter query does not describe source")
                    ? "Сохранённые слова поиска не подтверждены для этой строки. UNIX не менял фильтры."
                    : error.Contains("Ginger UI is not responding", StringComparison.OrdinalIgnoreCase)
                    ? "Интерфейс Ginger не ответил вовремя. Действия остановлены; автоматического повтора нет."
                    : unwrappedError.Contains("Search query differs from source after one additional observation", StringComparison.OrdinalIgnoreCase)
                    ? "Слова в панели поиска расходятся с полным названием выделенной строки после повторного чтения. Сравнение остановлено. Слова и название сохранены в журнале search-source-mismatch.jsonl."
                    : error.Contains("Query", StringComparison.OrdinalIgnoreCase) && error.Contains("source", StringComparison.OrdinalIgnoreCase)
                    ? "Панель поиска ещё не соответствует выбранному товару. Дождись загрузки строки."
                    : error.Contains("selected", StringComparison.OrdinalIgnoreCase)
                    ? "Не удалось подтвердить выделение одной исходной строки Ginger."
                    : $"Драйвер Ginger завершился с кодом {process.ExitCode}. Подробности сохранены в журнале сессии.";
                throw new InvalidOperationException(reason);
            }
            return await stdout;
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested && timeoutCancellation.IsCancellationRequested)
        {
            if (failureDirectory is not null)
            {
                Directory.CreateDirectory(failureDirectory);
                await File.WriteAllTextAsync(Path.Combine(failureDirectory, "subprocess-failure-" + Guid.NewGuid().ToString("N") + ".json"),
                    JsonSerializer.Serialize(new { status = "timeout", timeout_ms = timeout.TotalMilliseconds,
                        process_id = process.Id }, new JsonSerializerOptions { WriteIndented = true }),
                    Encoding.UTF8, CancellationToken.None);
            }
            throw new TimeoutException($"Драйвер Ginger не завершил проверку за {timeout.TotalSeconds:0.#} с. " +
                "Результат не подтверждён; автоматического повтора нет.", ex);
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            // A failed termination request is not evidence that the worker
            // exited. Keep the reservation and package until it actually has.
            finally { await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); }
        }
    }

    private static async Task<string> ReadBaselineAsync(Stream stream, CancellationTokenSource deadline, int limit)
    {
        // Process.StandardOutput can auto-detect UTF-16 or silently replace malformed UTF-8.
        using var reader = new StreamReader(stream, StrictUtf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        try
        {
            var text = await ReadBoundedAsync(reader, deadline, limit);
            // JSON packets are BOM-free and cannot contain literal NULs (including UTF-16 framing).
            if (text.StartsWith('\uFEFF') || text.Contains('\0'))
                throw new InvalidDataException("Invalid baseline encoding");
            return text;
        }
        catch (DecoderFallbackException)
        {
            deadline.Cancel();
            // DecoderFallbackException includes bytes from the packet.
            throw new InvalidDataException("Invalid baseline UTF-8");
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationTokenSource deadline, int limit = 4_000_000)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer.AsMemory(), deadline.Token) is var count && count > 0)
        {
            if (text.Length + count > limit)
            {
                deadline.Cancel();
                throw new InvalidDataException("Probe output exceeded limit");
            }
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }
}

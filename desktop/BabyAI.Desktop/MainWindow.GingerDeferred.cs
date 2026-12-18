using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private int _gingerDeferredRefreshGeneration;

    private async void GingerDeferredButton_Loaded(object sender, RoutedEventArgs e) =>
        await RefreshGingerDeferredRowsAsync();

    private async Task RefreshGingerDeferredRowsAsync()
    {
        var generation = Interlocked.Increment(ref _gingerDeferredRefreshGeneration);
        try
        {
            var count = await Task.Run(() => new GingerDeferredRows().Read().Count);
            if (_exitRequested || generation != Volatile.Read(ref _gingerDeferredRefreshGeneration)) return;
            GingerDeferredCount.Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            AutomationProperties.SetName(GingerDeferredButton, $"Отложенные позиции: {count}");
            ToolTipService.SetToolTip(GingerDeferredButton, $"Позиций для разбора: {count}");
        }
        catch (Exception ex)
        {
            StartupDiagnostics.Log("Reading deferred Ginger rows failed", ex);
            if (_exitRequested || generation != Volatile.Read(ref _gingerDeferredRefreshGeneration)) return;
            // An unreadable queue must never appear as an empty queue.
            GingerDeferredCount.Text = "!";
            AutomationProperties.SetName(GingerDeferredButton, "Отложенные позиции: ошибка чтения");
            ToolTipService.SetToolTip(GingerDeferredButton, "Не удалось прочитать сохранённые позиции. Открой список для подробностей.");
        }
    }

    private bool GingerDeferredOpeningBlocked() => _exitRequested || _busy || _gingerRunning ||
        _gingerDialogOpen || _agentsDialogOpen || ApprovalCard.Visibility == Visibility.Visible ||
        _gingerChatConfirmation is not null || GingerChatConfirmationCard.Visibility == Visibility.Visible;

    private async void GingerDeferredButton_Click(object sender, RoutedEventArgs e)
    {
        if (GingerDeferredOpeningBlocked())
        {
            ReplyText.Text = "Сначала заверши текущее действие или проверь ожидающее подтверждение.";
            return;
        }
        var originChat = _selectedChatId;
        GingerDeferredRow? revisit = null;
        GingerDeferredRow? teach = null;
        _gingerDialogOpen = true;
        try
        {
            SetBusy(true);
            // Global identity deduplication preserves the chat that first saved a reminder.
            var rows = await Task.Run(() => new GingerDeferredRows().Read()
                .OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id, StringComparer.Ordinal).ToArray());
            if (_exitRequested) return;
            var introduction = new TextBlock
            {
                Text = rows.Length == 0 ? "Отложенных позиций пока нет." :
                    "Выбери позицию. «Объяснить UNIX» разбирает сохранённое название. Чтобы заново проверить кандидатов, открой нужный прайс в Ginger и нажми «Открыть для разбора».",
                TextWrapping = TextWrapping.Wrap,
            };
            var list = new ListView
            {
                ItemsSource = rows, DisplayMemberPath = nameof(GingerDeferredRow.Title),
                SelectionMode = ListViewSelectionMode.Single, Height = 240,
                IsItemClickEnabled = false,
                Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
            };
            AutomationProperties.SetName(list, "Сохранённые отложенные позиции");
            var detail = new TextBlock { Text = "Выбери позицию, чтобы увидеть поставщика и документ.",
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var snapshot = new Button { Content = "Показать кандидатов из снимка", IsEnabled = false,
                Visibility = list.Visibility };
            const string reviewLabel = "Сравнить товары локальной моделью";
            var namesButton = new Button { Content = reviewLabel, Visibility = Visibility.Collapsed };
            string[] savedTitles = [];
            JsonElement? savedVolumes = null;
            CancellationTokenSource? activeNameReview = null;
            using var snapshotLifetime = new CancellationTokenSource();
            var snapshotToken = snapshotLifetime.Token;
            var selectionVersion = 0;
            var content = new StackPanel { Spacing = 12, MaxWidth = 520 };
            content.Children.Add(introduction);
            content.Children.Add(list);
            content.Children.Add(snapshot);
            content.Children.Add(namesButton);
            content.Children.Add(new ScrollViewer { Content = detail, MaxHeight = 180,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            content.Children.Add(status);
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = $"Отложенные позиции · {rows.Length}", Content = content,
                PrimaryButtonText = "Открыть для разбора", IsPrimaryButtonEnabled = false,
                SecondaryButtonText = "Объяснить UNIX", IsSecondaryButtonEnabled = false,
                CloseButtonText = "Закрыть", DefaultButton = ContentDialogButton.Close,
            };
            list.SelectionChanged += (_, _) =>
            {
                selectionVersion++;
                activeNameReview?.Cancel();
                activeNameReview = null;
                savedTitles = [];
                savedVolumes = null;
                namesButton.Visibility = Visibility.Collapsed;
                namesButton.Content = reviewLabel;
                dialog.IsPrimaryButtonEnabled = list.SelectedItem is GingerDeferredRow;
                dialog.IsSecondaryButtonEnabled = dialog.IsPrimaryButtonEnabled;
                snapshot.IsEnabled = dialog.IsPrimaryButtonEnabled;
                status.Text = "";
                if (list.SelectedItem is GingerDeferredRow selected)
                    detail.Text = $"{selected.Supplier} · документ {selected.Document} · строка {selected.Position}\n" +
                        $"{selected.Title}\n\nПервый снимок от {selected.CreatedAt.ToLocalTime():g}\n{selected.Reason}";
                else detail.Text = "";
            };
            snapshot.Click += async (_, _) =>
            {
                if (!snapshot.IsEnabled || list.SelectedItem is not GingerDeferredRow selected) return;
                var version = selectionVersion;
                bool Current() => !snapshotToken.IsCancellationRequested && !_exitRequested &&
                    _selectedChatId == originChat && version == selectionVersion;
                snapshot.IsEnabled = false;
                status.Text = "Читаю сохранённый снимок…";
                try
                {
                    var titles = await Task.Run(() => GingerSavedCandidates.Read(selected), snapshotToken);
                    if (!Current()) return;
                    var heading = $"{selected.Supplier} · документ {selected.Document} · строка {selected.Position}\n{selected.Title}\n\n";
                    var summary = "На момент снимка в панели было 0 кандидатов.";
                    if (titles.Length > 0)
                    {
                        detail.Text = heading + $"Кандидаты из сохранённого снимка · {titles.Length}\n" +
                            string.Join("\n", titles.Select((title, i) => $"{i + 1}. {title}"));
                        status.Text = "Проверяю объём каждого кандидата…";
                        var report = await _bridge.ReadSavedGingerVolumesAsync(selected.Title, titles, snapshotToken);
                        if (!Current()) return;
                        summary = GingerSavedCandidates.Format(selected.Title, titles, report);
                        savedTitles = titles;
                        savedVolumes = report;
                        namesButton.IsEnabled = true;
                        namesButton.Visibility = Visibility.Visible;
                    }
                    detail.Text = heading + summary;
                    status.Text = "";
                }
                catch (Exception ex)
                {
                    if (!Current()) return;
                    status.Text = ex is FileNotFoundException or DirectoryNotFoundException
                        ? "Для этой позиции полный снимок не сохранён."
                        : "Не удалось проверить сохранённый список или получить разбор объёма.";
                    snapshot.IsEnabled = true;
                }
            };
            namesButton.Click += async (_, _) =>
            {
                if (activeNameReview is not null)
                {
                    activeNameReview.Cancel();
                    return;
                }
                if (!namesButton.IsEnabled || list.SelectedItem is not GingerDeferredRow selected ||
                    savedVolumes is not { } volumes || savedTitles.Length == 0) return;
                var titles = savedTitles;
                var version = selectionVersion;
                using var operation = CancellationTokenSource.CreateLinkedTokenSource(snapshotToken);
                var token = operation.Token;
                bool Current() => !snapshotToken.IsCancellationRequested && !_exitRequested &&
                    _selectedChatId == originChat && version == selectionVersion;
                activeNameReview = operation;
                namesButton.Content = "Отменить сравнение";
                status.Text = $"Сравниваю полные названия и проверяю характеристики совпавших вариантов · кандидатов {titles.Length}.";
                try
                {
                    var learning = new GingerLearning();
                    var lessons = await Task.Run(() => learning.ReadLanguageLessons(selected.Supplier).ToArray(), token);
                    token.ThrowIfCancellationRequested();
                    if (!Current()) return;
                    var requestId = Guid.NewGuid().ToString("N");
                    var report = await _bridge.ReviewSavedGingerCandidatesAsync(requestId, selected.Supplier, selected.Title, titles,
                        GingerLearning.ComposeLanguageLessons(lessons), token);
                    token.ThrowIfCancellationRequested();
                    if (!Current()) return;
                    var unchanged = await Task.Run(() => learning.ReadLanguageLessons(selected.Supplier).SequenceEqual(lessons) &&
                        GingerSavedCandidates.Read(selected).SequenceEqual(titles, StringComparer.Ordinal), token);
                    token.ThrowIfCancellationRequested();
                    if (!Current()) return;
                    if (!unchanged)
                    {
                        status.Text = "За время проверки изменился снимок или уроки. Выбери позицию заново.";
                        namesButton.IsEnabled = false;
                        snapshot.IsEnabled = true;
                        return;
                    }
                    var summary = GingerSavedCandidates.Format(selected.Title, titles, volumes, report, requestId);
                    detail.Text = $"{selected.Supplier} · документ {selected.Document} · строка {selected.Position}\n" +
                        $"{selected.Title}\n\n{summary}";
                    status.Text = $"Разбор снимка завершён · {titles.Length} из {titles.Length}.";
                    namesButton.IsEnabled = false;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    if (Current()) status.Text = "Сравнение отменено.";
                }
                catch (Exception ex)
                {
                    if (Current()) status.Text = ex is TimeoutException
                        ? "Истекло время сравнения. Полный отчёт не получен."
                        : "Сравнение завершить не удалось. " + ex.Message;
                }
                finally
                {
                    if (ReferenceEquals(activeNameReview, operation)) activeNameReview = null;
                    if (Current()) namesButton.Content = reviewLabel;
                }
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                // These two flags belong to this dialog. Every other guard remains authoritative.
                if (_exitRequested || _gingerRunning || _agentsDialogOpen || ApprovalCard.Visibility == Visibility.Visible ||
                    _gingerChatConfirmation is not null || _selectedChatId != originChat || list.SelectedItem is not GingerDeferredRow selected)
                {
                    args.Cancel = true;
                    status.Text = "Состояние приложения изменилось. Закрой список и заверши текущее действие.";
                    return;
                }
                revisit = selected;
            };
            dialog.SecondaryButtonClick += (_, args) =>
            {
                if (_exitRequested || _gingerRunning || _agentsDialogOpen || ApprovalCard.Visibility == Visibility.Visible ||
                    _gingerChatConfirmation is not null || GingerChatConfirmationCard.Visibility == Visibility.Visible ||
                    _selectedChatId != originChat || list.SelectedItem is not GingerDeferredRow selected)
                {
                    args.Cancel = true;
                    status.Text = "Состояние приложения изменилось. Закрой список и заверши текущее действие.";
                    return;
                }
                teach = selected;
            };
            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); }
            finally { snapshotLifetime.Cancel(); }
            if (result != ContentDialogResult.Primary) revisit = null;
            if (result != ContentDialogResult.Secondary) teach = null;
        }
        catch (Exception ex)
        {
            revisit = null;
            teach = null;
            ReplyText.Text = "Не удалось открыть отложенные позиции. " + ex.Message;
            StartupDiagnostics.Log("Opening deferred Ginger rows failed", ex);
        }
        finally
        {
            // Release only the reservation acquired at the start; leave every approval untouched.
            _gingerDialogOpen = false;
            _busy = false;
            try { SetBusy(false); }
            catch (Exception ex)
            {
                revisit = null;
                teach = null;
                StartupDiagnostics.Log("Restoring controls after deferred Ginger rows failed", ex);
            }
        }
        if (GingerDeferredOpeningBlocked() || _selectedChatId != originChat) return;
        if (teach is not null)
        {
            await OpenDeferredGingerLessonAsync(teach, originChat);
            return;
        }
        if (revisit is null) return;
        try
        {
            await RunGingerFromChatAsync($"Разобрать отложенную позицию: строка {revisit.Position}.",
                expectedChatId: originChat, revisit: revisit);
        }
        catch (Exception ex)
        {
            ReplyText.Text = "Не удалось открыть позицию для разбора. " + ex.Message;
            StartupDiagnostics.Log("Revisiting a deferred Ginger row failed", ex);
        }
    }

    private async Task OpenDeferredGingerLessonAsync(GingerDeferredRow row, string? expectedChatId)
    {
        if (GingerDeferredOpeningBlocked() || _selectedChatId != expectedChatId) return;
        var generation = Volatile.Read(ref _chatGeneration);
        try
        {
            SetBusy(true);
            var chat = await _bridge.NavigationAsync("chat.current");
            var chatId = chat.GetProperty("active_chat_id").GetString();
            if (_exitRequested || _gingerRunning || _gingerDialogOpen || _agentsDialogOpen ||
                ApprovalCard.Visibility == Visibility.Visible || _gingerChatConfirmation is not null ||
                GingerChatConfirmationCard.Visibility == Visibility.Visible ||
                generation != Volatile.Read(ref _chatGeneration) || _selectedChatId != expectedChatId ||
                string.IsNullOrWhiteSpace(chatId) || chatId != expectedChatId) return;
            var lesson = GingerChatLessonReview.ForDeferredSource(chatId, row, new GingerLearning());
            InvalidateGingerChatContext();
            StopVoiceListening(updateUi: false);
            ShowGingerChatLesson(lesson);
            ReplyText.Text = "Открыто сохранённое название. Напиши объяснение и нажми «Проверить понимание».";
        }
        catch (Exception ex)
        {
            if (!_exitRequested && _selectedChatId == expectedChatId && generation == Volatile.Read(ref _chatGeneration))
                ReplyText.Text = "Не удалось открыть объяснение позиции. " + ex.Message;
            StartupDiagnostics.Log("Opening a source-only Ginger lesson failed", ex);
        }
        finally
        {
            _busy = false;
            try { SetBusy(false); }
            catch (Exception ex) { StartupDiagnostics.Log("Restoring controls after source-only Ginger lesson failed", ex); }
        }
    }

    private async Task<GingerDesktopObservation> ReadGingerChatStartAsync(GingerDesktopSession session,
        GingerDeferredRow? revisit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A saved-row revisit must validate its target before any additive filter input.
        var fresh = await session.ObserveAsync(token, prepare: true, prepareFiltersOnOverflow: revisit is null, allowScanSearchReview: revisit is null);
        token.ThrowIfCancellationRequested();
        if (revisit is null) return fresh;

        static GingerChatItem Item(GingerDesktopObservation value) => new(value.Supplier, value.Document,
            value.Position, value.Title, value.Linked, value.Candidates);
        var processId = fresh.Data.GetProperty("process_id").GetInt64();
        var table = fresh.Source.GetProperty("TableHandle").GetInt64();
        await Task.Run(async () =>
        {
            // This path belongs to this fresh read, never to the persisted reminder.
            await using var stream = new FileStream(Path.Combine(fresh.Directory, "before.json"),
                FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length <= 0 || stream.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("Не удалось проверить свежий список строк прайса.");
            using var before = await JsonDocument.ParseAsync(stream,
                new JsonDocumentOptions { MaxDepth = 12 }, token);
            GingerDeferredSelection.ValidateBeforeSelection(revisit, Item(fresh), before.RootElement,
                processId, table, fresh.Count);
        }, token);
        token.ThrowIfCancellationRequested();
        var selected = await session.ObserveAsync(token, fresh, position: revisit.Position, prepareFiltersOnOverflow: true);
        token.ThrowIfCancellationRequested();
        GingerDeferredSelection.ValidateSelected(revisit, Item(selected));
        if (selected.Data.GetProperty("process_id").GetInt64() != processId ||
            selected.Source.GetProperty("TableHandle").GetInt64() != table || selected.Count != fresh.Count)
            throw new InvalidDataException("Окно или список строк Ginger изменились во время выбора позиции.");
        return selected;
    }
}

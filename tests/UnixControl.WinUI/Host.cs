using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Xml.Linq;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace BabyAI.Desktop;

public partial class App : Application
{
    internal MainWindow? MainWindow { get; private set; }
    internal WindowsAppNotifications GingerNotifications { get; } = new();
    public App() { InitializeComponent(); }
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var render = File.Exists("render");
            MainWindow = new MainWindow(Environment.CurrentDirectory);
            await MainWindow.VerifyAsync();
            if (render)
            {
                var preview = new MainWindow(Environment.CurrentDirectory, preview: true);
                await preview.RenderExamplesAsync();
            }
            File.WriteAllText("result.txt", "PASS: WinUI XAML, chat, panel, forms, five toast actions, Orb badge and completion. No system registration."
                + (render ? " Rendered synthetic wide and compact views." : ""));
            Environment.Exit(0);
        }
        catch (Exception e) { File.WriteAllText("result.txt", e.ToString()); Environment.Exit(2); }
    }
}

public sealed partial class MainWindow
{
    private sealed class PreviewClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new DateTimeOffset(new DateTime(2026, 12, 17, 16, 30, 0, DateTimeKind.Local)).ToUniversalTime();
    }

    internal MainWindow(string testDir, bool preview = false)
    {
        _controlStore = new(Path.Combine(testDir, "fixture" + Guid.NewGuid().ToString("N")));
        if (preview) _controlClock = new PreviewClock();
        _bridge = null!;
        _settings = null!;
        _tray = null!;
        InitializeComponent();
        // Keep the real XAML but never invoke production startup, settings or Ginger.
        Root.Loaded -= Root_Loaded_WithToolApproval;
        GingerDeferredButton.Loaded -= GingerDeferredButton_Loaded;
        Panel.SizeChanged -= Panel_SizeChanged;
    }

    internal async Task RenderExamplesAsync()
    {
        var now = _controlClock.GetLocalNow();
        var morning = now.AddHours(-8);
        _controlStore.Add(new ControlDraft("Позвонить курьеру", now.AddHours(-5)), morning);
        var completed = _controlStore.Add(new ControlDraft("Сверить накладную", now.AddHours(-2.5)), morning);
        _controlStore.Complete(completed.Id, completed.Revision, now.AddHours(-2.5));
        var selected = _controlStore.Add(new ControlDraft("Проверить отправления СДЭК", now,
            Description: "Уточнить, все ли заказы доставлены"), morning);
        _controlStore.Add(new ControlDraft("Отправить прайс клиенту", now.AddMinutes(90)), morning);

        _expanded = true;
        SetShellExpanded(true);
        Panel.Transitions = null;
        Panel.Opacity = 1;
        Panel.Visibility = Visibility.Visible;
        ApplyAdaptiveExpandedLayout();
        ApplyGlassUi();
        ControlChanged();
        await RenderExampleAsync(selected.Id, 1244, 720, "unix-control-wide.png");
        await RenderExampleAsync(selected.Id, 700, 600, "unix-control-compact.png");
        await RenderChatExampleAsync();
    }

    private async Task RenderChatExampleAsync()
    {
        CloseControlPanel();
        _navigationExpanded = true;
        UpdateNavigationPresentation();
        Root.Width = 1244;
        Root.Height = 720;
        AppWindow.ResizeClient(new(1244, 720));
        ConversationTranscriptBehavior.SetSource(ConversationStack, ConversationText);
        WorkspaceItems.Children.Add(NavigationItem("Без проекта", "", true, true));
        RecentChatItems.Children.Add(NavigationItem("Напоминания", "test", true, false));
        BrainText.Text = "Локально";
        GingerDeferredCount.Text = "0";
        Check(await TryControlChatAsync("Напомни через 15 минут позвонить курьеру"), "chat preview reminder");
        Check(await TryControlChatAsync("Завтра в 10 утра проверить отправления"), "chat preview follow-up");
        Check(ConversationStack.Children.Count == 4 && _controlStore.List().Length == 6, "chat preview messages");
        Root.Measure(new(1244, 720));
        Root.Arrange(new(0, 0, 1244, 720));
        Root.UpdateLayout();
        await Task.Delay(250);
        await SaveViewAsync(1244, 720, "unix-control-chat.png");
    }

    private async Task RenderExampleAsync(Guid selectedId, int width, int height, string file)
    {
        // Render just our test window's XAML tree, without ever activating the window.
        _navigationExpanded = width >= 760;
        UpdateNavigationPresentation();
        Root.Width = width;
        Root.Height = height;
        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        AppWindow.ResizeClient(new((int)Math.Round(width * scale), (int)Math.Round(height * scale)));
        OpenControlPanel(selectedId);
        UpdateShellSection();
        Root.Measure(new(width, height));
        Root.Arrange(new(0, 0, width, height));
        Root.UpdateLayout();
        UpdateControlLayout(ControlSurface.ActualWidth);
        Root.UpdateLayout();
        await Task.Delay(300);
        Check(ControlSurface.Visibility == Visibility.Visible && _controlSelection == selectedId
            && _controlCategory == ControlCategory.Today, "preview selection");
        Check(ControlSplit == (width >= 1000) && _controlListHost?.Children.Count == (ControlSplit ? 3 : 2)
            && _controlQuickInput?.ActualWidth > 0, "responsive list, details and composer");
        Check(_controlSnapshot?.Count(task => InControlCategory(task, _controlViewedAt, ControlCategory.Today)) == 4,
            "today includes completed, overdue, current and upcoming tasks");
        await SaveViewAsync(width, height, file);
    }

    private async Task SaveViewAsync(int width, int height, string file)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(Root, width, height);
        Check(bitmap.PixelWidth == width && bitmap.PixelHeight == height, "render dimensions");
        var pixels = new byte[width * height * 4];
        using (var buffer = DataReader.FromBuffer(await bitmap.GetPixelsAsync())) buffer.ReadBytes(pixels);
        Check(Enumerable.Range(0, width * height).Any(i => pixels[i * 4 + 1] > 160), "blank render");
        using var stream = new InMemoryRandomAccessStream();
        var png = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        png.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, pixels);
        await png.FlushAsync();
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        var bytes = new byte[checked((int)stream.Size)];
        await reader.LoadAsync((uint)bytes.Length);
        reader.ReadBytes(bytes);
        File.WriteAllBytes(file, bytes);
    }

    private static void Check(bool test, string message) { if (!test) throw new Exception(message); }

    private async Task VerifyComposerAsync()
    {
        var count = _controlStore.List().Length;
        const string chatDraft = "Черновик для обычного чата";
        MessageBox.Text = chatDraft;
        Check(_controlQuickInput is not null && _controlQuickHint is not null
            && _controlQuickMic?.IsEnabled == true && _controlQuickSend?.IsEnabled == true, "composer");
        // Even a parser regression must not launch the inference worker in this fixture.
        _busy = true;
        try
        {
            _controlQuickInput!.Text = "Напомни завтра в 10";
            await SubmitControlComposerAsync();
            Check(_controlQuickHint!.Text.Length != 0 && _controlStore.List().Length == count, "composer clarification");
            _controlQuickInput.Text = "проверить почту";
            SelectControlCategory(ControlCategory.Today);
            Check(_controlQuickInput.Text == "проверить почту" && _controlQuickHint.Text.Length != 0, "composer draft");
            await SubmitControlComposerAsync();
            var tasks = _controlStore.List();
            Check(tasks.Length == count + 1 && tasks.Single(t => t.Title == "проверить почту").Due.LocalDateTime.Hour == 10
                && _controlQuickInput.Text == "", "composer added once");
            InsertComposerDictation("Продолжим сопоставление?", _controlQuickEpoch);
            InsertComposerDictation("Лишнее", _controlQuickEpoch - 1);
            Check(_controlQuickInput.Text == "Продолжим сопоставление?" && _controlStore.List().Length == tasks.Length
                && MessageBox.Text == chatDraft && !_gingerRunning, "dictation only updates the active draft");
            await SubmitControlComposerAsync();
            Check(_controlQuickHint.Text.Contains("Ginger") && _controlStore.List().Length == tasks.Length
                && !_gingerRunning && MessageBox.Text == chatDraft, "composer isolation");
        }
        finally { _busy = false; }
    }

    private async Task VerifyControlNavigationAsync()
    {
        const string message = "Напомни через 15 минут позвонить курьеру";
        var chat = ChatSurface.Visibility;
        void CheckChat(string reason)
        {
            ControlNavigationButton_Click(ControlNavigationButton, null!);
            ControlDueButton_Click(ControlDueButton, null!);
            Check(ControlSurface.Visibility != Visibility.Visible && ChatSurface.Visibility == chat, reason);
        }
        _gingerRunning = true;
        CheckChat("keep Ginger stop visible");
        _gingerRunning = false;
        using (var transcription = new CancellationTokenSource())
        {
            _sttCancellation = transcription;
            CheckChat("do not hide an unfinished voice command");
            _sttCancellation = null;
        }
        foreach (var card in new FrameworkElement[] { ApprovalCard, GingerChatConfirmationCard })
        {
            card.Visibility = Visibility.Visible;
            CheckChat("do not hide approval");
            MessageBox.Text = message;
            Check(await TryControlChatAsync(message) && MessageBox.Text == message &&
                card.Visibility == Visibility.Visible && _controlStore.List().Length == 0,
                "preserve pending approval and reminder draft");
            card.Visibility = Visibility.Collapsed;
        }
        MessageBox.Text = "";
        Check(!ControlNavigationBlocked, "control available after approval");
    }

    internal async Task VerifyAsync()
    {
        await VerifyControlNavigationAsync();
        Check(!await TryControlChatAsync("Продолжим сопоставление?"), "ginger routing");
        Check(await TryControlChatAsync("Напомни завтра в 10"), "clarification");
        Check(!await TryControlChatAsync("Продолжить сопоставление"), "ginger interception");
        Check(await TryControlChatAsync("Напомни через 15 минут перезвонить клиенту"), "local chat");
        var first = _controlStore.List().Single();
        Check(first.Title == "перезвонить клиенту", "title");
        var now = DateTimeOffset.Now;
        var simulated = _controlStore.Add(new ControlDraft("Сверка & тест <документы>", now.AddMinutes(-1), Important: true), now.AddMinutes(-2));
        var alarm = new ControlScheduler(_controlStore).Poll(now).Reminders.Single();
        var toast = WindowsAppNotifications.BuildReminder(alarm);

        var xml = XDocument.Parse(toast.Payload);
        var actions = xml.Descendants("action").ToList();
        Check(actions.Count == 5 && toast.Group == "unix-control", "toast builder");
        Check(actions.Select(a => a.Attribute("arguments")!.Value.Split(';').Single(p => p.StartsWith("control="))).Distinct().Count() == 5, "distinct buttons");
        Check(xml.Descendants("text").Last().Value == alarm.Title, "escaping");
        foreach (var action in actions)
        {
            var args = action.Attribute("arguments")!.Value.Split(';').Select(v => v.Split('=')).ToDictionary(v => v[0], v => v[1]);
            var parsed = ControlActivation.Parse(args["control"], args["task"], args["delivery"]);
            Check(parsed != null && parsed.Id == alarm.Id && parsed.Delivery == alarm.Delivery, "button arguments");
        }
        ControlChanged();
        Check(ControlOrbBadge.Visibility == Visibility.Visible && ControlOrbCount.Text == "1", "orb");
        OpenControlPanel(alarm.Id);
        Check(ChatSurface.Visibility == Visibility.Collapsed && ControlSurface.Children.Count == 1 && _controlCategory == ControlCategory.Overdue, "section");
        foreach (ControlCategory category in Enum.GetValues<ControlCategory>())
        {
            SelectControlCategory(category);
            Check(_controlCategory == category && _controlNotice?.Text == "", "category " + category);
        }
        EditControlTask(first);
        Check(ControlHasUnsavedChanges && !TryLeaveControl(), "protect editor");
        ControlHasUnsavedChanges = false;
        EditControlSchedule(ControlPreferences.Default);
        Check(ControlHasUnsavedChanges, "settings");
        ControlHasUnsavedChanges = false;
        OpenControlPanel(alarm.Id, move: true);
        Check(ControlHasUnsavedChanges, "move");
        ControlHasUnsavedChanges = false;
        OnControlActivation(new(ControlAction.Done, alarm.Id, alarm.Delivery!.Value));
        Check(ControlOrbBadge.Visibility == Visibility.Collapsed && _controlStore.List().First().Completed != null, "completion");
        OpenControlPanel();
        await VerifyComposerAsync();
        var editor = _controlQuickInput;
        SelectControlCategory(ControlCategory.Upcoming);
        SelectControlCategory(ControlCategory.Today);
        Check(ReferenceEquals(editor, _controlQuickInput), "filter should not discard the current draft");
        var plain = _controlStore.Add(new ControlDraft("Разовая задача", now.AddHours(1), Description: "Заметка"), now);
        ToggleControlTask(plain);
        var done = _controlStore.List().Single(t => t.Id == plain.Id);
        Check(done.Completed != null && CanRestoreControlTask(done), "check off a task");
        ToggleControlTask(done);
        var back = _controlStore.List().Single(t => t.Id == plain.Id);
        Check(back.Completed == null && back.Description == plain.Description, "restore a task");
        ToggleControlTask(done);
        Check(_controlStore.List().Single(t => t.Id == plain.Id) == back, "stale card did not write");
        CloseControlPanel();
        Check(ChatSurface.Visibility == Visibility.Visible, "chat restored");
    }
}

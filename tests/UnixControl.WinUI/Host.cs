using Microsoft.UI.Xaml;
using System.Xml.Linq;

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
            MainWindow = new MainWindow(Environment.CurrentDirectory);
            await MainWindow.VerifyAsync();
            File.WriteAllText("result.txt", "PASS: WinUI XAML, chat, panel, forms, five toast actions, Orb badge and completion. No system registration.");
            Environment.Exit(0);
        }
        catch (Exception e) { File.WriteAllText("result.txt", e.ToString()); Environment.Exit(2); }
    }
}

public sealed partial class MainWindow
{
    internal MainWindow(string testDir)
    {
        _controlStore = new(Path.Combine(testDir, "fixture" + Guid.NewGuid().ToString("N")));
        _tray = null!;
        InitializeComponent();
    }
    private static void Check(bool test, string message) { if (!test) throw new Exception(message); }
    internal async Task VerifyAsync()
    {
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
        CloseControlPanel();
        Check(ChatSurface.Visibility == Visibility.Visible, "chat restored");
    }
}

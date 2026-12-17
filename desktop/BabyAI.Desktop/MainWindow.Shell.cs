using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    private void SetShellExpanded(bool expanded)
    {
        // Reuse the same orb and its state: no second surface, empty rail, or hidden overlay.
        var host = expanded ? HeaderOrbHost : OrbDock;
        if (!ReferenceEquals(OrbButton.Parent, host))
        {
            // Before the first layout Parent can still be null, even for an item owned by the dock.
            if (OrbButton.Parent is Panel previous) previous.Children.Remove(OrbButton);
            else (expanded ? OrbDock : HeaderOrbHost).Children.Remove(OrbButton);
            host.Children.Add(OrbButton);
        }
        var diameter = expanded ? 40 : 112;
        OrbButton.Width = OrbButton.Height = diameter;
        OrbViewbox.Width = OrbViewbox.Height = diameter;
        OrbButton.CornerRadius = new CornerRadius(diameter / 2);
        OrbDock.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ControlOrbBadge.Opacity = expanded ? 0 : 1;
        Root.Padding = new Thickness(expanded ? 0 : 10);
        if (expanded) UpdateNavigationPresentation();
        UpdateOrbPresence();
    }

    private void ChatNavigationButton_Click(object sender, RoutedEventArgs e)
    {
        if (TryLeaveControl() && !_busy) MessageBox.Focus(FocusState.Programmatic);
    }

    private void UpdateShellSection()
    {
        bool control = ControlSurface.Visibility == Visibility.Visible;
        ChatSidebarExtras.Visibility = control ? Visibility.Collapsed : Visibility.Visible;
        if (ConnectionOrbHost.Children.Count == 0) ConnectionOrbHost.Children.Add(ControlOrb(30));
        if (ChatOrbHost.Children.Count == 0) ChatOrbHost.Children.Add(ControlOrb(27));
        foreach (var item in new[] { ChatNavigationButton, ControlNavigationButton, GingerNavigationButton, SettingsNavigationButton })
        {
            bool selected = item == (control ? ControlNavigationButton : ChatNavigationButton);
            item.Background = ControlBrush(selected ? 0xff3d305bu : 0u);
            item.BorderBrush = ControlBrush(selected ? 0xff53426fu : 0u);
            item.Padding = _navigationExpanded ? new Thickness(16, 8, 8, 8) : new Thickness(0);
            item.HorizontalContentAlignment = _navigationExpanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(item, selected ? "Текущий раздел" : "");
        }
    }

    private void WindowDragHandle_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(WindowDragHandle).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        BeginWindowDrag();
    }

    private void WindowMinimize_Click(object sender, RoutedEventArgs e) => MinimizeWindow();
    private void WindowMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximizeWindow();
    private void WindowHide_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void ConfigureApplicationIcon()
    {
        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Unix.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch (Exception ex) { StartupDiagnostics.Log("Window icon could not be loaded", ex); }
    }
}

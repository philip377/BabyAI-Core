namespace BabyAI.Desktop;

public sealed partial class MainWindow
{
    internal void ApplyGlassUi()
    {
        Panel.Background = ControlGradient(0xf9161821, 0xf912141c);
        Panel.BorderBrush = ControlBrush(0xff393c48);
        SendButton.Background = ControlPrimaryBrush();
    }
}

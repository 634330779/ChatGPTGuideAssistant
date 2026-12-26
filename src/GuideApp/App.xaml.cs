using System.Windows;
using ChatGPTGuideAssistant.GuideCore;

namespace ChatGPTGuideAssistant;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var practice = e.Args.Contains("--practice", StringComparer.OrdinalIgnoreCase);
        var fullWindow = e.Args.Contains("--full", StringComparer.OrdinalIgnoreCase);
        if (!practice && e.Args.Contains("--phone-panel", StringComparer.OrdinalIgnoreCase))
        {
            var panel = new PhonePanelWindow(new PhonePanelSession(), "https://smspanel.dev/app#services")
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            panel.ReturnButton.Visibility = Visibility.Collapsed;
            MainWindow = panel;
            panel.Show();
            return;
        }

        MainWindow = practice ? ChatGPTGuideAssistant.MainWindow.CreatePractice() : new MainWindow();
        MainWindow.Show();
        if (!practice && !fullWindow)
        {
            ((ChatGPTGuideAssistant.MainWindow)MainWindow).ShowFloatingAssistant();
            MainWindow.Hide();
        }
    }
}

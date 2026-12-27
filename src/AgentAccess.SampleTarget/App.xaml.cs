using System.Windows;

namespace AgentAccess.SampleTarget;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (MatrixWindowFixture.TryStart(e.Args)) return;
        MainWindow = e.Args.SequenceEqual(new[] { "--foreground-witness" })
            ? new Window
            {
                Title = "AgentAccess synthetic foreground witness",
                Width = 420,
                Height = 180,
                ShowActivated = true,
                Content = new System.Windows.Controls.Button
                {
                    Content = "Foreground witness for synthetic acceptance",
                    Margin = new Thickness(24)
                }
            }
            : new MainWindow();
        if (MainWindow.Content is System.Windows.Controls.Button witnessAnchor)
            System.Windows.Automation.AutomationProperties.SetAutomationId(witnessAnchor, "ForegroundWitnessAnchor");
        if (e.Args.SequenceEqual(new[] { "--deep-ancestry-target" }))
            MainWindow = CreateDeepAncestryWindow();
        if (e.Args.SequenceEqual(new[] { "--replacement-target" }))
            MainWindow.ShowActivated = false;
        MainWindow.Show();
    }

    private static Window CreateDeepAncestryWindow()
    {
        FrameworkElement child = new System.Windows.Controls.Button { Content = "Bounded ancestry leaf" };
        System.Windows.Automation.AutomationProperties.SetAutomationId(child, "DepthBoundaryLeaf");
        for (var depth = 0; depth < 40; depth++)
            child = new System.Windows.Controls.GroupBox { Header = "Synthetic boundary", Content = child };
        return new Window
        {
            Title = "AgentAccess synthetic ancestry target",
            Width = 420,
            Height = 400,
            ShowActivated = false,
            Content = child
        };
    }
}

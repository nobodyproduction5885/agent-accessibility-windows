using System.Windows;

namespace AgentAccess.SampleTarget;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        PasswordBox.Password = "synthetic-secret";
    }

    private void RunAction_Click(object sender, RoutedEventArgs e)
    {
        Progress.Value = Math.Min(100, Progress.Value + 25);
        AppendLog($"Action ran; progress={Progress.Value:0}%.");
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        Progress.Value = 0;
        ProjectNameTextBox.Text = "Sample Project";
        PasswordBox.Password = "synthetic-secret";
        EnableAgentCheckBox.IsChecked = true;
        ModeComboBox.SelectedIndex = 0;
        PriorityListBox.SelectedIndex = 1;
        ConfidenceSlider.Value = 50;
        AdvancedExpander.IsExpanded = false;
        LogTextBox.Text = "Reset complete.";
    }

    private void DeleteSampleRecord_Click(object sender, RoutedEventArgs e)
    {
        AppendLog("Synthetic delete button invoked; no data was deleted.");
    }

    private void AppendLog(string message)
    {
        LogTextBox.AppendText($"{Environment.NewLine}{DateTimeOffset.Now:T} — {message}");
        LogTextBox.ScrollToEnd();
    }
}

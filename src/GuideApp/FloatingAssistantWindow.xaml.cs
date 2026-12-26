using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace ChatGPTGuideAssistant;

internal sealed record FloatingAssistantState(
    bool IsWelcome,
    string StepCount,
    string Title,
    string Instruction,
    bool ShowPrompt,
    string Prompt,
    string PromptDetail,
    bool ShowDetection,
    string DetectionState,
    string DetectionBadge,
    string DetectionTitle,
    string DetectionDetail,
    string ActionStatus,
    string DetectionDetails,
    bool CanGoBack,
    bool ShowRefresh,
    bool ShowConfirm,
    bool ShowOpenBrowser,
    bool ShowOpenClient,
    bool ShowOpenNode,
    bool ShowOpenPhonePanel,
    bool ShowRetryNode,
    string OpenClientLabel,
    string OpenPhonePanelLabel);

public partial class FloatingAssistantWindow : Window
{
    private readonly MainWindow _host;
    private Storyboard? _activeDetectionAnimation;
    private bool _closing;

    internal FloatingAssistantWindow(MainWindow host)
    {
        _host = host;
        InitializeComponent();
        ContentRendered += (_, _) => PositionNearWorkArea();
        DetectionPanel.IsVisibleChanged += (_, _) => UpdateDetectionAnimation();
        StateChanged += (_, _) => UpdateDetectionAnimation();
        Closed += (_, _) =>
        {
            StopDetectionAnimation();
            if (!_closing && !_host.IsClosed)
            {
                _host.Close();
            }
        };
    }

    internal void ApplyState(FloatingAssistantState state)
    {
        StepCountText.Text = state.StepCount;
        StepTitleText.Text = state.Title;
        InstructionText.Text = state.Instruction;
        InstructionText.Visibility = string.IsNullOrWhiteSpace(state.Instruction)
            ? Visibility.Collapsed : Visibility.Visible;
        PromptCard.Visibility = state.ShowPrompt ? Visibility.Visible : Visibility.Collapsed;
        PromptText.Text = state.Prompt;
        PromptDetailText.Text = state.PromptDetail;
        PromptDetailText.Visibility = string.IsNullOrWhiteSpace(state.PromptDetail)
            ? Visibility.Collapsed : Visibility.Visible;

        DetectionPanel.Tag = state.DetectionState;
        DetectionPanel.Visibility = state.ShowDetection ? Visibility.Visible : Visibility.Collapsed;
        DetectionBadgeText.Text = state.DetectionBadge;
        DetectionTitleText.Text = state.DetectionTitle;
        DetectionStatusText.Text = state.DetectionDetail;
        DetectionStatusText.Visibility = string.IsNullOrWhiteSpace(state.DetectionDetail)
            ? Visibility.Collapsed : Visibility.Visible;
        UpdateDetectionAnimation();
        ActionStatusText.Text = state.ActionStatus;
        ActionStatusText.Visibility = string.IsNullOrWhiteSpace(state.ActionStatus)
            ? Visibility.Collapsed : Visibility.Visible;
        DetectionDetailsText.Text = state.DetectionDetails;
        DetectionDetailsText.Visibility = string.IsNullOrWhiteSpace(state.DetectionDetails)
            ? Visibility.Collapsed : Visibility.Visible;

        BackButton.IsEnabled = state.CanGoBack;
        RefreshButton.Visibility = state.ShowRefresh ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Visibility = state.ShowConfirm ? Visibility.Visible : Visibility.Collapsed;
        OpenBrowserButton.Visibility = state.ShowOpenBrowser ? Visibility.Visible : Visibility.Collapsed;
        OpenClientButton.Visibility = state.ShowOpenClient ? Visibility.Visible : Visibility.Collapsed;
        OpenNodeButton.Visibility = state.ShowOpenNode ? Visibility.Visible : Visibility.Collapsed;
        OpenPhonePanelButton.Visibility = state.ShowOpenPhonePanel ? Visibility.Visible : Visibility.Collapsed;
        RetryNodeButton.Visibility = state.ShowRetryNode ? Visibility.Visible : Visibility.Collapsed;
        OpenClientButton.Content = state.OpenClientLabel;
        OpenPhonePanelButton.Content = state.OpenPhonePanelLabel;
        ConfirmButton.Content = state.IsWelcome ? "开始使用" : "我已完成这一步";
        ActionButtons.Visibility = state.ShowOpenBrowser || state.ShowOpenClient || state.ShowOpenNode ||
            state.ShowOpenPhonePanel || state.ShowRetryNode ? Visibility.Visible : Visibility.Collapsed;

        if (state.IsWelcome)
        {
            StepTitleText.FontSize = 22;
            StepTitleText.TextAlignment = TextAlignment.Center;
            InstructionText.TextAlignment = TextAlignment.Center;
        }
        else
        {
            StepTitleText.FontSize = 20;
            StepTitleText.TextAlignment = TextAlignment.Left;
            InstructionText.TextAlignment = TextAlignment.Left;
        }
    }

    internal void UpdateDetectionAnimation()
    {
        var isChecking = Equals(DetectionPanel.Tag, "Checking");
        DetectionDots.Visibility = isChecking ? Visibility.Visible : Visibility.Hidden;
        var shouldAnimate = isChecking && DetectionPanel.IsVisible && WindowState != WindowState.Minimized &&
            SystemParameters.ClientAreaAnimation;
        if (shouldAnimate && _activeDetectionAnimation is null)
        {
            _activeDetectionAnimation = (Storyboard)FindResource("DetectionDotsAnimation");
            _activeDetectionAnimation.Begin(this, isControllable: true);
        }
        else if (!shouldAnimate)
        {
            StopDetectionAnimation();
        }
    }

    private void StopDetectionAnimation()
    {
        _activeDetectionAnimation?.Remove(this);
        _activeDetectionAnimation = null;
    }

    private void PositionNearWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left, workArea.Right - ActualWidth - 24);
        Top = Math.Max(workArea.Top, workArea.Bottom - ActualHeight - 24);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void FullWindow_Click(object sender, RoutedEventArgs e) => _host.ShowFullWindow();

    private void OpenPractice_Click(object sender, RoutedEventArgs e) => _host.OpenPractice(this);

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _closing = true;
        _host.Close();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _host.FloatingBack();

    private void Reset_Click(object sender, RoutedEventArgs e) => _host.FloatingReset();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _host.FloatingRefreshAsync();

    private void Confirm_Click(object sender, RoutedEventArgs e) => _host.FloatingConfirm();

    private void OpenBrowser_Click(object sender, RoutedEventArgs e) => _host.FloatingOpenBrowser();

    private void OpenClient_Click(object sender, RoutedEventArgs e) => _host.FloatingOpenClient();

    private void OpenNode_Click(object sender, RoutedEventArgs e) => _host.FloatingOpenNode();

    private void OpenPhonePanel_Click(object sender, RoutedEventArgs e) => _host.FloatingOpenPhonePanel();
}

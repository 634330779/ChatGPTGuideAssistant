using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ChatGPTGuideAssistant.GuideCore;
using ChatGPTGuideAssistant.WindowsDetection;

namespace ChatGPTGuideAssistant;

public partial class MainWindow : Window
{
    private enum DetectionPresentation { Checking, Waiting, Success, Attention }

    private const int VisiblePhaseCount = 5;
    private static readonly TimeSpan DetectionPresentationMinimumDuration = TimeSpan.FromMilliseconds(2800);
    private WorkflowEngine _workflow;
    private readonly ProgressStore _progressStore;
    private readonly WindowsEnvironmentDetector _detector = new();
    private readonly RegistrationPracticeSession? _practice;
    private bool _practiceOpen;
    private readonly DispatcherTimer _detectionTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _promptDetectionTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly CancellationTokenSource _lifetime = new();
    private WindowChangeMonitor? _windowChangeMonitor;
    private PhonePanelSession? _phonePanelSession;

    private DetectionSnapshot? _snapshot;
    private DateTimeOffset? _lastCaptureTime;
    private bool _captureInProgress;
    private bool _windowChangePending;
    private bool _clientLaunchInProgress;
    private bool _detectionUnavailable;
    private bool _closed;
    private long _navigationVersion;
    private string? _registrationInstruction;
    private PhonePanelWindow? _phonePanelWindow;
    private PhonePanelWindow? _nodeGuideWindow;
    private FloatingAssistantWindow? _floatingWindow;
    private bool _phonePanelOpened;
    private bool _nodeGuideOpened;
    private (int Current, int Total, bool Completed) _displayedProgress;
    private string? _displayedStep;
    private (string StepTitle, long Timestamp)? _confirmedStep;
    private DetectionPresentation? _displayedDetectionPresentation;
    private long _displayedDetectionPresentationStarted;
    private bool _detectionIconAnimationActive;

    internal bool IsClosed => _closed;

    public MainWindow() : this(new ProgressStore())
    {
    }

    internal MainWindow(ProgressStore progressStore) : this(progressStore, practice: null)
    {
    }

    internal static MainWindow CreatePractice() => new(new ProgressStore(), new RegistrationPracticeSession());

    private MainWindow(ProgressStore progressStore, RegistrationPracticeSession? practice)
    {
        InitializeComponent();

        _practice = practice;
        _progressStore = progressStore;
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "workflow.demo.json");
        var definition = practice is null ? WorkflowDefinitionLoader.LoadOrDefault(path, out _) :
            WorkflowDefinitionLoader.CreateDemoDefinition();
        _workflow = new WorkflowEngine(definition, practice is null ? _progressStore.Load(definition.Id) : null);
        if (practice is not null)
        {
            Title += " · 注册演练";
            Width = Math.Min(1180, SystemParameters.WorkArea.Width);
            PracticePanel.Visibility = Visibility.Visible;
            PracticeFromGuideButton.Visibility = Visibility.Collapsed;
            _workflow.ConfirmCurrentStep();
            RenderPracticePage();
        }

        _detectionTimer.Tick += async (_, _) => await CaptureAsync();
        _promptDetectionTimer.Tick += async (_, _) =>
        {
            _promptDetectionTimer.Stop();
            await CaptureAsync();
        };
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        StateChanged += (_, _) => UpdateDetectionAnimation();
        IsVisibleChanged += (_, _) => UpdateDetectionAnimation();
        Loaded += async (_, _) =>
        {
            if (_practice is null)
            {
                _windowChangeMonitor ??= new WindowChangeMonitor(OnTrackedWindowChanged);
            }
            _detectionTimer.Start();
            await CaptureAsync();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            _floatingWindow?.Close();
            _phonePanelWindow?.Close();
            _windowChangeMonitor?.Dispose();
            _detectionTimer.Stop();
            _promptDetectionTimer.Stop();
            _lifetime.Cancel();
            _lifetime.Dispose();
        };

        Render();
    }

    internal void ShowFloatingAssistant()
    {
        if (_floatingWindow is null)
        {
            _floatingWindow = new FloatingAssistantWindow(this);
            _floatingWindow.Closed += (_, _) => _floatingWindow = null;
        }

        _floatingWindow.ApplyState(BuildFloatingState());
        if (!_floatingWindow.IsVisible)
        {
            _floatingWindow.Show();
        }

        _floatingWindow.Activate();
    }

    internal void ShowFullWindow()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void OnTrackedWindowChanged()
    {
        var view = _workflow.GetView();
        if (_closed || _practiceOpen || IsWelcomeStep(view) || view.IsCompleted)
        {
            return;
        }

        _windowChangePending = true;
        SchedulePromptDetection();
    }

    private void SchedulePromptDetection()
    {
        if (!_captureInProgress && !_promptDetectionTimer.IsEnabled)
        {
            _promptDetectionTimer.Start();
        }
    }

    private async Task CaptureAsync()
    {
        if (_closed || _practiceOpen || _captureInProgress)
        {
            return;
        }

        var view = _workflow.GetView();
        if (IsWelcomeStep(view))
        {
            return;
        }

        _captureInProgress = true;
        _promptDetectionTimer.Stop();
        Render();
        UpdateDetectionAnimation();
        var forcePageProbe = _windowChangePending;
        _windowChangePending = false;
        var version = _navigationVersion;
        try
        {
            var includeConversation = !view.IsCompleted &&
                (view.Step.Id is "client-login" or "connection-test");
            var snapshot = _practice?.Capture() ?? await _detector.CaptureAsync(includeConversation, _lifetime.Token,
                includeBrowserPage: view.Step.Id != "client-window",
                inspectClientPageInBackground: IsClientDetectionStep(view) ||
                    view.Step.Id is "client-login" or "connection-test",
                forcePageProbe: forcePageProbe);
            if (_closed || version != _navigationVersion)
            {
                return;
            }

            var evidenceChanged = _snapshot is null || !_snapshot.Evidence.SequenceEqual(snapshot.Evidence);
            _snapshot = snapshot;
            if (view.Step.Action == WorkflowAction.OpenPhonePanel)
            {
                HandlePhoneVerificationPage(snapshot);
            }
            _lastCaptureTime = DateTimeOffset.Now;
            _detectionUnavailable = false;
            if (evidenceChanged)
            {
                EvidenceList.ItemsSource = snapshot.Evidence;
            }

            if (_workflow.ApplyDetection(snapshot))
            {
                var nextView = _workflow.GetView();
                if (nextView.Step.Id == "connection-test" && view.Step.Id != "client-login")
                {
                    _confirmedStep = null;
                }
                else if (view.Step.Id is "open-registration" or "email-verification" or "phone-verification" or "name-age" or "client-login")
                {
                    _confirmedStep = (view.Step.Title, Stopwatch.GetTimestamp());
                }

                _registrationInstruction = null;
                ActionStatusText.Text = string.Empty;
                PersistProgress();
            }

            view = _workflow.GetView();
            if (view.Step.Id is "email-verification" or "name-age" or "client-login")
            {
                _registrationInstruction = GetRegistrationInstruction(snapshot, view) ?? _registrationInstruction;
            }
        }
        catch (OperationCanceledException) when (_closed)
        {
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or COMException)
        {
            _workflow.InvalidateDetection();
            _detectionUnavailable = true;
            _snapshot = null;
            EvidenceList.ItemsSource = null;
        }
        finally
        {
            _captureInProgress = false;
            UpdateDetectionAnimation();
            if (!_closed && (_windowChangePending || _workflow.NeedsDetectionConfirmation))
            {
                SchedulePromptDetection();
            }
        }

        if (!_closed)
        {
            Render();
        }
    }

    private void Render()
    {
        var view = _workflow.GetView();
        if (view.IsCompleted || view.Step.Id is not ("open-registration" or "registration-page") || BrowserAuthPageDetected)
        {
            _nodeGuideOpened = false;
        }
        var showWelcome = IsWelcomeStep(view);
        GuideLayout.Visibility = showWelcome ? Visibility.Collapsed : Visibility.Visible;
        WelcomePage.Visibility = showWelcome ? Visibility.Visible : Visibility.Collapsed;
        if (showWelcome)
        {
            ActionCard.Visibility = Visibility.Collapsed;
            WelcomeTitleText.Text = view.Step.Title;
            WelcomeInstructionText.Text = view.Step.Instruction;
            SyncFloatingWindow();
            return;
        }

        if (_displayedStep != view.Step.Id)
        {
            _displayedStep = view.Step.Id;
            _displayedDetectionPresentation = null;
            _displayedDetectionPresentationStarted = 0;
            StepScroll.ScrollToTop();
        }

        var showEmailSteps = view.Step.Id == "email-verification" &&
            !view.IsCompleted && _snapshot?.BrowserPage == BrowserPageState.Verification;
        var showBrowserNetworkError = IsBrowserNetworkError(view);
        var title = view.ConnectionTest == ConnectionTestStatus.Succeeded ? "连接成功" :
            view.IsCompleted ? "流程已完成" : GetStepTitle(view);
        if (StepTitleText.Text != title)
        {
            StepTitleText.Text = title;
            UIElementAutomationPeer.FromElement(StepTitleText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        RenderProgress(view);
        var instruction = showBrowserNetworkError ? string.Empty :
            view.Step.Id == "connection-test" && !view.IsCompleted ? string.Empty :
            showEmailSteps ? "在浏览器打开的 ChatGPT 注册页面完成验证。" : GetInstruction(view);
        if (InstructionText.Text != instruction)
        {
            InstructionText.Text = instruction;
            UIElementAutomationPeer.FromElement(InstructionText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        RenderActionCard(view);
        RenderDetection(view);
        HintText.Text = _practice is not null ? string.Empty :
            showEmailSteps ? "没收到邮件？检查垃圾邮件，或在官网重新发送。" :
            view.IsPastTimeout && !view.IsCompleted && !view.IsConditionMet ? view.Step.TimeoutHint ?? "" : "";
        LastDetectionText.Text = _lastCaptureTime is null
            ? string.Empty : $"最近检测 {_lastCaptureTime:HH:mm:ss}";
        EmptyDetectionDetailsText.Visibility = EvidenceList.HasItems ? Visibility.Collapsed : Visibility.Visible;
        ConfirmButton.IsEnabled = !view.IsCompleted && view.Step.AllowManualConfirmation;
        ConfirmButton.Visibility = ConfirmButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.Visibility = view.IsCompleted || showBrowserNetworkError || _nodeGuideOpened
            ? Visibility.Collapsed : Visibility.Visible;
        BackButton.IsEnabled = view.StepIndex > 0 || view.IsCompleted;
        if (_practice is not null)
        {
            BackButton.IsEnabled = view.StepIndex > 1 && !view.IsCompleted;
            PracticeSubmitButton.IsEnabled = !_practice.IsOnHomePage || view.IsConnectionTestReady;
        }
        var action = view.IsCompleted || IsClientEntryStep(view) ? WorkflowAction.None : view.Step.Action;
        if (_practice is not null && action != WorkflowAction.OpenPhonePanel)
        {
            action = WorkflowAction.None;
        }

        var showNodeActions = showBrowserNetworkError || _nodeGuideOpened;
        StepActions.Visibility = action != WorkflowAction.None || (_practice is null && showNodeActions)
            ? Visibility.Visible : Visibility.Collapsed;
        OpenBrowserButton.Visibility = action == WorkflowAction.OpenBrowser ? Visibility.Visible : Visibility.Collapsed;
        OpenClientButton.Visibility = action == WorkflowAction.OpenClient ? Visibility.Visible : Visibility.Collapsed;
        RetryNodeButton.Visibility = showNodeActions ? Visibility.Visible : Visibility.Collapsed;
        RetryNodeButton.Content = "我已连接节点，重新检测";
        OpenNodeButton.Visibility = showNodeActions ? Visibility.Visible : Visibility.Collapsed;
        OpenPhonePanelButton.Visibility = action == WorkflowAction.OpenPhonePanel ? Visibility.Visible : Visibility.Collapsed;
        var phonePanelLabel = _phonePanelWindow?.IsVisible == true ? "返回接码平台" :
            _phonePanelOpened ? "重新打开接码平台" : "获取手机号并接码";
        OpenPhonePanelButtonText.Text = phonePanelLabel;
        var prominentPhoneAction = action == WorkflowAction.OpenPhonePanel;
        OpenPhonePanelButton.Style = (Style)FindResource(prominentPhoneAction
            ? "GuidePhoneActionButtonStyle" : "GuideButtonStyle");
        OpenPhonePanelButton.Padding = prominentPhoneAction ? new Thickness(20, 12, 20, 12) : new Thickness(14, 8, 14, 8);
        OpenPhonePanelButton.FontSize = prominentPhoneAction ? 15 : 13;
        OpenPhonePanelButton.FontWeight = prominentPhoneAction ? FontWeights.Bold : FontWeights.SemiBold;
        OpenPhonePanelButton.MinWidth = prominentPhoneAction ? 230 : 0;
        OpenClientButton.Content = _snapshot?.ChatGptInstalled == false ? "获取客户端" : "打开客户端";
        OpenClientButton.IsEnabled = !_clientLaunchInProgress;
        RefreshButton.Content = "重新检测";
        SyncFloatingWindow();
    }

    private void SyncFloatingWindow()
    {
        _floatingWindow?.ApplyState(BuildFloatingState());
    }

    private FloatingAssistantState BuildFloatingState()
    {
        var isWelcome = WelcomePage.Visibility == Visibility.Visible;
        var evidence = _snapshot?.Evidence is { Count: > 0 }
            ? string.Join("\n", _snapshot.Evidence.Take(3)) : string.Empty;
        if (_lastCaptureTime is { } lastCapture)
        {
            evidence = string.IsNullOrWhiteSpace(evidence)
                ? $"最近检测 {lastCapture:HH:mm:ss}"
                : $"{evidence}\n最近检测 {lastCapture:HH:mm:ss}";
        }

        return new FloatingAssistantState(
            IsWelcome: isWelcome,
            StepCount: isWelcome ? "准备开始" : StepCountText.Text,
            Title: isWelcome ? WelcomeTitleText.Text : StepTitleText.Text,
            Instruction: isWelcome ? WelcomeInstructionText.Text : InstructionText.Text,
            ShowPrompt: !isWelcome && ActionCard.Visibility == Visibility.Visible,
            Prompt: ActionCardText.Text,
            PromptDetail: ActionCardDetail.Text,
            ShowDetection: !isWelcome,
            DetectionState: DetectionCard.Tag?.ToString() ?? "Waiting",
            DetectionBadge: DetectionBadgeText.Text,
            DetectionTitle: DetectionTitleText.Text,
            DetectionDetail: DetectionStatusText.Text,
            ActionStatus: ActionStatusText.Text,
            DetectionDetails: evidence,
            CanGoBack: BackButton.IsEnabled,
            ShowRefresh: !isWelcome && RefreshButton.Visibility == Visibility.Visible,
            ShowConfirm: isWelcome || ConfirmButton.Visibility == Visibility.Visible,
            ShowOpenBrowser: OpenBrowserButton.Visibility == Visibility.Visible,
            ShowOpenClient: OpenClientButton.Visibility == Visibility.Visible,
            ShowOpenNode: OpenNodeButton.Visibility == Visibility.Visible,
            ShowOpenPhonePanel: OpenPhonePanelButton.Visibility == Visibility.Visible,
            ShowRetryNode: RetryNodeButton.Visibility == Visibility.Visible,
            OpenClientLabel: OpenClientButton.Content?.ToString() ?? "打开客户端",
            OpenPhonePanelLabel: OpenPhonePanelButtonText.Text);
    }

    private void RenderActionCard(WorkflowView view)
    {
        if (view.IsCompleted || !TryGetActionCardContent(view, out var title, out var detail, out var icon))
        {
            ActionCard.Visibility = Visibility.Collapsed;
            return;
        }

        ActionCard.Visibility = Visibility.Visible;
        ActionCardText.Text = title;
        ActionCardDetail.Text = detail;
        ActionCardDetail.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        ActionCardIcon.Text = icon;
        UIElementAutomationPeer.FromElement(ActionCardText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private bool TryGetActionCardContent(WorkflowView view, out string title, out string detail, out string icon)
    {
        title = string.Empty;
        detail = string.Empty;
        icon = "\uE823";

        switch (view.Step.Id)
        {
            case "client-window":
                if (_snapshot?.ChatGptPage == ChatGptPageState.Home)
                {
                    title = "已检测到 ChatGPT 主界面";
                    detail = "助手将直接进入第 8 步连接测试。";
                }
                else if (ClientLoginPageDetected)
                {
                    title = "请在 ChatGPT 客户端点击“注册”进入官网";
                    detail = "点击登录页面下方的“注册”，然后等待浏览器打开 ChatGPT 注册或登录页面。";
                }
                else
                {
                    title = "请打开 ChatGPT 客户端";
                    detail = "从 Windows 开始菜单或任务栏打开 ChatGPT 客户端，助手会识别当前页面。";
                }
                icon = "\uE7F4";
                return true;

            case "open-registration":
                if (IsBrowserNetworkError(view))
                {
                    title = "请更换不同的节点后重试";
                    detail = "已有节点时，连接后刷新官网，再点击“我已连接节点，重新检测”。没有节点时，点击“我没有节点，获取节点”打开引导窗口。";
                    icon = "\uE7BA";
                }
                else if (BrowserAuthPageDetected)
                {
                    title = "已打开 ChatGPT 注册或登录页面";
                    detail = "可以继续使用当前页面登录或注册，助手会识别后续流程。";
                }
                else
                {
                    title = "正在检测浏览器注册或登录页面";
                    detail = "请等待 Edge 或 Chrome 打开 ChatGPT 注册或登录页面。";
                }

                icon = "\uE8FA";
                return true;

            case "registration-page":
                if (_snapshot?.BrowserPage == BrowserPageState.Login)
                {
                    title = "请在 ChatGPT 登录或注册页面继续";
                    detail = "当前浏览器已打开登录或注册页面。注册时推荐使用已有的 QQ 邮箱，助手会自动识别后续邮箱、密码和验证码步骤。";
                }
                else
                {
                    title = "请填写注册邮箱";
                    detail = "在注册页面填写常用邮箱，推荐使用已有的 QQ 邮箱，然后点击“继续”。助手会自动识别下一步。";
                }
                icon = "\uE715";
                return true;

            case "email-verification":
                title = "请查收 OpenAI 邮件并填写验证码";
                detail = _registrationInstruction ?? "没有收到邮件时检查垃圾邮件，或在官网重新发送。";
                icon = "\uE715";
                return true;

            case "phone-verification":
                title = "请完成手机验证";
                detail = $"按官网页面填写手机号并完成验证码验证。需要接码时，点击“获取手机号并接码”打开独立窗口，完成注册、充值和取号。推荐地区为{PhonePanelSession.RecommendedRegionsText}。";
                icon = "\uE717";
                return true;

            case "name-age":
                title = "请填写基本信息";
                detail = "姓名可以自行填写，年龄建议填写 20 岁以上，完成后点击“继续”。";
                icon = "\uE77B";
                return true;

            case "client-login":
                title = "请按页面提示完成客户端登录";
                detail = "浏览器提示打开 ChatGPT 时点击“打开”，进入客户端主界面后助手会开始连接测试。";
                icon = "\uE7F4";
                return true;

            case "connection-test":
                title = view.ConnectionTest == ConnectionTestStatus.Failed
                    ? "请重新发送测试消息"
                    : "请在 ChatGPT 对话框发送测试消息";
                detail = "输入并发送“你好，能正常工作吗”。建议再新建两个对话，分别发送同一句话，同时测试。";
                icon = "\uE8BD";
                return true;

            default:
                return false;
        }
    }

    private static bool IsWelcomeStep(WorkflowView view) =>
        view.StepIndex == 0 && view.Step.Id == "start" && !view.IsCompleted;

    private static bool IsClientEntryStep(WorkflowView view) => view.Step.Id is "client-window" or "open-registration";

    private static bool IsClientDetectionStep(WorkflowView view) => view.Step.Id == "client-window";

    private bool ClientLoginPageDetected =>
        _snapshot is { ChatGptWindowVisible: true, ChatGptPage: ChatGptPageState.Login or ChatGptPageState.Registration };

    private bool BrowserAuthPageDetected =>
        _snapshot?.HasSignal(DetectionSignal.BrowserAuthPage) == true;

    private bool IsBrowserNetworkError(WorkflowView view) =>
        (view.Step.Id is "open-registration" or "registration-page") &&
        _snapshot is { BrowserPageProbeCompleted: true } &&
        (_snapshot.BrowserPage == BrowserPageState.NetworkError ||
            _snapshot.BrowserPage == BrowserPageState.Unknown);

    private string GetStepTitle(WorkflowView view)
    {
        if (view.Step.Id is "registration-page" or "email-verification")
        {
            return "邮箱注册与验证";
        }

        if (view.Step.Id == "phone-verification")
        {
            return "手机验证";
        }

        if (!IsClientEntryStep(view))
        {
            return view.Step.Title;
        }

        if (IsBrowserNetworkError(view))
        {
            return "浏览器页面加载失败";
        }

        if (view.Step.Id == "open-registration" && BrowserAuthPageDetected)
        {
            return "已打开官网注册或登录页";
        }

        if (view.Step.Id == "client-window" && _snapshot?.ChatGptPage == ChatGptPageState.Home)
        {
            return "已检测到 ChatGPT 主界面";
        }

        if (view.Step.Id == "client-window")
        {
            return view.Step.Title;
        }

        return "正在检测浏览器注册或登录页面";
    }

    private void RenderProgress(WorkflowView view)
    {
        var (phase, label) = view.Step.Id switch
        {
            "client-window" or "open-registration" => (1, "客户端与官网"),
            "registration-page" or "email-verification" => (2, "邮箱注册与验证"),
            "phone-verification" => (3, "手机验证"),
            "name-age" => (4, "基本信息"),
            "client-login" or "connection-test" => (5, "客户端登录与测试"),
            _ => (-1, "")
        };
        var isBuiltIn = _workflow.Definition.Id == "demo-environment-check" && phase >= 0;
        var current = isBuiltIn ? phase : view.StepIndex + 1;
        var total = isBuiltIn ? VisiblePhaseCount : view.TotalSteps;
        PhaseText.Text = isBuiltIn ? label : string.Empty;
        StepCountText.Text = view.IsCompleted ? "引导已完成" :
            isBuiltIn ? $"第 {current} 阶段 / 共 {total} 个阶段" : $"第 {current} 步 / 共 {total} 步";
        var progress = (current, total, view.IsCompleted);
        if (_displayedProgress != progress)
        {
            _displayedProgress = progress;
            StepProgress.ItemsSource = Enumerable.Range(1, total)
                .Select(index => view.IsCompleted || index < current ? "Completed" :
                    index == current ? "Current" : "Upcoming").ToArray();
        }
    }

    private void RenderDetection(WorkflowView view)
    {
        var presentation = StabilizeDetectionPresentation(GetDetectionPresentation(view));
        var (title, icon) = presentation switch
        {
            DetectionPresentation.Success => (view.ConnectionTest == ConnectionTestStatus.Succeeded ? "连接测试通过" : "引导已完成", "\uE73E"),
            DetectionPresentation.Attention => (IsBrowserNetworkError(view) ? "浏览器页面加载失败" : "检测需要处理", "\uE7BA"),
            DetectionPresentation.Waiting => (view.IsAutomaticAdvancePaused ? "自动推进已暂停" :
                view.Step.Id == "client-window" && ClientLoginPageDetected ? "等待点击注册" :
                view.Step.Id == "client-window" ? "等待打开客户端" : "等待操作", "\uE823"),
            _ => ("正在检测当前页面", "\uE721")
        };
        var detail = presentation == DetectionPresentation.Checking ? "正在读取当前 ChatGPT 页面，请保持窗口打开。" :
            presentation == DetectionPresentation.Attention && !IsClientEntryStep(view) &&
            view.Step.Id != "connection-test" &&
            !_detectionUnavailable && view.ConnectionTest != ConnectionTestStatus.Failed &&
            !(view.Step.Action == WorkflowAction.OpenPhonePanel && IsPhoneDetectionError())
            ? "请将当前页面切到前台，然后点击“重新检测”。"
            : GetDetectionStatus(view);
        if (!view.IsCompleted && presentation != DetectionPresentation.Attention &&
            _confirmedStep is { } confirmed && Stopwatch.GetElapsedTime(confirmed.Timestamp).TotalSeconds < 1.2)
        {
            presentation = DetectionPresentation.Success;
            (title, icon) = ("上一步已确认", "\uE73E");
            detail = confirmed.StepTitle;
        }

        DetectionCard.Tag = presentation.ToString();
        DetectionIcon.Text = icon;
        DetectionBadgeText.Text = presentation switch
        {
            DetectionPresentation.Checking => "正在检测",
            DetectionPresentation.Waiting => "等待操作",
            DetectionPresentation.Success => "已完成",
            DetectionPresentation.Attention => "需处理",
            _ => "检测"
        };
        if (DetectionTitleText.Text != title || DetectionStatusText.Text != detail)
        {
            DetectionTitleText.Text = title;
            DetectionStatusText.Text = detail;
            UIElementAutomationPeer.FromElement(DetectionTitleText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        RefreshButton.Style = (Style)FindResource("GuideButtonStyle");
        ConfirmButton.Style = (Style)FindResource("GuidePrimaryButtonStyle");
        UpdateDetectionAnimation();
    }

    private DetectionPresentation StabilizeDetectionPresentation(DetectionPresentation actual)
    {
        if (_displayedDetectionPresentation is null)
        {
            _displayedDetectionPresentation = actual;
            _displayedDetectionPresentationStarted = Stopwatch.GetTimestamp();
            return actual;
        }

        if (actual == _displayedDetectionPresentation)
        {
            return actual;
        }

        var current = _displayedDetectionPresentation.Value;
        var canHoldCurrent = current != DetectionPresentation.Success &&
            actual != DetectionPresentation.Success &&
            Stopwatch.GetElapsedTime(_displayedDetectionPresentationStarted) < DetectionPresentationMinimumDuration;
        if (canHoldCurrent)
        {
            return current;
        }

        _displayedDetectionPresentation = actual;
        _displayedDetectionPresentationStarted = Stopwatch.GetTimestamp();
        return actual;
    }

    private DetectionPresentation GetDetectionPresentation(WorkflowView view)
    {
        if (view.IsCompleted)
        {
            return DetectionPresentation.Success;
        }

        if (_captureInProgress)
        {
            return DetectionPresentation.Checking;
        }

        if (IsBrowserNetworkError(view) || _detectionUnavailable || view.ConnectionTest == ConnectionTestStatus.Failed ||
            view.Step.Action == WorkflowAction.OpenPhonePanel && IsPhoneDetectionError())
        {
            return DetectionPresentation.Attention;
        }

        if (view.IsAutomaticAdvancePaused || !view.Step.AutoAdvance)
        {
            return DetectionPresentation.Waiting;
        }

        if (view.IsConditionMet)
        {
            return DetectionPresentation.Checking;
        }

        var browserPage = _snapshot?.BrowserPage;
        var waitingForUser = view.Step.Id switch
        {
            "client-window" => _snapshot is { ChatGptWindowVisible: false } || ClientLoginPageDetected,
            "open-registration" => !BrowserAuthPageDetected,
            "email-verification" => browserPage is BrowserPageState.PasswordCreation or BrowserPageState.Verification,
            "phone-verification" => RegistrationPageDetection.IsPhoneVerification(browserPage) || _phonePanelOpened,
            "name-age" => browserPage == BrowserPageState.NameAge,
            "client-login" => _registrationInstruction is not null,
            "connection-test" => view.IsConnectionTestReady || _snapshot?.ChatGptWindowVisible == true,
            _ => false
        };
        if (waitingForUser)
        {
            return DetectionPresentation.Waiting;
        }

        return view.IsPastTimeout ? DetectionPresentation.Attention : DetectionPresentation.Checking;
    }

    private bool IsPhoneDetectionError() =>
        _snapshot?.BrowserPage is BrowserPageState.PhoneNumberUsed or BrowserPageState.PhoneSendError ||
        _phonePanelWindow?.Session.Snapshot.NumberState is PhonePanelNumberState.CodeTimedOut or
            PhonePanelNumberState.NumberUsed or PhonePanelNumberState.SendFailed;

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                UpdateDetectionAnimation();
                _floatingWindow?.UpdateDetectionAnimation();
            });
        }
    }

    private void UpdateDetectionAnimation()
    {
        RefreshButton.IsEnabled = !_captureInProgress;
        var shouldAnimate = !_closed && IsVisible && WindowState != WindowState.Minimized &&
            Equals(DetectionCard.Tag, DetectionPresentation.Checking.ToString()) &&
            SystemParameters.ClientAreaAnimation;
        if (shouldAnimate == _detectionIconAnimationActive)
        {
            return;
        }

        if (shouldAnimate)
        {
            DetectionDotsRotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation
            {
                From = 0,
                To = 360,
                Duration = TimeSpan.FromSeconds(1.8),
                RepeatBehavior = RepeatBehavior.Forever
            });
        }
        else
        {
            DetectionDotsRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            DetectionDotsRotation.Angle = 0;
        }

        _detectionIconAnimationActive = shouldAnimate;
    }

    private string GetInstruction(WorkflowView view)
    {
        if (view.ConnectionTest == ConnectionTestStatus.Succeeded)
        {
            return "连接成功，可以正常使用了。";
        }

        if (view.ConnectionTest == ConnectionTestStatus.Failed)
        {
            return "连接失败，建议更换其他网络节点后重试。更换后点击“重新检测”，再新建三个对话测试。";
        }

        if (view.IsCompleted)
        {
            return "可以关闭窗口，或重新开始引导。";
        }

        if (IsClientEntryStep(view))
        {
            if (view.Step.Id == "client-window")
            {
                if (_snapshot?.ChatGptPage == ChatGptPageState.Home)
                {
                    return "已识别 ChatGPT 主界面，助手会直接进入第 8 步。";
                }

                if (ClientLoginPageDetected)
                {
                    return "请在 ChatGPT 客户端登录页面点击“注册”进入官网。";
                }

                return _snapshot?.ChatGptWindowVisible == true
                    ? "正在识别 ChatGPT 客户端当前页面。"
                    : "请打开 ChatGPT 客户端。";
            }

            if (IsBrowserNetworkError(view))
            {
                return "官网加载失败。已有节点请先连接后重新检测，没有节点请点击“我没有节点，获取节点”。";
            }

            if (BrowserAuthPageDetected)
            {
                return "已识别 ChatGPT 登录或注册页面，即将进入后续注册流程。";
            }

            return "正在检测浏览器是否正常打开 ChatGPT 登录或注册页面。";
        }

        if (view.Step.Id == "registration-page")
        {
            return _snapshot?.BrowserPage == BrowserPageState.Login
                ? "当前浏览器显示 ChatGPT 登录或注册页面。注册时推荐使用已有的 QQ 邮箱，助手会自动识别下一步。"
                : "当前浏览器显示 ChatGPT 注册页面，请填写常用邮箱，推荐使用已有的 QQ 邮箱，然后点击“继续”，助手会自动识别下一步。";
        }

        if (view.Step.Id is "email-verification" or "name-age" or "client-login")
        {
            return _registrationInstruction ?? view.Step.Instruction;
        }

        return view.Step.Instruction;
    }

    private static string? GetRegistrationInstruction(DetectionSnapshot snapshot, WorkflowView view)
    {
        if (view.Step.Id == "email-verification")
        {
            return snapshot.BrowserPage switch
            {
                BrowserPageState.PasswordCreation => "请在官网设置密码并点击“继续”。若页面提供“使用一次性验证码注册”，也可以选择邮箱验证码。",
                BrowserPageState.Verification => "请查收 OpenAI 邮件，将验证码填入官网并点击“继续”。如未收到，可检查垃圾邮件或在官网重新发送。",
                _ => null
            };
        }

        if (snapshot.BrowserPage == BrowserPageState.NameAge && view.Step.Id == "name-age")
        {
            return view.Step.Instruction;
        }

        if (snapshot.BrowserPage is
            BrowserPageState.WorkspaceSelection or BrowserPageState.OpenClientConfirmation or BrowserPageState.DesktopSignInComplete)
        {
            return "请按页面提示继续。";
        }

        if (!snapshot.ChatGptForeground)
        {
            return null;
        }

        return snapshot.ChatGptPage switch
        {
            ChatGptPageState.Occupation => "职业可以任选，不影响后续使用。建议取消勾选“推荐个性化任务”，然后点击“继续”。",
            ChatGptPageState.Personalization => "请点击页面底部的“跳过”。",
            ChatGptPageState.SkipSetupConfirmation => "请点击“前往 ChatGPT”。",
            ChatGptPageState.WindowsSetup or ChatGptPageState.Login or ChatGptPageState.Registration => "请按页面提示继续。",
            _ => null
        };
    }

    private string GetDetectionStatus(WorkflowView view)
    {
        if (view.IsCompleted)
        {
            return view.ConnectionTest == ConnectionTestStatus.Succeeded ? "客户端已收到正常回复。" : "可以关闭窗口。";
        }

        if (_detectionUnavailable)
        {
            return view.Step.AllowManualConfirmation
                ? "检测暂不可用，你可以手动确认。" : "检测暂不可用，稍后会自动重试。";
        }

        if (view.IsAutomaticAdvancePaused)
        {
            return "已返回上一步，点击“重新检测”恢复自动推进。";
        }

        if (view.Step.Id == "open-registration" && BrowserAuthPageDetected)
        {
            return "已识别浏览器登录或注册页面，正在复查。";
        }

        if (IsClientEntryStep(view))
        {
            if (view.Step.Id == "client-window")
            {
                if (_snapshot?.ChatGptPage == ChatGptPageState.Home)
                {
                    return "已识别 ChatGPT 主界面，正在进入第 8 步。";
                }

                if (ClientLoginPageDetected)
                {
                    return "请在 ChatGPT 客户端点击“注册”进入官网。";
                }

                return _snapshot switch
                {
                    { ChatGptInstalled: false } => "请先安装官方 ChatGPT 客户端。",
                    { ChatGptWindowVisible: true } => "正在识别 ChatGPT 客户端当前页面。",
                    { ChatGptProcessRunning: true } => "客户端已启动，正在等待窗口打开。",
                    not null => "请从 Windows 开始菜单打开 ChatGPT 客户端。",
                    _ => "正在检查 ChatGPT 客户端。"
                };
            }

            if (IsBrowserNetworkError(view))
            {
                return "官网加载失败。已有节点请先连接后重新检测，没有节点请点击“我没有节点，获取节点”。";
            }

            if (BrowserAuthPageDetected)
            {
                return "已识别浏览器登录或注册页面，正在进入下一步。";
            }

            return "正在检测浏览器当前的 ChatGPT 登录或注册页面。";
        }

        if (view.Step.Id == "connection-test")
        {
            if (view.ConnectionTest == ConnectionTestStatus.Failed)
            {
                return "三个测试对话均在重连五次后失败。";
            }

            if (_snapshot?.ChatGptWindowVisible == false)
            {
                return "请打开 ChatGPT 客户端窗口，然后发送上方的测试消息。";
            }

            if (view.IsPastTimeout && !view.IsConnectionTestReady && _snapshot?.ChatGptWindowVisible == true)
            {
                return "如果已经发送，请回到 ChatGPT 窗口，点左上角展开聊天列表。";
            }

            return view.TestConversationCount > 0
                ? $"已识别 {view.TestConversationCount}/{ConnectionTest.RequiredConversations} 个测试对话，正在等待结果。可依次切回测试对话，让助手检查。"
                : "等待你在 ChatGPT 中发送测试消息。";
        }

        if (_snapshot?.BrowserPage == BrowserPageState.NameAge &&
            (view.Step.RequiredSignal == DetectionSignal.BrowserPhoneVerificationCompletePage ||
             view.Step.Id == "name-age" || view.Step.RequiredSignal == DetectionSignal.RegistrationProfileReached))
        {
            return "已检测到姓名和年龄填写页面，请按提示填写后继续。";
        }

        if (view.Step.Id is "name-age" or "client-login")
        {
            return "正在检测当前界面";
        }

        var numberState = _phonePanelWindow?.Session.Snapshot.NumberState;
        if (view.Step.Action == WorkflowAction.OpenPhonePanel &&
            numberState is (PhonePanelNumberState.WaitingForCode or PhonePanelNumberState.CodeTimedOut or
                PhonePanelNumberState.NumberUsed or PhonePanelNumberState.SendFailed))
        {
            return numberState switch
            {
                PhonePanelNumberState.WaitingForCode => "验证码已发送，请回到接码平台查看倒计时。",
                PhonePanelNumberState.CodeTimedOut => "倒计时已结束。若仍未收到验证码，请到服务市场重新取号。",
                PhonePanelNumberState.NumberUsed => "此号码已被使用，请返回接码平台换一个号码。",
                PhonePanelNumberState.SendFailed => "验证码发送报错，请选择 WhatsApp 后再次点击“继续”。",
                _ => "正在检测当前步骤"
            };
        }

        if (_snapshot?.BrowserPage is BrowserPageState.Login or BrowserPageState.Registration or
                BrowserPageState.NetworkError or
                BrowserPageState.Verification or BrowserPageState.PasswordCreation ||
            RegistrationPageDetection.IsPhoneVerification(_snapshot?.BrowserPage))
        {
            return _snapshot?.BrowserPage switch
            {
                BrowserPageState.Login => "已识别浏览器登录页面。",
                BrowserPageState.Registration => "已识别浏览器注册页面。",
                BrowserPageState.NetworkError => "官网加载失败。已有节点请先连接后重新检测，没有节点请点击“我没有节点，获取节点”。",
                BrowserPageState.PasswordCreation => "已识别创建密码页面。",
                BrowserPageState.Verification => "已识别邮箱验证页面。",
                BrowserPageState.PhoneVerification => "已识别手机验证页面，请填写手机号，先选择短信发送。",
                BrowserPageState.PhoneSendError => "验证码发送报错，请选择 WhatsApp 后再次点击“继续”。",
                BrowserPageState.PhoneNumberUsed => "此号码已被使用，请换一个号码重新尝试。",
                BrowserPageState.PhoneCodeSent => "验证码已发送，请查看所选收码渠道。",
                _ => "正在检测当前步骤"
            };
        }

        if (!view.Step.AutoAdvance)
        {
            return "等待确认";
        }

        if (_snapshot?.ChatGptPage == ChatGptPageState.Login)
        {
            return "已识别 ChatGPT 登录页面，请按页面提示继续。";
        }

        if (_snapshot?.ChatGptPage == ChatGptPageState.Home)
        {
            return "已识别 ChatGPT 主界面。";
        }

        return view.IsConditionMet
            ? "已检测到条件，正在复查。"
            : "正在检测当前步骤";
    }

    private void HandlePhoneVerificationPage(DetectionSnapshot snapshot)
    {
        var session = _practice?.PhonePanel.Session ?? _phonePanelWindow?.Session;
        if (session is null)
        {
            return;
        }

        session.MarkCodeWaitExpired();
        if (!snapshot.BrowserForeground)
        {
            return;
        }

        switch (snapshot.BrowserPage)
        {
            case BrowserPageState.PhoneNumberUsed:
                session.MarkNumberUsed();
                break;
            case BrowserPageState.PhoneSendError:
                session.MarkSendFailed(session.Snapshot.VerificationChannel ?? PhoneVerificationChannel.Sms);
                break;
            case BrowserPageState.PhoneCodeSent:
                session.MarkCodeSent(session.Snapshot.VerificationChannel ?? PhoneVerificationChannel.Sms);
                break;
            case BrowserPageState.PhoneVerificationBlocked:
                session.MarkVerificationError(PhoneVerificationError.PhoneSuspended);
                break;
            case BrowserPageState.PhoneVerificationStepExpired:
                session.MarkVerificationError(PhoneVerificationError.InvalidAuthStep);
                break;
            case BrowserPageState.PhoneCodeInvalid:
                session.MarkVerificationError(PhoneVerificationError.InvalidCode);
                break;
            case BrowserPageState.NameAge:
                session.MarkCodeReceived();
                break;
        }
    }

    private async void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        var view = _workflow.GetView();
        var starting = IsWelcomeStep(view);
        if (_workflow.ConfirmCurrentStep())
        {
            _navigationVersion++;
            _confirmedStep = null;
            _registrationInstruction = null;
            if (starting)
            {
                _snapshot = null;
                _lastCaptureTime = null;
                _detectionUnavailable = false;
                EvidenceList.ItemsSource = null;
            }

            ActionStatusText.Text = string.Empty;
            PersistProgress();
            Render();
            if (starting)
            {
                await CaptureAsync();
            }
        }
    }

    private void OpenPractice_Click(object sender, RoutedEventArgs e) => OpenPractice(this);

    internal void OpenPractice(Window owner)
    {
        if (_practice is not null || _practiceOpen)
        {
            return;
        }

        _practiceOpen = true;
        _navigationVersion++;
        try
        {
            var window = CreatePractice();
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.ShowDialog();
        }
        finally
        {
            _practiceOpen = false;
        }
    }

    private async void PracticeSubmit_Click(object sender, RoutedEventArgs e)
    {
        if (_practice is null || !PracticeSubmitButton.IsEnabled)
        {
            return;
        }

        await CapturePracticeAsync();
        _practice.Continue(PracticeInput.Text, PracticeSkipPhone.IsChecked == true);
        if (_practice.Error is null)
        {
            RenderPracticePage();
            if (_practice.Page.Code is not null)
            {
                PracticeInput.Focus();
            }
        }
        else
        {
            PracticeError.Text = _practice.Error;
            PracticeError.Visibility = Visibility.Visible;
            PracticeInput.Focus();
            PracticeInput.SelectAll();
        }

        await CapturePracticeAsync();
    }

    private async Task CapturePracticeAsync()
    {
        await CaptureAsync();
        if (_practice is not null)
        {
            await CaptureAsync();
        }
    }

    private void RenderPracticePage()
    {
        if (_practice is null)
        {
            return;
        }

        var page = _practice.Page;
        PracticePageTitle.Text = page.Title;
        PracticeField.Visibility = page.FieldLabel is null ? Visibility.Collapsed : Visibility.Visible;
        PracticeFieldLabel.Text = page.FieldLabel ?? string.Empty;
        PracticeInput.Text = page.Example ?? string.Empty;
        PracticeInput.IsReadOnly = page.Code is null && !_practice.IsEnteringPhone && !_practice.IsEnteringSmsCode;
        PracticeInput.MaxLength = page.Code is not null || _practice.IsEnteringSmsCode ? 6 : 80;
        PracticeCodeHint.Text = page.Code is { } code ? $"本次演练验证码为 {code}" :
            _practice.IsEnteringPhone ? "在左侧点击“获取手机号并接码”，取号后把号码填到这里。" :
            _practice.IsEnteringSmsCode ? "回到接码平台查看模拟短信，再把短信验证码填到这里。" : string.Empty;
        PracticeCodeHint.Visibility = PracticeCodeHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        PracticeSkipPhone.IsChecked = false;
        PracticeSkipPhone.Visibility = _practice.CanSkipPhone ? Visibility.Visible : Visibility.Collapsed;
        PracticeError.Visibility = Visibility.Collapsed;
        PracticeSubmitButton.Content = page.Action;
        PracticeSubmitButton.Visibility = page.Action.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_workflow.MovePrevious())
        {
            _nodeGuideOpened = false;
            _nodeGuideWindow?.Close();
            _navigationVersion++;
            _confirmedStep = null;
            _registrationInstruction = null;
            ActionStatusText.Text = string.Empty;
            PersistProgress();
            Render();
        }
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        _nodeGuideOpened = false;
        _nodeGuideWindow?.Close();
        _phonePanelWindow?.Close();
        _phonePanelOpened = false;
        _phonePanelSession = null;
        _navigationVersion++;
        _confirmedStep = null;
        _registrationInstruction = null;
        ActionStatusText.Text = string.Empty;
        _workflow.Reset();
        if (_practice is not null)
        {
            _practice.Reset();
            _snapshot = null;
            _lastCaptureTime = null;
            EvidenceList.ItemsSource = null;
            _workflow.ConfirmCurrentStep();
            RenderPracticePage();
        }
        PersistProgress(clear: true);
        Render();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await RefreshDetectionAsync();

    private async Task RefreshDetectionAsync()
    {
        _navigationVersion++;
        _confirmedStep = null;
        _workflow.ResumeAutomaticAdvance();
        _windowChangePending = true;
        Render();
        await CaptureAsync();
    }

    private void OpenBrowserButton_Click(object sender, RoutedEventArgs e) => OpenUrl("https://chatgpt.com/");

    internal void FloatingBack() => BackButton_Click(this, new RoutedEventArgs());

    internal void FloatingReset() => ResetButton_Click(this, new RoutedEventArgs());

    internal Task FloatingRefreshAsync() => RefreshDetectionAsync();

    internal void FloatingConfirm() => ConfirmButton_Click(this, new RoutedEventArgs());

    internal void FloatingOpenBrowser() => OpenBrowserButton_Click(this, new RoutedEventArgs());

    internal void FloatingOpenClient() => OpenClientButton_Click(this, new RoutedEventArgs());

    internal void FloatingOpenNode() => OpenNodeButton_Click(this, new RoutedEventArgs());

    internal void FloatingOpenPhonePanel() => OpenPhonePanelButton_Click(this, new RoutedEventArgs());

    private void OpenNodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_practice is not null)
        {
            return;
        }

        if (_nodeGuideWindow is null)
        {
            var window = new PhonePanelWindow(new PhonePanelSession(), nodeGuide: true) { Owner = this };
            _nodeGuideWindow = window;
            window.ReturnRequested += async () =>
            {
                Activate();
                await RefreshDetectionAsync();
            };
            window.NodeGuideFinished += async () =>
            {
                Activate();
                if (_workflow.GetView().Step.Id == "open-registration" && !BrowserAuthPageDetected &&
                    !await _detector.TryReloadOfficialBrowserPageAsync())
                {
                    ActionStatusText.Text = "请在浏览器重新加载官网，助手会继续检测。";
                }

                await RefreshDetectionAsync();
            };
            window.Closed += (_, _) => _nodeGuideWindow = null;
        }

        _nodeGuideOpened = true;
        Render();
        if (!_nodeGuideWindow.IsVisible)
        {
            _nodeGuideWindow.Show();
        }
        if (_nodeGuideWindow.WindowState == WindowState.Minimized)
        {
            _nodeGuideWindow.WindowState = WindowState.Maximized;
        }
        _nodeGuideWindow.Activate();
    }

    private void OpenPhonePanelButton_Click(object sender, RoutedEventArgs e)
    {
        ShowPhonePanelWindow(GetPhonePanelInitialUrl());
    }

    private string GetPhonePanelInitialUrl() => _phonePanelSession?.Snapshot switch
    {
        { Account: PhonePanelAccountState.Authenticated, NumberState: not PhonePanelNumberState.None } =>
            PhonePanelSession.WorkbenchUrl,
        { Account: PhonePanelAccountState.Authenticated, RechargeConfirmed: true } => PhonePanelSession.SmsUrl,
        { Account: PhonePanelAccountState.Authenticated } => "https://smspanel.dev/app#wallet",
        _ => PhonePanelSession.RegistrationUrl
    };

    private void OpenPhonePanelInBrowser()
    {
        var url = GetPhonePanelInitialUrl();
        _phonePanelWindow?.Close();
        _phonePanelWindow = null;
        _phonePanelOpened = true;
        OpenUrl(url);
        ActionStatusText.Text = "已在外部浏览器打开接码平台，请完成注册、充值和取号。平台页面会在浏览器中保留。";
        Render();
    }

    private void ShowPhonePanelWindow(string initialUrl)
    {
        if (_phonePanelWindow is null)
        {
            _phonePanelSession ??= _practice?.PhonePanel.Session ?? new PhonePanelSession();
            var window = new PhonePanelWindow(_phonePanelSession, initialUrl, practice: _practice?.PhonePanel) { Owner = this };
            _phonePanelWindow = window;
            window.ReturnRequested += () =>
            {
                if (_practice is not null)
                {
                    Activate();
                    PracticeInput.Focus();
                    return;
                }

                if (!_detector.TryActivateBrowserWindow())
                {
                    if (WindowState == WindowState.Minimized)
                    {
                        WindowState = WindowState.Normal;
                    }

                    Activate();
                    ActionStatusText.Text = "请切回 Edge 或 Chrome 中的 ChatGPT 手机验证页面继续。接码平台可通过按钮再次打开。";
                }
                else
                {
                    ActionStatusText.Text = "已切回浏览器，请继续 ChatGPT 手机验证。接码平台窗口会保留。";
                }

            };
            void UpdatePhonePanelStatus(PhonePanelSnapshot snapshot)
            {
                if (_practice?.ReturnToPhoneAfterRetry() == true)
                {
                    RenderPracticePage();
                }

                if (_workflow.GetView().Step.Action == WorkflowAction.OpenPhonePanel)
                {
                    ActionStatusText.Text = snapshot.NumberState switch
                    {
                        PhonePanelNumberState.NumberReady => "已检测到号码，请切回 ChatGPT 官网输入号码，先以短信方式发送验证码，报错后再选择 WhatsApp。",
                        PhonePanelNumberState.NumberUsed => "ChatGPT 提示此号码已被使用，请返回接码平台换一个号码。",
                        PhonePanelNumberState.SendFailed when snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp =>
                            "WhatsApp 发送失败，请返回接码平台换一个号码。",
                        PhonePanelNumberState.SendFailed => "验证码发送报错，请切回 ChatGPT 选择 WhatsApp 后再次点击“继续”。",
                        PhonePanelNumberState.WaitingForCode => "验证码已发送，请回到接码平台查看倒计时。",
                        PhonePanelNumberState.CodeReceived => "已标记收到验证码，请切回 ChatGPT 官网填写验证码。",
                        PhonePanelNumberState.CodeTimedOut => PhonePanelSession.GetCodeTimeoutNotice(snapshot.CodeTimeoutCount),
                        _ when snapshot.VerificationError == PhoneVerificationError.PhoneSuspended =>
                            "官网暂时拒绝本次号码，请返回接码平台换一个号码。",
                        _ when snapshot.VerificationError == PhoneVerificationError.InvalidAuthStep =>
                            "当前验证步骤已失效，请重新进入登录和手机验证流程。",
                        _ when snapshot.VerificationError == PhoneVerificationError.InvalidCode =>
                            "验证码未通过，请回接码平台确认最新短信。",
                        _ when snapshot.Account == PhonePanelAccountState.Authenticated && snapshot.RechargeConfirmed =>
                            PhonePanelSession.MarketInstruction,
                        _ when snapshot.Account == PhonePanelAccountState.Authenticated =>
                            snapshot.Activity == PhonePanelActivityState.ConfirmingRecharge
                                ? "正在检查充值到账，请稍候。"
                                : "请在接码平台完成充值，到账后点击“我已完成充值”。",
                        _ => "请在接码平台独立窗口按提示完成注册或登录。"
                    };
                    Render();
                }
            }
            window.Session.SnapshotChanged += UpdatePhonePanelStatus;
            window.Closed += (_, _) =>
            {
                window.Session.SnapshotChanged -= UpdatePhonePanelStatus;
                _phonePanelWindow = null;
                _phonePanelOpened = false;
                if (!_closed)
                {
                    Render();
                }
            };
        }

        _phonePanelOpened = true;
        if (!_phonePanelWindow.IsVisible)
        {
            _phonePanelWindow.Show();
        }
        if (_phonePanelWindow.WindowState == WindowState.Minimized)
        {
            _phonePanelWindow.WindowState = WindowState.Normal;
        }

        _phonePanelWindow.Activate();
        Render();
    }

    private async void OpenClientButton_Click(object sender, RoutedEventArgs e)
    {
        if (_practice is not null)
        {
            return;
        }

        if (_snapshot?.ChatGptInstalled == false)
        {
            OpenUrl(OfficialChatGpt.StoreUrl);
            return;
        }

        _clientLaunchInProgress = true;
        ActionStatusText.Text = string.Empty;
        Render();
        try
        {
            if (!await OfficialChatGpt.LaunchAsync() && !_closed)
            {
                ActionStatusText.Text = "未能启动客户端。可从开始菜单打开 ChatGPT，或在微软应用商店安装。";
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (!_closed)
            {
                ActionStatusText.Text = "未能启动客户端。请从开始菜单打开 ChatGPT。";
            }
        }
        finally
        {
            _clientLaunchInProgress = false;
            if (!_closed)
            {
                Render();
            }
        }
    }

    private void OpenUrl(string url)
    {
        if (_practice is not null)
        {
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            ActionStatusText.Text = string.Empty;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            ActionStatusText.Text = $"无法打开网页。请在 Edge 或 Chrome 中访问 {url}";
        }

        Render();
    }

    private void PersistProgress(bool clear = false)
    {
        if (_practice is not null)
        {
            return;
        }

        try
        {
            if (clear)
            {
                _progressStore.Clear();
            }
            else
            {
                _progressStore.Save(_workflow.ExportProgress());
            }

            SaveStatusText.Text = string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SaveStatusText.Text = "无法保存本地进度，关闭后可能需要重新开始。";
        }
    }
}

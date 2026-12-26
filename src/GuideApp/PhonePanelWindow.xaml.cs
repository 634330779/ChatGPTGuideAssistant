using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ChatGPTGuideAssistant.GuideCore;
using ChatGPTGuideAssistant.WindowsDetection;
using Microsoft.Web.WebView2.Core;

namespace ChatGPTGuideAssistant;

public partial class PhonePanelWindow : Window
{
    private const string BrowserRuntimeUrl = "https://developer.microsoft.com/zh-cn/microsoft-edge/webview2/";
    private static readonly (string Label, string Instruction)[] NodeSteps =
    [
        ("注册平台", "请在下方注册 SMS Panel平台，已有账号可以直接登录。"),
        ("充值余额", "在「钱包充值」确认可用余额。需要手动进入时，打开「网络加速」，点击「进入服务」。"),
        ("购买订阅", "打开「购买订阅」，选择合适的套餐，用余额购买。"),
        ("下载客户端", "如你没有代理客户端，需要在控制台选择相应的客户端进行下载安装。"),
        ("导入客户端", "点击一键订阅里的导入客户端，或者复制订阅地址到代理客户端，即可导入订阅。"),
        ("打开代理", "检测节点，选择一个正常的节点后打开系统代理")
    ];

    private sealed record NodeStepDisplay(
        string Label, string AccessibleName, bool IsFirst, bool IsCurrent, bool IsComplete);

    private sealed record NetworkPage(string? Subscription, bool DashboardReady, bool TargetReady);

    private readonly PhonePanelWindow _root;
    private readonly PhonePanelSession _session;
    private readonly PhonePanelPractice? _practice;
    private readonly bool _isPopup;
    private readonly bool _nodeGuide;
    private readonly NodeGuideSession? _nodeProgress;
    private readonly string _initialUrl;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _activationTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private CoreWebView2Environment? _environment;
    private Task _observations = Task.CompletedTask;
    private long _sequence;
    private bool _initializing;
    private bool _closed;
    private bool _refreshing;
    private bool _checkingNode;
    private bool _pageLoading = true;
    private string? _browserError;
    private Uri? _externalPage;
    private Uri? _nodeSubscription;
    private NodeGuideStep? _displayedNodeStep;
    private bool _nodeTransitioning;
    private bool _nodeManualAdvancePending;
    private int? _manualPhoneStep;
    private (int Step, PhonePanelAccountState Account, PhonePanelNumberState Number,
        PhoneVerificationChannel? Channel, PhoneVerificationError Error) _lastPhoneGuideState;

    private static readonly string[] PhoneGuideTitles =
    {
        "接码平台注册", "钱包充值", "接码服务取号", "号码已就绪",
        "发送验证码", "等待验证码", "填写验证码"
    };
    private NodeGuideStep? _pendingNodePage;
    private int _nodeStepVersion;

    public PhonePanelSession Session => _session;
    public event Action? ReturnRequested;
    internal event Action? NodeGuideFinished;

    public PhonePanelWindow() : this(null, null, null, false)
    {
    }

    internal PhonePanelWindow(PhonePanelSession session, string? initialUrl = null, bool nodeGuide = false,
        PhonePanelPractice? practice = null) : this(null, session, initialUrl, nodeGuide, practice)
    {
    }

    private PhonePanelWindow(PhonePanelWindow? parent)
        : this(parent, null, null, parent?._nodeGuide ?? false)
    {
    }

    private PhonePanelWindow(PhonePanelWindow? parent, PhonePanelSession? session, string? initialUrl, bool nodeGuide,
        PhonePanelPractice? practice = null)
    {
        InitializeComponent();
        _root = parent?._root ?? this;
        _session = parent?._session ?? session ?? new PhonePanelSession();
        _practice = practice;
        _environment = parent?._environment;
        _isPopup = parent is not null;
        _nodeGuide = nodeGuide;
        _initialUrl = parent?._initialUrl ?? initialUrl ?? PhonePanelSession.RegistrationUrl;
        if (_practice is not null)
        {
            Title = "接码平台 · 注册演练";
            PlatformBrowser.Visibility = Visibility.Collapsed;
            PracticePlatform.Visibility = Visibility.Visible;
            PageOriginText.Text = "演练页面 · 余额、订单、号码和短信均为模拟数据";
            PageOriginText.Visibility = Visibility.Visible;
        }
        if (_isPopup)
        {
            Title = "接码平台网页";
            GuidePanel.Visibility = Visibility.Collapsed;
            LoginButton.Visibility = Visibility.Collapsed;
            ReturnButton.Visibility = Visibility.Collapsed;
        }
        else if (_nodeGuide)
        {
            _nodeProgress = new NodeGuideSession();
            Title = "获取网络节点";
            ClearValue(MaxWidthProperty);
            ClearValue(MaxHeightProperty);
            WindowState = WindowState.Maximized;
            GuideText.Visibility = Visibility.Collapsed;
            GuidePanel.Margin = new Thickness(18, 8, 18, 8);
            GuideTitleText.FontSize = 21;
            ActivityBadge.Margin = new Thickness(0, 4, 0, 0);
            ReturnButton.Visibility = Visibility.Collapsed;
            NodeInstructions.Visibility = Visibility.Visible;
            NodeZoomControls.Visibility = Visibility.Visible;
        }

        _session.SnapshotChanged += Render;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        StateChanged += (_, _) => UpdateActivityAnimation();
        _refreshTimer.Tick += async (_, _) => await RefreshWindowAsync();
        _activationTimer.Tick += (_, _) => ActivationTimer_Tick();
        IsVisibleChanged += async (_, _) =>
        {
            UpdateActivityAnimation();
            if (IsVisible && !_isPopup)
            {
                _refreshTimer.Start();
                if (!_nodeGuide)
                {
                    _activationTimer.Start();
                    ActivationTimer_Tick();
                }
                await RefreshWindowAsync();
            }
            else
            {
                _refreshTimer.Stop();
                _activationTimer.Stop();
            }
        };
        Loaded += async (_, _) =>
        {
            if (!_isPopup && _practice is null)
            {
                await InitializeBrowserAsync(_initialUrl);
            }
        };
        Closed += (_, _) =>
        {
            _closed = true;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            UpdateActivityAnimation();
            _refreshTimer.Stop();
            _activationTimer.Stop();
            _session.SnapshotChanged -= Render;
            PlatformBrowser.Dispose();
        };
        Render(_session.Snapshot);
    }

    private async Task<bool> InitializeBrowserAsync(string? initialUrl)
    {
        if (_closed || _initializing || _practice is not null)
        {
            return false;
        }

        if (PlatformBrowser.CoreWebView2 is not null)
        {
            return true;
        }

        _initializing = true;
        _browserError = null;
        try
        {
            // A writable application profile also preserves sessions across window reopenings.
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChatGPTGuideAssistant", "PhonePanelBrowser");
            var options = new CoreWebView2EnvironmentOptions { Language = "zh-CN" };
            _environment ??= await CoreWebView2Environment.CreateAsync(userDataFolder: profile, options: options);
            if (_closed)
            {
                return false;
            }

            await PlatformBrowser.EnsureCoreWebView2Async(_environment);
            if (_closed)
            {
                return false;
            }

            var core = PlatformBrowser.CoreWebView2 ?? throw new InvalidOperationException("WebView2 initialization did not complete.");
            PlatformBrowser.ZoomFactor = 0.9;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                "if (location.origin === 'https://smspanel.dev') { try { if (!localStorage.getItem('sms_locale')) localStorage.setItem('sms_locale', 'zh-CN'); } catch {} }");
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                "if (location.origin === 'https://proxy.smspanel.dev') { try { localStorage.setItem('nebulax_lang', 'zh-CN'); document.documentElement.lang = 'zh-CN'; } catch {} }");
            core.AddWebResourceRequestedFilter("https://smspanel.dev/api/v1/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += RequestStarted;
            core.WebResourceResponseReceived += ResponseReceived;
            core.NavigationStarting += NavigationStarting;
            core.SourceChanged += (_, _) =>
            {
                UpdatePageOrigin(core.Source);
                if (!_isPopup && !_nodeGuide)
                {
                    _session.ObserveWorkbench(WorkbenchObservation.Unknown, DateTimeOffset.UtcNow);
                }
                if (!_closed && !_isPopup && !_nodeGuide &&
                    _session.Snapshot.NumberState == PhonePanelNumberState.CodeTimedOut &&
                    Uri.TryCreate(core.Source, UriKind.Absolute, out var page) &&
                    PhonePanelSession.IsWorkspace(page) && page.Fragment == "#sms")
                {
                    _session.RetryNumberWithAnotherRegion();
                }
            };
            core.NavigationCompleted += async (_, args) =>
            {
                if (_closed)
                {
                    return;
                }

                _pageLoading = false;
                if (_externalPage is null)
                {
                    _browserError = args.IsSuccess ? null : "网页暂时无法加载，请检查网络后点击刷新。";
                }
                UpdatePageOrigin(core.Source);
                Render(_session.Snapshot);
                if (args.IsSuccess && !_isPopup)
                {
                    await ObserveVerificationPageAsync();
                    await RefreshWindowAsync();
                }
            };
            core.NewWindowRequested += NewWindowRequested;
            core.WindowCloseRequested += (_, _) => Close();
            core.DownloadStarting += (_, args) =>
            {
                args.Cancel = true;
                args.Handled = true;
            };
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            core.ServerCertificateErrorDetected += (_, args) =>
                args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            core.ProcessFailed += (_, _) =>
            {
                _browserError = "网页进程已停止，请关闭此窗口后重新打开。";
                Render(_session.Snapshot);
            };
            core.WebMessageReceived += (_, args) =>
            {
                if (!_closed && Uri.TryCreate(args.Source, UriKind.Absolute, out var source) &&
                    PhonePanelSession.IsPlatform(source) && !PhonePanelSession.IsDemo(source) &&
                    args.WebMessageAsJson == "\"phone-panel-refresh-failed\"")
                {
                    _session.ReportUnavailable("平台状态刷新失败，结果待确认。请检查网络后点击刷新。");
                }
            };
            core.LaunchingExternalUriScheme += (_, args) =>
            {
                args.Cancel = !args.IsUserInitiated ||
                    !(IsPaymentApp(args.Uri) && IsTrustedPage(core.Source) && IsTrustedPage(args.InitiatingOrigin) ||
                      CanImportIntoClashParty(args.Uri, core.Source) && IsNetworkService(args.InitiatingOrigin));
            };
            if (initialUrl is not null)
            {
                core.Navigate(initialUrl);
            }

            RuntimeButton.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            _browserError = "缺少网页运行组件。安装后点击“刷新并重新检测”重试。";
            RuntimeButton.Visibility = Visibility.Visible;
        }
        catch (Exception exception) when (IsBrowserException(exception))
        {
            _browserError = "内嵌网页暂时无法启动，请点击刷新重试。";
        }
        finally
        {
            _initializing = false;
            if (!_closed)
            {
                Render(_session.Snapshot);
            }
        }

        return false;
    }

    private void NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
        {
            args.Cancel = true;
            return;
        }

        if (IsPaymentApp(args.Uri) ||
            args.IsUserInitiated && sender is CoreWebView2 core && CanImportIntoClashParty(args.Uri, core.Source))
        {
            return;
        }

        if (!IsTrustedPage(uri) && args.Uri != "about:blank")
        {
            args.Cancel = true;
            ReportBlockedNavigation(uri);
            return;
        }

        _externalPage = null;
        if (!_isPopup)
        {
            _pageLoading = true;
            _browserError = null;
            Render(_session.Snapshot);
            var sequence = ++_root._sequence;
            if (!_nodeGuide || !IsNetworkService(uri))
            {
                Enqueue(() =>
                {
                    _session.Navigate(uri, sequence);
                    return Task.CompletedTask;
                });
            }
        }
    }

    private void ResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (_closed || sender is not CoreWebView2 core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var page) ||
            !PhonePanelSession.IsPlatform(page) || PhonePanelSession.IsDemo(page) ||
            !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) ||
            !PhonePanelSession.IsObservedEndpoint(uri))
        {
            return;
        }

        var sequence = ++_root._sequence;
        var method = args.Request.Method;
        var status = args.Response.StatusCode;
        var content = ReadContentAsync(args.Response);
        Enqueue(async () =>
        {
            var json = await content;
            if (!_root._closed)
            {
                _session.Observe(uri, method, status, json, sequence);
            }
        });
    }

    private void RequestStarted(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (_closed || _isPopup || sender is not CoreWebView2 core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var page) ||
            !PhonePanelSession.IsPlatform(page) || PhonePanelSession.IsDemo(page) ||
            !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri) ||
            !PhonePanelSession.IsObservedEndpoint(uri))
        {
            return;
        }

        var sequence = ++_root._sequence;
        var method = args.Request.Method;
        Enqueue(() =>
        {
            _session.RequestStarted(uri, method, sequence);
            return Task.CompletedTask;
        });
    }

    private void Enqueue(Func<Task> observation)
    {
        _root._observations = ApplyAfterAsync(_root._observations, observation);
    }

    private async Task ApplyAfterAsync(Task previous, Func<Task> observation)
    {
        try
        {
            await previous;
            if (!_root._closed)
            {
                await observation();
            }
        }
        catch (Exception exception) when (IsBrowserException(exception) || exception is System.Text.Json.JsonException)
        {
            if (!_root._closed)
            {
                _session.ReportUnavailable("页面结果待确认，请刷新重试，也可以手动返回手机验证。");
            }
        }
    }

    private static async Task<string> ReadContentAsync(CoreWebView2WebResourceResponseView response)
    {
        try
        {
            using var stream = await response.GetContentAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (stream is null)
            {
                return "";
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var buffer = new char[262144];
            var count = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            return count == buffer.Length ? "" : new string(buffer, 0, count);
        }
        catch (Exception exception) when (IsBrowserException(exception))
        {
            return "";
        }
    }

    private async Task ObserveVerificationPageAsync()
    {
        if (PlatformBrowser.CoreWebView2 is not { } core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var page) ||
            !PhonePanelSession.IsPlatform(page) || PhonePanelSession.IsDemo(page))
        {
            return;
        }

        try
        {
            var result = await core.ExecuteScriptAsync(
                "location.origin === 'https://smspanel.dev' && Boolean(document.querySelector('#registerVerificationForm')?.getClientRects().length)");
            if (!_closed && core.Source == page.AbsoluteUri && result == "true")
            {
                Enqueue(() =>
                {
                    _session.ObserveVerificationPage();
                    return Task.CompletedTask;
                });
            }
        }
        catch (Exception exception) when (IsBrowserException(exception))
        {
            _session.ReportUnavailable("页面结果待确认，请刷新重试。");
        }
    }

    private async Task RefreshStatusAsync()
    {
        if (_closed || _refreshing || _isPopup || !IsVisible || PlatformBrowser.CoreWebView2 is not { } core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var page) ||
            !PhonePanelSession.IsWorkspace(page))
        {
            return;
        }

        _refreshing = true;
        Render(_session.Snapshot);
        try
        {
            var payment = _session.Snapshot.PaymentId;
            var paymentPath = payment is null ? "" : ", '/api/v1/recharge-requests/" + Uri.EscapeDataString(payment) + "'";
            // These are read-only requests in the page's own session. Responses use the same observer.
            await core.ExecuteScriptAsync($$"""
                (() => {
                    if (location.origin !== 'https://smspanel.dev' || window.__guideRefreshing) return;
                    window.__guideRefreshing = true;
                    const read = path => fetch(path, {credentials:'same-origin', cache:'no-store', signal:AbortSignal.timeout(10000)})
                        .then(async response => { await response.arrayBuffer(); return response.ok; }).catch(() => false);
                    read('/api/v1/me')
                        .then(ok => ok ? Promise.all(['/api/v1/balance'{{paymentPath}}].map(read)) : [false])
                        .then(results => {
                            if (results.some(ok => !ok)) window.chrome.webview.postMessage('phone-panel-refresh-failed');
                        })
                        .finally(() => { window.__guideRefreshing = false; });
                })()
                """);
        }
        catch (Exception exception) when (IsBrowserException(exception))
        {
            _session.ReportUnavailable("页面结果待确认，请刷新重试。");
        }
        finally
        {
            _refreshing = false;
            Render(_session.Snapshot);
        }

        await ObserveWorkbenchAsync();
    }

    private async Task RefreshWindowAsync()
    {
        if (_practice is not null)
        {
            ActivationTimer_Tick();
            return;
        }

        await RefreshStatusAsync();
        await RefreshNodeGuideAsync();
    }

    private static readonly Lazy<string> WorkbenchScript = new(() =>
    {
        using var reader = new StreamReader(typeof(PhonePanelWindow).Assembly
            .GetManifestResourceStream("observe-workbench.js")!);
        return reader.ReadToEnd();
    });

    private async Task ObserveWorkbenchAsync()
    {
        var snapshot = _session.Snapshot;
        if (_closed || _isPopup || _nodeGuide || !IsVisible || PlatformBrowser.CoreWebView2 is not { } core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var page) ||
            !PhonePanelSession.IsWorkspace(page) || page.Fragment != "#workbench" ||
            snapshot.Account != PhonePanelAccountState.Authenticated)
        {
            return;
        }

        try
        {
            var result = await core.ExecuteScriptAsync(WorkbenchScript.Value);
            if (!_closed && IsVisible && core.Source == page.AbsoluteUri && ReferenceEquals(snapshot, _session.Snapshot))
            {
                var observation = result switch
                {
                    "\"assigned\"" => WorkbenchObservation.Assigned,
                    "\"ended\"" => WorkbenchObservation.Ended,
                    "\"empty\"" => WorkbenchObservation.Empty,
                    _ => WorkbenchObservation.Unknown
                };
                _session.ObserveWorkbench(observation, DateTimeOffset.UtcNow);
            }
        }
        catch (Exception exception) when (IsBrowserException(exception))
        {
            // A missing page marker leaves the manual confirmation button available.
        }
    }

    private void ActivationTimer_Tick()
    {
        if (_closed || _isPopup)
        {
            return;
        }

        if (_practice is null)
        {
            _session.MarkCodeWaitExpired();
        }
        else
        {
            _practice.Refresh(DateTimeOffset.UtcNow);
        }
        Render(_session.Snapshot);
    }

    private async void NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Handled = true;
        PhonePanelWindow? popup = null;
        try
        {
            if (_closed || !args.IsUserInitiated || !IsTrustedPage(args.OriginalSourceFrameInfo?.Source) ||
                !Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
            {
                return;
            }

            if (_nodeGuide && IsNetworkService(args.OriginalSourceFrameInfo?.Source) && IsWindowsClientDownload(uri))
            {
                OpenExternalPage(uri);
                return;
            }

            if (!IsTrustedPage(uri) && args.Uri != "about:blank")
            {
                ReportBlockedNavigation(uri);
                return;
            }

            if (_nodeGuide && IsNetworkService(uri) && sender is CoreWebView2 core)
            {
                core.Navigate(uri.AbsoluteUri);
                return;
            }

            popup = new PhonePanelWindow(this) { Owner = this };
            popup.Show();
            if (await popup.InitializeBrowserAsync(null) && !_closed && !popup._closed)
            {
                args.NewWindow = popup.PlatformBrowser.CoreWebView2;
            }
            else
            {
                popup.Close();
            }
        }
        catch (Exception exception) when (IsBrowserException(exception))
        {
            popup?.Close();
            _browserError = "支付网页暂时无法打开，请在平台页面重试。";
            Render(_session.Snapshot);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void Render(PhonePanelSnapshot snapshot)
    {
        if (_nodeProgress is { } progress)
        {
            progress.ObservePlatform(snapshot);
            if (snapshot.Account != PhonePanelAccountState.Authenticated)
            {
                _nodeSubscription = null;
            }
            UpdateNodeGuide();
        }

        PhoneStepHeader.Visibility = _isPopup || _nodeGuide ? Visibility.Collapsed : Visibility.Visible;
        PhoneGuideCard.Visibility = _isPopup || _nodeGuide ? Visibility.Collapsed : Visibility.Visible;
        if (!_isPopup && !_nodeGuide)
        {
            var detectedStep = GetPhoneGuideStep(snapshot);
            var state = (detectedStep, snapshot.Account, snapshot.NumberState,
                snapshot.VerificationChannel, snapshot.VerificationError);
            if (_lastPhoneGuideState != state)
            {
                _lastPhoneGuideState = state;
                _manualPhoneStep = null;
            }

            var currentStep = _manualPhoneStep ?? detectedStep;
            var warning = currentStep == detectedStep ? GetPhoneGuideWarning(snapshot) : null;
            GuideTitleText.Text = warning is not null && snapshot.VerificationError != PhoneVerificationError.None
                ? "手机验证异常"
                : currentStep == PhoneGuideTitles.Length
                    ? "引导已完成"
                    : $"第{currentStep + 1}步　{PhoneGuideTitles[currentStep]}";
            RenderPhoneStepHeader(currentStep);
            RenderPhoneGuide(snapshot, currentStep, warning);
        }
        else if (_nodeGuide)
        {
            GuideTitleText.Text = "获取网络节点";
        }
        GuideText.Text = _nodeGuide ? "在下方网页完成充值和订阅，再下载客户端并连接。" : snapshot.VerificationError switch
        {
            PhoneVerificationError.PhoneSuspended => "官网暂时拒绝本次号码，请回到接码平台换一个号码重试。",
            PhoneVerificationError.InvalidAuthStep => "当前验证步骤已失效，请重新进入登录和手机验证流程。",
            PhoneVerificationError.InvalidCode => "验证码未通过，请回接码平台确认最新短信。仍然失败时请换一个号码。",
            _ => snapshot.Account switch
            {
                PhonePanelAccountState.EmailVerification => "在下方完成接码平台的注册，已有账户可直接登录。",
                PhonePanelAccountState.Expired => "登录已失效，请在下方网页重新登录。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.NumberReady &&
                    snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp =>
                    "请切回 ChatGPT 官网选择 WhatsApp，再次点击“继续”。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.NumberReady =>
                    "已检测到接码平台号码。请切回 ChatGPT 官网输入号码，先以短信方式发送验证码。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.NumberUsed =>
                    "ChatGPT 提示此号码已被使用，请返回接码平台换一个号码重新尝试。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.SendFailed &&
                    snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp =>
                    "WhatsApp 也未成功，请返回接码平台换一个号码。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.SendFailed =>
                    "短信发送失败，请切回 ChatGPT 选择 WhatsApp，再次点击“继续”。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.WaitingForCode =>
                    "验证码已发送，请回到接码平台等待两分钟。接码存在一定失败率，请耐心等待。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.CodeReceived =>
                    "接码平台已收到验证码，请复制最新验证码回 ChatGPT 官网填写。",
                PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.CodeTimedOut =>
                    PhonePanelSession.GetCodeTimeoutNotice(snapshot.CodeTimeoutCount),
                PhonePanelAccountState.Authenticated when snapshot.RechargeConfirmed =>
                    PhonePanelSession.MarketInstruction,
                PhonePanelAccountState.Authenticated when snapshot.Activity == PhonePanelActivityState.ConfirmingRecharge =>
                    "请稍候，助手正在检查充值是否到账。",
                PhonePanelAccountState.Authenticated => "请在平台完成充值，到账后点击“我已完成充值”。",
                _ => "在下方网页填写邮箱和密码，按平台提示完成人机验证并注册。已有账号可直接登录。"
            }
        };

        var (activity, running) = snapshot.Activity switch
        {
            PhonePanelActivityState.Registering => ("正在提交注册", true),
            PhonePanelActivityState.SigningIn => ("正在登录", true),
            PhonePanelActivityState.VerifyingEmail => ("正在提交邮箱验证码", true),
            PhonePanelActivityState.ConfirmingAccount => ("正在确认登录状态", true),
            PhonePanelActivityState.CreatingRecharge => ("正在创建充值订单", true),
            PhonePanelActivityState.ConfirmingRecharge => ("正在检查充值到账", true),
            _ => snapshot.Account switch
            {
                PhonePanelAccountState.Registration => ("等待填写注册信息", false),
                    PhonePanelAccountState.EmailVerification => ("正在检测接码平台注册", true),
                PhonePanelAccountState.Expired => ("登录已失效", false),
                PhonePanelAccountState.Authenticated => snapshot.NumberState switch
                {
                    PhonePanelNumberState.NumberReady => ("已检测到号码", false),
                    PhonePanelNumberState.NumberUsed => ("此号码已被使用", false),
                    PhonePanelNumberState.SendFailed when snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp =>
                        ("WhatsApp 发送失败，请换号码", false),
                    PhonePanelNumberState.SendFailed => ("短信发送失败，请选择 WhatsApp", false),
                    PhonePanelNumberState.WaitingForCode => ("等待验证码", false),
                    PhonePanelNumberState.CodeReceived => ("已收到验证码", false),
                    PhonePanelNumberState.CodeTimedOut => ("两分钟未收到验证码", false),
                    _ => snapshot.Payment switch
                    {
                        PhonePanelPaymentState.Pending => ("正在检测充值到账", true),
                        PhonePanelPaymentState.Paid => ("充值已到账", false),
                        PhonePanelPaymentState.Failed => ("支付失败", false),
                        PhonePanelPaymentState.Expired => ("充值订单已过期", false),
                        PhonePanelPaymentState.Cancelled => ("充值订单已取消", false),
                        PhonePanelPaymentState.Refunded => ("充值已退款", false),
                        PhonePanelPaymentState.Unknown => ("充值结果待确认", false),
                        _ when snapshot.RegistrationCompleted => ("注册完成，已登录", false),
                        _ => (_nodeGuide ? "已登录 SMS Panel" : "已登录，等待取号", false)
                    }
                },
                _ => ("等待平台状态", false)
            }
        };
        if (_refreshing)
        {
            (activity, running) = ("正在检测", true);
        }
        else if (_pageLoading || _initializing)
        {
            (activity, running) = ("正在打开平台", true);
        }
        if (snapshot.Notice is not null)
        {
            (activity, running) = ("检测结果待确认", false);
        }
        if (_browserError is not null)
        {
            (activity, running) = ("检测已暂停", false);
        }

        var paymentIssue = snapshot.NumberState == PhonePanelNumberState.None &&
            snapshot.Payment is (PhonePanelPaymentState.Failed or PhonePanelPaymentState.Expired or
                PhonePanelPaymentState.Cancelled or PhonePanelPaymentState.Refunded or PhonePanelPaymentState.Unknown);
        var attention = _browserError is not null || snapshot.Notice is not null ||
            snapshot.Account == PhonePanelAccountState.Expired || paymentIssue ||
            snapshot.VerificationError != PhoneVerificationError.None ||
            snapshot.NumberState is PhonePanelNumberState.NumberUsed or PhonePanelNumberState.SendFailed or
                PhonePanelNumberState.CodeTimedOut;
        var succeeded = snapshot.Account == PhonePanelAccountState.Authenticated &&
            snapshot.NumberState is not PhonePanelNumberState.WaitingForCode;
        var tone = running ? "Running" : attention ? "Attention" : succeeded ? "Success" : "Waiting";
        ActivityText.Text = activity;
        ActivitySpinner.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ActivityWaitingDot.Visibility = tone == "Waiting" ? Visibility.Visible : Visibility.Collapsed;
        ActivityCheckmark.Visibility = tone == "Success" ? Visibility.Visible : Visibility.Collapsed;
        ActivityWarning.Visibility = tone == "Attention" ? Visibility.Visible : Visibility.Collapsed;
        ActivityBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, tone + "BackgroundBrush");
        ActivityText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, tone + "ForegroundBrush");
        BalanceText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, tone + "ForegroundBrush");
        UpdateActivityAnimation();
        var showBalance = snapshot.Account == PhonePanelAccountState.Authenticated && snapshot.AvailableMinor is not null;
        BalanceDivider.Visibility = showBalance ? Visibility.Visible : Visibility.Collapsed;
        BalanceText.Visibility = showBalance ? Visibility.Visible : Visibility.Collapsed;
        BalanceText.Text = snapshot.AvailableMinor is long minor
            ? $"余额 {(minor / 100m).ToString("0.00", CultureInfo.InvariantCulture)} {snapshot.Currency}"
            : "";
        StatusText.Text = _browserError ?? snapshot.Notice ?? "";
        StatusText.Visibility = string.IsNullOrEmpty(StatusText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ExternalPageButton.Visibility = _externalPage is null ? Visibility.Collapsed : Visibility.Visible;
        LoginButton.Visibility = _isPopup || snapshot.Account == PhonePanelAccountState.Authenticated
            ? Visibility.Collapsed : Visibility.Visible;
        var canGuideNumber = !_isPopup && !_nodeGuide && snapshot.Account == PhonePanelAccountState.Authenticated;
        ActivationActions.Visibility = Visibility.Collapsed;
        ConfirmRechargeButton.Visibility = canGuideNumber && !snapshot.RechargeConfirmed &&
            snapshot.NumberState == PhonePanelNumberState.None ? Visibility.Visible : Visibility.Collapsed;
        CodeSentButton.Visibility = canGuideNumber && snapshot.NumberState == PhonePanelNumberState.NumberReady
            ? Visibility.Visible : Visibility.Collapsed;
        CodeReceivedButton.Visibility = canGuideNumber && snapshot.NumberState == PhonePanelNumberState.WaitingForCode
            ? Visibility.Visible : Visibility.Collapsed;
        RetryRegionButton.Content = snapshot.NumberState == PhonePanelNumberState.NumberUsed ||
            snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp
            ? "换一个号码重试" : "换地区手机号重试";
        RetryRegionButton.Visibility = canGuideNumber &&
            (snapshot.NumberState is (PhonePanelNumberState.NumberUsed or PhonePanelNumberState.CodeTimedOut) ||
                snapshot.NumberState == PhonePanelNumberState.SendFailed &&
                snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp)
            ? Visibility.Visible : Visibility.Collapsed;
        ReturnButton.Content = _nodeGuide ? "我已连接节点，重新检测" : snapshot.NumberState switch
        {
            PhonePanelNumberState.NumberReady => "返回 ChatGPT 输入号码",
            PhonePanelNumberState.SendFailed when snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp =>
                "返回接码平台换号码",
            PhonePanelNumberState.SendFailed => "返回 ChatGPT 选择 WhatsApp",
            PhonePanelNumberState.CodeReceived => "返回 ChatGPT 填写验证码",
            _ => "返回手机验证"
        };
        RenderPracticePlatform(snapshot);
    }

    private void RenderPhoneStepHeader(int currentStep)
    {
        var labels = new[]
        {
            PhoneStep1Text, PhoneStep2Text, PhoneStep3Text, PhoneStep4Text,
            PhoneStep5Text, PhoneStep6Text, PhoneStep7Text
        };

        for (var index = 0; index < labels.Length; index++)
        {
            var completed = index < currentStep;
            var current = index == currentStep;
            labels[index].SetResourceReference(
                System.Windows.Controls.TextBlock.ForegroundProperty,
                completed ? "SuccessForegroundBrush" : current ? "AccentBrush" : "MutedTextBrush");
            labels[index].FontWeight = completed || current ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private static int GetPhoneGuideStep(PhonePanelSnapshot snapshot)
    {
        if (snapshot.VerificationError == PhoneVerificationError.InvalidCode)
        {
            return 6;
        }

        if (snapshot.VerificationError is PhoneVerificationError.PhoneSuspended or
            PhoneVerificationError.InvalidAuthStep ||
            snapshot.NumberState is PhonePanelNumberState.NumberUsed or PhonePanelNumberState.CodeTimedOut)
        {
            return 2;
        }

        return snapshot.Account switch
        {
            PhonePanelAccountState.Unknown or PhonePanelAccountState.Registration or
                PhonePanelAccountState.EmailVerification => 0,
            PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.None &&
                !snapshot.RechargeConfirmed => 1,
            PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.None => 2,
            PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.NumberReady => 3,
            PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.SendFailed => 4,
            PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.WaitingForCode => 5,
            PhonePanelAccountState.Authenticated when snapshot.NumberState == PhonePanelNumberState.CodeReceived => 6,
            _ => 0
        };
    }

    private void NodeBack_Click(object sender, RoutedEventArgs e)
    {
        _nodeProgress?.GoBack();
        Render(_session.Snapshot);
    }

    private void NodeConfirmStep_Click(object sender, RoutedEventArgs e)
    {
        _nodeManualAdvancePending = true;
        _nodeProgress?.ConfirmCurrentStep();
        Render(_session.Snapshot);
    }

    private void AlreadyHaveClient_Click(object sender, RoutedEventArgs e)
    {
        _nodeManualAdvancePending = true;
        _nodeProgress?.ConfirmExistingClient();
        Render(_session.Snapshot);
    }

    private void PhoneGuideBack_Click(object sender, RoutedEventArgs e)
    {
        var current = _manualPhoneStep ?? _lastPhoneGuideState.Step;
        _manualPhoneStep = Math.Max(0, current - 1);
        Render(_session.Snapshot);
    }

    private void PhoneGuideComplete_Click(object sender, RoutedEventArgs e)
    {
        var snapshot = _session.Snapshot;
        var current = _manualPhoneStep ?? _lastPhoneGuideState.Step;
        if (_practice is not null && _manualPhoneStep is null &&
            snapshot.NumberState != PhonePanelNumberState.CodeTimedOut)
        {
            return;
        }
        if (_practice is null && ((current == 4 && _session.ConfirmCodeSent()) ||
            (current == 5 && snapshot.VerificationError == PhoneVerificationError.None && _session.MarkCodeReceived())))
        {
            return;
        }

        if (current == _lastPhoneGuideState.Step && snapshot.NumberState == PhonePanelNumberState.CodeTimedOut)
        {
            EnterServiceMarket_Click(sender, e);
            return;
        }

        _manualPhoneStep = current == 0
            ? null : Math.Min(PhoneGuideTitles.Length, current + 1);
        Render(_session.Snapshot);
    }

    private static string? GetPhoneGuideWarning(PhonePanelSnapshot snapshot) => snapshot.VerificationError switch
    {
        PhoneVerificationError.PhoneSuspended => "当前号码被官网拒绝，请回到服务市场换号码。",
        PhoneVerificationError.InvalidAuthStep => "当前登录验证步骤已失效，请重新进入手机验证。",
        PhoneVerificationError.InvalidCode => "请回接码平台确认最新验证码，旧验证码可能已经失效。",
        _ => snapshot.NumberState switch
        {
            PhonePanelNumberState.NumberUsed => "当前号码已被使用，请按平台页面提示操作。",
            PhonePanelNumberState.SendFailed => snapshot.Notice,
            PhonePanelNumberState.CodeTimedOut => PhonePanelSession.GetCodeTimeoutNotice(snapshot.CodeTimeoutCount),
            _ when snapshot.Account == PhonePanelAccountState.Expired => "登录已失效，请在下方网页重新登录。",
            _ => null
        }
    };

    private void RenderPhoneGuide(PhonePanelSnapshot snapshot, int guideStep, string? warning)
    {
        PhoneGuideCurrentText.Text = warning ?? (guideStep switch
        {
            0 => "在下方完成接码平台的注册，已有账户可直接登录。",
            1 => "请在钱包充值合适的余额，可用于接码和购买节点，不得低于平台的最低充值金额。",
            2 when _practice is not null => "在模拟接码服务中选择服务和地区，获取模拟号码。",
            2 => PhonePanelSession.MarketInstruction,
            3 => "号码就绪后，请切回 ChatGPT 官网填写手机号，优先选择短信。",
            4 => snapshot.VerificationChannel == PhoneVerificationChannel.WhatsApp
                ? "请切回 ChatGPT 官网选择 WhatsApp，再次点击“继续”。"
                : "请在 ChatGPT 官网发送验证码。",
            5 when _practice is not null && snapshot.NumberState == PhonePanelNumberState.WaitingForCode => "在下方等待模拟短信，或点击「演练两分钟超时」。",
            5 when snapshot.NumberState == PhonePanelNumberState.WaitingForCode => PhonePanelSession.CodeWaitInstruction,
            5 => "请在官网确认已发送验证码，再回到接码平台查看。",
            6 => "收到验证码后，请回到 ChatGPT 官网填写并点击“继续”。",
            _ => "请在 ChatGPT 官网查看验证结果。"
        });

        var waitingForCode = snapshot.NumberState == PhonePanelNumberState.WaitingForCode;
        CodeCountdownClock.Visibility = waitingForCode ? Visibility.Visible : Visibility.Collapsed;
        if (waitingForCode)
        {
            var remaining = TimeSpan.FromSeconds(Math.Ceiling(_session.GetCodeWaitRemaining().TotalSeconds));
            CodeCountdownText.Text = remaining.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
        }

        var reviewingRegistration = guideStep == 0 && _manualPhoneStep.HasValue;
        var canNavigate = _practice is null && snapshot.Account == PhonePanelAccountState.Authenticated;
        var choosing = canNavigate && guideStep == 2 && snapshot.NumberState == PhonePanelNumberState.None &&
            snapshot.RechargeConfirmed && snapshot.VerificationError == PhoneVerificationError.None;
        EnterServiceMarketButton.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
        ConfirmNumberButton.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
        OpenWorkbenchButton.Visibility = choosing || (canNavigate && guideStep is 3 or 4 or 5 or 6)
            ? Visibility.Visible : Visibility.Collapsed;
        PhoneGuideActions.Visibility = guideStep > 0 || reviewingRegistration ? Visibility.Visible : Visibility.Collapsed;
        PhoneGuideBackButton.Visibility = guideStep > 0 ? Visibility.Visible : Visibility.Collapsed;
        PhoneGuideCompleteButton.Visibility = !choosing && guideStep < PhoneGuideTitles.Length &&
            (_practice is null || _manualPhoneStep.HasValue || snapshot.NumberState == PhonePanelNumberState.CodeTimedOut)
            ? Visibility.Visible : Visibility.Collapsed;
        PhoneGuideCompleteButton.Content = reviewingRegistration ? "返回当前步骤" :
            snapshot.NumberState == PhonePanelNumberState.CodeTimedOut && guideStep == _lastPhoneGuideState.Step
                ? "进入接码服务" : "已完成";
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
        {
            _ = Dispatcher.InvokeAsync(UpdateActivityAnimation);
        }
    }

    private void UpdateActivityAnimation()
    {
        var allowMotion = !_closed && !_isPopup && IsVisible && WindowState != WindowState.Minimized &&
            SystemParameters.ClientAreaAnimation;
        var rotate = allowMotion && ActivitySpinner.Visibility == Visibility.Visible;
        var pulse = allowMotion && ActivityWaitingDot.Visibility == Visibility.Visible;

        if (rotate != ActivitySpinnerRotation.HasAnimatedProperties)
        {
            ActivitySpinnerRotation.BeginAnimation(RotateTransform.AngleProperty, rotate
                ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.95)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }

        if (pulse != ActivityWaitingDot.HasAnimatedProperties)
        {
            ActivityWaitingDot.BeginAnimation(OpacityProperty, pulse
                ? new DoubleAnimation(1, 0.4, TimeSpan.FromSeconds(0.8))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }
                : null);
        }

        WorkProgressBar.IsIndeterminate = rotate;
        WorkProgressBar.Visibility = rotate ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RefreshPage_Click(object sender, RoutedEventArgs e)
    {
        if (_practice is not null)
        {
            ActivationTimer_Tick();
            return;
        }

        if (PlatformBrowser.CoreWebView2 is null)
        {
            await InitializeBrowserAsync(_isPopup ? "https://smspanel.dev/login" : PhonePanelSession.RegistrationUrl);
        }
        else
        {
            _browserError = null;
            PlatformBrowser.Reload();
        }
    }

    private async void ConfirmRecharge_Click(object sender, RoutedEventArgs e)
    {
        if (!_session.ConfirmRecharge())
        {
            return;
        }

        Render(_session.Snapshot);
        await RefreshStatusAsync();
    }

    private async void EnterServiceMarket_Click(object sender, RoutedEventArgs e)
    {
        if (_practice is not null)
        {
            OpenPracticeMarket();
            return;
        }

        await NavigateWorkspaceAsync(PhonePanelSession.SmsUrl);
    }

    private async void OpenWorkbench_Click(object sender, RoutedEventArgs e) =>
        await NavigateWorkspaceAsync(PhonePanelSession.WorkbenchUrl);

    private async Task NavigateWorkspaceAsync(string target)
    {
        if (await InitializeBrowserAsync(null) && !_closed && PlatformBrowser.CoreWebView2 is { } core)
        {
            _browserError = null;
            try
            {
                if (core.Source != target)
                {
                    core.Navigate(target);
                }
                else if (target == PhonePanelSession.SmsUrl && _session.Snapshot.NumberState == PhonePanelNumberState.CodeTimedOut)
                {
                    _session.RetryNumberWithAnotherRegion();
                }
                else
                {
                    await ObserveWorkbenchAsync();
                }
            }
            catch (Exception exception) when (IsBrowserException(exception))
            {
                _browserError = "页面切换失败，请点击「刷新并重新检测」。";
                Render(_session.Snapshot);
            }
        }
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_practice is not null)
        {
            _practiceSigningIn = !_practiceSigningIn;
            Render(_session.Snapshot);
            return;
        }

        if (await InitializeBrowserAsync(null) && !_closed)
        {
            PlatformBrowser.CoreWebView2.Navigate("https://smspanel.dev/login");
        }
    }

    private void ConfirmNumber_Click(object sender, RoutedEventArgs e)
    {
        _session.ObserveNumberReady(true);
        Render(_session.Snapshot);
    }

    private void CodeSent_Click(object sender, RoutedEventArgs e)
    {
        _session.MarkCodeSent(_session.Snapshot.VerificationChannel ?? PhoneVerificationChannel.Sms);
        Render(_session.Snapshot);
    }

    private void CodeReceived_Click(object sender, RoutedEventArgs e)
    {
        _session.MarkCodeReceived();
        Return_Click(sender, e);
    }

    private void RetryRegion_Click(object sender, RoutedEventArgs e)
    {
        _session.RetryNumberWithAnotherRegion();
        Render(_session.Snapshot);
    }

    private void Return_Click(object sender, RoutedEventArgs e)
    {
        if (!_nodeGuide && _session.Snapshot.NumberState == PhonePanelNumberState.SendFailed &&
            _session.Snapshot.VerificationChannel == PhoneVerificationChannel.Sms)
        {
            _session.SelectVerificationChannel(PhoneVerificationChannel.WhatsApp);
        }

        Hide();
        ReturnRequested?.Invoke();
    }

    private void Runtime_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(BrowserRuntimeUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception) when (IsBrowserException(exception) || exception is Win32Exception)
        {
            _browserError = $"请访问 {BrowserRuntimeUrl} 下载并安装网页运行组件，然后重试。";
            Render(_session.Snapshot);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ReportBlockedNavigation(Uri uri)
    {
        _pageLoading = false;
        _externalPage = PhonePanelSession.IsHttpsPage(uri) ? uri : null;
        _browserError = _externalPage is null
            ? "此链接无法在平台窗口打开。"
            : $"外部网页 {uri.IdnHost} 需要在默认浏览器中打开。";
        Render(_session.Snapshot);
    }

    private void UpdatePageOrigin(string source)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && IsTrustedPage(uri))
        {
            PageOriginText.Text = $"当前网页来源　{uri.IdnHost}";
            PageOriginText.Visibility = Visibility.Visible;
        }
        else
        {
            PageOriginText.Visibility = Visibility.Collapsed;
        }

    }

    private void ExternalPage_Click(object sender, RoutedEventArgs e)
    {
        if (_externalPage is not { } uri)
        {
            return;
        }

        OpenExternalPage(uri);
    }

    private void OpenExternalPage(Uri uri)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            _browserError = "无法启动默认浏览器，请检查 Windows 的默认应用设置后重试。";
            Render(_session.Snapshot);
        }
    }

    private bool IsTrustedPage(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && IsTrustedPage(uri);

    private bool IsTrustedPage(Uri uri) =>
        PhonePanelSession.IsPlatform(uri) || PhonePanelSession.IsPaymentProvider(uri) ||
        _nodeGuide && IsNetworkService(uri);

    private static bool IsNetworkService(Uri uri) =>
        PhonePanelSession.IsHttpsPage(uri) &&
        uri.IdnHost.Equals("proxy.smspanel.dev", StringComparison.OrdinalIgnoreCase) && !PhonePanelSession.IsDemo(uri);

    private static bool IsNetworkService(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && IsNetworkService(uri);

    private static bool IsWindowsClientDownload(Uri uri)
    {
        if (!PhonePanelSession.IsHttpsPage(uri) || uri.IdnHost != "www.mediafire.com")
        {
            return false;
        }

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts is ["file", _, var file, "file"] &&
            file.StartsWith("clash-party-windows-", StringComparison.OrdinalIgnoreCase) &&
            file.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase);
    }

    private bool CanImportIntoClashParty(string value, string? source) =>
        _nodeGuide && IsNetworkService(source) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "clash" &&
        uri.Host == "install-config" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.AbsolutePath is "" or "/" &&
        _root._nodeSubscription is { } subscription &&
        Uri.TryCreate(System.Web.HttpUtility.ParseQueryString(uri.Query)["url"], UriKind.Absolute, out var imported) &&
        ClashPartyDetection.IsSameSubscription(subscription, imported);

    private static bool IsPaymentApp(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme is "weixin" or "alipay" or "alipays";

    private static bool IsBrowserException(Exception exception) => exception is
        InvalidOperationException or COMException or IOException or UnauthorizedAccessException or ArgumentException or TimeoutException;
}

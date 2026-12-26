using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using ChatGPTGuideAssistant.GuideCore;

namespace ChatGPTGuideAssistant.WindowsDetection;

public sealed class WindowsEnvironmentDetector : IEnvironmentDetector
{
    private const uint DwmwaCloaked = 14;
    private static readonly TimeSpan PageProbeInterval = TimeSpan.FromSeconds(1.5);
    private static readonly PropertyCondition BrowserAddressBar = new(
        AutomationElement.ClassNameProperty, "OmniboxViewViews");
    private static readonly Condition BrowserReloadButton = new AndCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
        new OrCondition(new[] { "Reload this page", "Reload", "Refresh", "Refresh this page", "重新加载此页",
            "重新載入這個網頁", "重新加载", "刷新", "刷新此页", "刷新此页面" }.Select(label =>
            new PropertyCondition(AutomationElement.NameProperty, label, PropertyConditionFlags.IgnoreCase)).ToArray()));
    private static readonly string[] ChatGptHomeKeywords =
    {
        "新聊天", "新建聊天", "new chat", "what can i ask", "新对话", "new thread"
    };
    private static readonly string[] ChatGptLoginKeywords =
    {
        "登录", "登陆", "log in", "login", "sign in", "continue with", "继续登录", "continue login"
    };
    private static readonly string[] NewChatLabels = ["New chat", "New thread", "新聊天", "新建聊天", "新对话"];
    private static readonly string[] SignInLabels = ["Log in", "Sign in", "登录", "继续登录", "Continue to log in",
        "Continue to sign in", "使用其他方式登录", "Log in another way", "Sign in another way"];
    private static readonly string[] SignUpLabels = ["Sign up", "Sign up for free", "Create account", "Create an account",
        "注册", "註冊", "立即注册"];
    private static readonly Condition ClientActionControls = new AndCondition(
        new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)),
        new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
        new PropertyCondition(AutomationElement.IsEnabledProperty, true),
        new OrCondition(NewChatLabels.Concat(SignInLabels).Concat(SignUpLabels).Select(label =>
            new PropertyCondition(AutomationElement.NameProperty, label, PropertyConditionFlags.IgnoreCase)).ToArray()));

    private readonly int _sessionId;
    private readonly object _browserWindowSync = new();
    private readonly WindowsOcrRecognizer _ocrRecognizer = new();

    private IntPtr _lastBrowserWindow;
    private string _lastBrowserTitle = string.Empty;
    private DateTimeOffset _lastBrowserOcr = DateTimeOffset.MinValue;
    private BrowserPageState _browserPage = BrowserPageState.Unknown;
    private bool _browserPageProbeCompleted;
    private bool _browserPageFromControls;
    private IntPtr _lastInspectedBrowserWindow;
    private IntPtr _detectedBrowserWindow;
    private IntPtr _officialBrowserWindow;
    private IntPtr _phoneBrowserWindow;
    private HashSet<uint> _browserProcessIds = new();

    private IntPtr _lastClientWindow;
    private string _lastClientTitle = string.Empty;
    private DateTimeOffset _lastClientOcr = DateTimeOffset.MinValue;
    private DateTimeOffset _lastConversationOcr = DateTimeOffset.MinValue;
    private bool _lastClientProbeWasForeground;
    private DateTimeOffset? _clientRegistrationObservedAt;
    private ChatGptPageState _chatGptPage = ChatGptPageState.Unknown;
    private bool _clientPageFromControls;
    private OcrFrame? _clientFrame;

    public WindowsEnvironmentDetector()
    {
        using var process = Process.GetCurrentProcess();
        _sessionId = process.SessionId;
    }

    public Task<DetectionSnapshot> CaptureAsync(CancellationToken cancellationToken = default) =>
        CaptureAsync(includeConversation: false, cancellationToken);

    public Task<DetectionSnapshot> CaptureAsync(bool includeConversation, CancellationToken cancellationToken,
        bool includeBrowserPage = true, bool inspectClientPageInBackground = false, bool forcePageProbe = false) =>
        Task.Run(() => CaptureAsyncCore(includeConversation, includeBrowserPage, inspectClientPageInBackground,
            forcePageProbe, cancellationToken), cancellationToken);

    public bool TryActivateBrowserWindow()
    {
        IntPtr window;
        HashSet<uint> browserProcessIds;
        lock (_browserWindowSync)
        {
            window = _phoneBrowserWindow != IntPtr.Zero
                ? _phoneBrowserWindow
                : _detectedBrowserWindow;
            browserProcessIds = _browserProcessIds;
        }

        if (window == IntPtr.Zero || !IsWindowVisible(window) ||
            GetWindowThreadProcessId(window, out var processId) == 0 || !browserProcessIds.Contains(processId))
        {
            return false;
        }

        if (IsIconic(window))
        {
            ShowWindow(window, 9);
        }

        return SetForegroundWindow(window);
    }

    public Task<bool> TryReloadOfficialBrowserPageAsync() => Task.Run(() =>
    {
        IntPtr window;
        lock (_browserWindowSync)
        {
            window = _officialBrowserWindow;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var processId) == 0 ||
                !_browserProcessIds.Contains(processId))
            {
                return false;
            }
        }

        try
        {
            var address = ReadBrowserAddress(window);
            if (address is null)
            {
                return false;
            }

            var root = AutomationElement.FromHandle(window);
            foreach (AutomationElement button in root.FindAll(TreeScope.Descendants, BrowserReloadButton))
            {
                if (button.Current.IsOffscreen || !button.Current.IsEnabled ||
                    !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                {
                    continue;
                }

                var walker = TreeWalker.ControlViewWalker;
                var parent = walker.GetParent(button);
                while (parent is not null && !parent.Equals(root) && parent.Current.ControlType != ControlType.Document)
                {
                    parent = walker.GetParent(parent);
                }

                if (root.Equals(parent) && address.Equals(ReadBrowserAddress(window)))
                {
                    ((InvokePattern)pattern).Invoke();
                    return true;
                }
            }
        }
        catch (Exception exception) when (IsRecoverableDetectionException(exception))
        {
        }

        return false;
    });

    private async Task<DetectionSnapshot> CaptureAsyncCore(bool includeConversation, bool includeBrowserPage,
        bool inspectClientPageInBackground, bool forcePageProbe, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var edge = includeBrowserPage ? FindProcessIds("msedge") : new HashSet<uint>();
        var chrome = includeBrowserPage ? FindProcessIds("chrome") : new HashSet<uint>();
        var inspectClient = inspectClientPageInBackground || includeConversation;
        var client = inspectClient ? FindProcessIds("ChatGPT") : new HashSet<uint>();
        if (inspectClient)
        {
            client.RemoveWhere(id => !OfficialChatGpt.OwnsProcess((int)id));
        }

        var foregroundWindow = GetForegroundWindow();
        GetWindowThreadProcessId(foregroundWindow, out var foregroundProcess);

        var browserName = edge.Contains(foregroundProcess) ? "Edge" :
            chrome.Contains(foregroundProcess) ? "Chrome" : null;
        var browserForeground = browserName is not null;
        var browserWindow = browserForeground
            ? foregroundWindow
            : FindFirstVisibleWindow(edge.Concat(chrome).ToHashSet());
        lock (_browserWindowSync)
        {
            _detectedBrowserWindow = browserWindow;
            _browserProcessIds = edge.Concat(chrome).ToHashSet();
            if (_phoneBrowserWindow != IntPtr.Zero)
            {
                if (GetWindowThreadProcessId(_phoneBrowserWindow, out var ownerProcess) == 0 ||
                    !_browserProcessIds.Contains(ownerProcess))
                {
                    _phoneBrowserWindow = IntPtr.Zero;
                }
            }
        }

        var clientForeground = client.Contains(foregroundProcess);
        var clientWindow = clientForeground
            ? foregroundWindow
            : FindFirstVisibleWindow(client);
        var clientWindowVisible = clientWindow != IntPtr.Zero;
        var installed = inspectClient ? client.Count > 0 ? true : OfficialChatGpt.IsInstalled() : null;
        var browserPage = includeBrowserPage && browserWindow == _lastInspectedBrowserWindow
            ? _browserPage : BrowserPageState.Unknown;
        var browserPageProbeCompleted = includeBrowserPage && browserWindow == _lastInspectedBrowserWindow &&
            _browserPageProbeCompleted;
        var clientPage = ChatGptPageState.Unknown;
        (bool Observed, string[]? Ids, TestConversationObservation? Conversation) conversation = default;
        var conversationSource = ConversationSource.Accessibility;

        if (includeBrowserPage && browserWindow != IntPtr.Zero)
        {
            var title = WindowCapture.GetTitle(browserWindow);
            if (forcePageProbe || ShouldProbe(browserWindow, title, _lastBrowserWindow, _lastBrowserTitle, _lastBrowserOcr))
            {
                await UpdateBrowserPageAsync(browserWindow, forcePageProbe, cancellationToken);
            }

            browserPage = _browserPage;
            browserPageProbeCompleted = _browserPageProbeCompleted;
            if (RegistrationPageDetection.IsPhoneVerification(browserPage))
            {
                lock (_browserWindowSync)
                {
                    _phoneBrowserWindow = browserWindow;
                }
            }
        }
        else
        {
            _lastBrowserWindow = IntPtr.Zero;
        }

        if ((clientForeground || inspectClientPageInBackground) && clientWindow != IntPtr.Zero)
        {
            var title = WindowCapture.GetTitle(clientWindow);
            if (forcePageProbe || clientForeground != _lastClientProbeWasForeground ||
                ShouldProbe(clientWindow, title, _lastClientWindow, _lastClientTitle, _lastClientOcr))
            {
                await UpdateChatGptPageAsync(clientWindow, clientForeground, includeConversation, cancellationToken);
            }

            clientPage = _chatGptPage;
            if (includeConversation && clientPage == ChatGptPageState.Home &&
                GetForegroundWindow() == clientWindow)
            {
                conversation = ReadConversation(clientWindow, cancellationToken);
                if (!conversation.Observed)
                {
                    if (DateTimeOffset.UtcNow - _lastConversationOcr >= PageProbeInterval)
                    {
                        _lastConversationOcr = DateTimeOffset.UtcNow;
                        try
                        {
                            _clientFrame = await _ocrRecognizer.RecognizeWindowFrameAsync(clientWindow, cancellationToken);
                        }
                        catch (Exception exception) when (IsRecoverableDetectionException(exception))
                        {
                            _clientFrame = null;
                        }
                    }

                    if (_clientFrame is { } frame)
                    {
                        conversation = OcrConversationReader.Read(frame);
                        conversationSource = ConversationSource.Screen;
                    }
                }
            }
        }
        else
        {
            _lastClientWindow = IntPtr.Zero;
            _clientFrame = null;
            _lastConversationOcr = DateTimeOffset.MinValue;
            _clientRegistrationObservedAt = null;
        }

        if (GetForegroundWindow() != foregroundWindow)
        {
            browserPage = BrowserPageState.Unknown;
            clientPage = ChatGptPageState.Unknown;
            conversation = default;
        }

        var evidence = new List<string>();
        if (edge.Count > 0)
        {
            evidence.Add("Edge 正在运行");
        }

        if (chrome.Count > 0)
        {
            evidence.Add("Chrome 正在运行");
        }

        if (browserName is not null)
        {
            evidence.Add($"浏览器窗口跟踪：{browserName} 已处于前台");
        }

        AddBrowserPageEvidence(evidence, browserPage);
        if (browserPage != BrowserPageState.Unknown && _browserPageFromControls)
        {
            evidence.Add("浏览器页面通过控件识别");
        }
        if (client.Count > 0)
        {
            evidence.Add("官方 ChatGPT 客户端进程正在运行");
        }
        else if (installed is bool clientInstalled)
        {
            evidence.Add(clientInstalled ? "官方 ChatGPT 客户端已安装" : "当前账户尚未安装官方 ChatGPT 客户端");
        }

        if (clientWindowVisible)
        {
            evidence.Add("ChatGPT 客户端窗口已打开");
        }
        else if (client.Count > 0)
        {
            evidence.Add("ChatGPT 客户端已启动，等待窗口打开");
        }

        if (clientPage != ChatGptPageState.Unknown && _clientPageFromControls)
        {
            evidence.Add("客户端页面通过控件识别");
        }

        AddChatGptPageEvidence(evidence, clientPage);
        return new DetectionSnapshot
        {
            EdgeRunning = edge.Count > 0,
            ChromeRunning = chrome.Count > 0,
            BrowserForeground = browserForeground,
            BrowserPage = browserPage,
            BrowserPageProbeCompleted = browserPageProbeCompleted,
            ChatGptInstalled = installed,
            ChatGptProcessRunning = client.Count > 0,
            ChatGptWindowVisible = clientWindowVisible,
            ChatGptForeground = clientForeground,
            ChatGptPage = clientPage,
            ConversationListObserved = conversation.Observed,
            ConversationSource = conversationSource,
            VisibleConversationIds = conversation.Ids ?? Array.Empty<string>(),
            TestConversation = conversation.Conversation,
            Evidence = evidence.Distinct().ToArray()
        };
    }

    private async Task UpdateBrowserPageAsync(IntPtr window, bool forcePageProbe, CancellationToken cancellationToken)
    {
        var title = WindowCapture.GetTitle(window);
        var previousPhonePage = _lastInspectedBrowserWindow == window &&
            RegistrationPageDetection.IsPhoneVerification(_browserPage);
        _lastBrowserWindow = window;
        _lastInspectedBrowserWindow = window;
        _lastBrowserTitle = title;
        _lastBrowserOcr = DateTimeOffset.UtcNow;
        _browserPage = BrowserPageState.Unknown;
        _browserPageProbeCompleted = false;
        _browserPageFromControls = false;

        try
        {
            var address = ReadBrowserAddress(window);
            if (address is null)
            {
                return;
            }

            _browserPageProbeCompleted = true;

            var accessibleText = ReadAccessibleText(window, cancellationToken, visibleOnly: true);
            var text = $"{address.AbsoluteUri}\n{title}\n{accessibleText}";
            var candidate = RegistrationPageDetection.BrowserRegistration(text, previousPhonePage);
            var recognized = candidate is not (BrowserPageState.Unknown or BrowserPageState.OpenAi or
                BrowserPageState.Login or BrowserPageState.PhoneVerification);
            if (GetForegroundWindow() == window &&
                (!recognized || forcePageProbe || candidate is BrowserPageState.Login or BrowserPageState.Registration))
            {
                var ocrText = await _ocrRecognizer.RecognizeWindowAsync(window, cancellationToken);
                var locationHint = address.AbsolutePath == "/add-phone" ? "add-phone" : "";
                var ocrCandidate = RegistrationPageDetection.BrowserRegistration(
                    $"{text}\n{ocrText}\n{locationHint}", previousPhonePage);
                if (ocrCandidate == BrowserPageState.NetworkError || !recognized)
                {
                    candidate = ocrCandidate;
                }
            }

            if (address.Equals(ReadBrowserAddress(window)))
            {
                _browserPage = candidate;
                _browserPageFromControls = recognized;
                lock (_browserWindowSync)
                {
                    _officialBrowserWindow = window;
                }
            }
        }
        catch (Exception exception) when (IsRecoverableDetectionException(exception))
        {
            _browserPage = BrowserPageState.Unknown;
        }
    }

    private static Uri? ReadBrowserAddress(IntPtr window)
    {
        var root = AutomationElement.FromHandle(window);
        var addressBar = root.FindFirst(TreeScope.Descendants, BrowserAddressBar);
        if (addressBar is null || addressBar.Current.ControlType != ControlType.Edit ||
            addressBar.Current.HasKeyboardFocus || addressBar.Current.IsOffscreen ||
            !addressBar.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
        {
            return null;
        }

        var walker = TreeWalker.ControlViewWalker;
        for (var parent = walker.GetParent(addressBar); parent is not null && !parent.Equals(root); parent = walker.GetParent(parent))
        {
            if (parent.Current.ControlType == ControlType.Document)
            {
                return null;
            }
        }

        var address = ((ValuePattern)pattern).Current.Value;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && RegistrationPageDetection.IsChatGptSite(uri)
            ? uri : null;
    }

    private async Task UpdateChatGptPageAsync(
        IntPtr window, bool isForeground, bool includeConversation, CancellationToken cancellationToken)
    {
        var title = WindowCapture.GetTitle(window);
        var sameWindow = _lastClientWindow == window && _lastClientTitle == title;
        if (!sameWindow || isForeground != _lastClientProbeWasForeground)
        {
            _lastConversationOcr = DateTimeOffset.MinValue;
            _clientFrame = null;
        }

        _lastClientWindow = window;
        _lastClientTitle = title;
        _lastClientOcr = DateTimeOffset.UtcNow;
        _lastClientProbeWasForeground = isForeground;
        _clientPageFromControls = false;

        try
        {
            var controls = ReadClientActionControls(window);
            _chatGptPage = controls;
            _clientPageFromControls = controls != ChatGptPageState.Unknown;
            OcrFrame? frame = null;
            if (controls == ChatGptPageState.Unknown)
            {
                var accessibleText = ReadAccessibleText(window, cancellationToken, visibleOnly: true);
                var text = $"{title}\n{accessibleText}";
                _chatGptPage = ClassifyChatGptPage(text);
                _clientPageFromControls = _chatGptPage is not (ChatGptPageState.Unknown or ChatGptPageState.Login);
                if (!_clientPageFromControls && isForeground && GetForegroundWindow() == window)
                {
                    frame = await _ocrRecognizer.RecognizeWindowFrameAsync(window, cancellationToken);
                    _chatGptPage = ClassifyChatGptPage($"{text}\n{frame?.Text}");
                }
            }
            if (_chatGptPage == ChatGptPageState.Registration)
            {
                _clientRegistrationObservedAt = DateTimeOffset.UtcNow;
            }
            else if (!isForeground && sameWindow &&
                _chatGptPage is (ChatGptPageState.Unknown or ChatGptPageState.Login) &&
                _clientRegistrationObservedAt is { } observedAt && DateTimeOffset.UtcNow - observedAt < TimeSpan.FromSeconds(8))
            {
                // Keep a recent foreground observation while the user reads the assistant.
                _chatGptPage = ChatGptPageState.Registration;
            }
            else
            {
                _clientRegistrationObservedAt = null;
            }

            if (includeConversation && _chatGptPage == ChatGptPageState.Home && frame is not null)
            {
                _lastConversationOcr = DateTimeOffset.UtcNow;
                _clientFrame = frame;
            }
            else if (_chatGptPage != ChatGptPageState.Home || !includeConversation)
            {
                _clientFrame = null;
            }
        }
        catch (Exception exception) when (IsRecoverableDetectionException(exception))
        {
            _chatGptPage = ChatGptPageState.Unknown;
            _clientRegistrationObservedAt = null;
            _clientFrame = null;
        }
    }

    private static bool ShouldProbe(
        IntPtr window,
        string title,
        IntPtr lastWindow,
        string lastTitle,
        DateTimeOffset lastOcr)
    {
        if (window != lastWindow || !string.Equals(title, lastTitle, StringComparison.Ordinal))
        {
            return true;
        }

        return DateTimeOffset.UtcNow - lastOcr >= PageProbeInterval;
    }

    private static ChatGptPageState ClassifyChatGptPage(string? text)
    {
        var normalized = Normalize(text);
        var setup = RegistrationPageDetection.ClientSetup(normalized);
        if (setup != ChatGptPageState.Unknown)
        {
            return setup;
        }

        if (RegistrationPageDetection.IsClientRegistrationScreen(normalized))
        {
            return ChatGptPageState.Registration;
        }

        if (ContainsAny(normalized, ChatGptHomeKeywords) ||
            normalized.Contains("codex", StringComparison.Ordinal) &&
            normalized.Contains("pull request", StringComparison.Ordinal))
        {
            return ChatGptPageState.Home;
        }

        return ContainsAny(normalized, ChatGptLoginKeywords)
            ? ChatGptPageState.Login : ChatGptPageState.Unknown;
    }

    private static string Normalize(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty :
            System.Text.RegularExpressions.Regex.Replace(
                text.Trim().ToLowerInvariant(), @"(?<=[\u3400-\u9fff])[ \t]+(?=[\u3400-\u9fff])", string.Empty);

    private static bool ContainsAny(string text, IEnumerable<string> keywords) =>
        keywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    private static string ReadAccessibleText(IntPtr window, CancellationToken cancellationToken, bool visibleOnly = false)
    {
        if (window == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            var root = AutomationElement.FromHandle(window);
            return string.Join("\n", ReadElements(root, 240, cancellationToken)
                .Where(element => !visibleOnly || !element.Current.IsOffscreen)
                .Select(element => element.Current.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct());
        }
        catch (Exception exception) when (IsRecoverableDetectionException(exception))
        {
            return string.Empty;
        }
    }

    private static (bool Observed, string[]? Ids, TestConversationObservation? Conversation) ReadConversation(
        IntPtr window, CancellationToken cancellationToken)
    {
        try
        {
            var root = AutomationElement.FromHandle(window);
            return ClientConversationReader.Read(root, ReadElements(root, 900, cancellationToken).ToArray());
        }
        catch (Exception exception) when (IsRecoverableDetectionException(exception))
        {
            return default;
        }
    }

    private static IEnumerable<AutomationElement> ReadElements(
        AutomationElement root, int limit, CancellationToken cancellationToken)
    {
        var walker = TreeWalker.ControlViewWalker;
        var pending = new Queue<AutomationElement>();
        pending.Enqueue(root);
        for (var visited = 0; pending.Count > 0 && visited < limit; visited++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Dequeue();
            yield return current;

            for (var child = walker.GetFirstChild(current); child is not null && pending.Count < limit;
                 child = walker.GetNextSibling(child))
            {
                pending.Enqueue(child);
            }
        }
    }

    private static void AddBrowserPageEvidence(ICollection<string> evidence, BrowserPageState page)
    {
        var label = page switch
        {
            BrowserPageState.OpenAi => "OpenAI/ChatGPT 页面",
            BrowserPageState.Login => "浏览器显示登录页面",
            BrowserPageState.Registration => "浏览器显示注册页面",
            BrowserPageState.Verification => "浏览器显示邮箱验证页面",
            BrowserPageState.PasswordCreation => "浏览器显示创建密码页面",
            BrowserPageState.PhoneVerification => "浏览器显示手机验证页面",
            BrowserPageState.PhoneCodeSent => "浏览器显示验证码已发送页面",
            BrowserPageState.PhoneNumberUsed => "浏览器提示手机号码已被使用",
            BrowserPageState.PhoneSendError => "浏览器提示验证码发送失败",
            BrowserPageState.PhoneVerificationBlocked => "浏览器提示手机验证被拒绝",
            BrowserPageState.PhoneVerificationStepExpired => "浏览器提示手机验证步骤已失效",
            BrowserPageState.PhoneCodeInvalid => "浏览器提示手机验证码错误",
            BrowserPageState.NameAge => "浏览器显示姓名和年龄填写页面",
            BrowserPageState.WorkspaceSelection => "浏览器显示工作空间选择",
            BrowserPageState.OpenClientConfirmation => "浏览器提示打开 ChatGPT 客户端",
            BrowserPageState.DesktopSignInComplete => "浏览器显示桌面端登录已完成",
            _ => null
        };

        if (label is not null)
        {
            evidence.Add($"页面识别：{label}");
        }
    }

    private static void AddChatGptPageEvidence(ICollection<string> evidence, ChatGptPageState page)
    {
        var label = page switch
        {
            ChatGptPageState.Login => "客户端显示登录页面",
            ChatGptPageState.Registration => "已识别客户端注册登录页",
            ChatGptPageState.Home => "客户端显示 ChatGPT 主界面",
            ChatGptPageState.Occupation => "客户端显示职业选择",
            ChatGptPageState.Personalization => "客户端显示可跳过的个性化设置",
            ChatGptPageState.SkipSetupConfirmation => "客户端提示确认跳过设置",
            ChatGptPageState.WindowsSetup => "客户端显示 Windows 设置",
            _ => null
        };

        if (label is not null)
        {
            evidence.Add($"页面识别：{label}");
        }
    }

    private static bool IsRecoverableDetectionException(Exception exception) =>
        exception is ArgumentException or
            COMException or
            ElementNotAvailableException or
            InvalidOperationException or
            UnauthorizedAccessException or
            OperationCanceledException;

    private HashSet<uint> FindProcessIds(string name)
    {
        var ids = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == _sessionId)
                    {
                        ids.Add((uint)process.Id);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
                {
                    // The process may exit while its session is being checked.
                }
            }
        }

        return ids;
    }

    private static ChatGptPageState ReadClientActionControls(IntPtr window)
    {
        try
        {
            var root = AutomationElement.FromHandle(window);
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            var bounds = root.Current.BoundingRectangle;
            using var activation = cache.Activate();
            var names = root.FindAll(TreeScope.Descendants, ClientActionControls)
                .Cast<AutomationElement>()
                .Where(control => bounds.IntersectsWith(control.Cached.BoundingRectangle))
                .Select(control => control.Cached.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var canSignIn = SignInLabels.Any(names.Contains);
            var canSignUp = SignUpLabels.Any(names.Contains);
            if (canSignIn && canSignUp)
            {
                return ChatGptPageState.Registration;
            }

            return !canSignIn && !canSignUp && NewChatLabels.Any(names.Contains)
                ? ChatGptPageState.Home : ChatGptPageState.Unknown;
        }
        catch (Exception exception) when (IsRecoverableDetectionException(exception))
        {
            return ChatGptPageState.Unknown;
        }
    }

    private static IntPtr FindFirstVisibleWindow(HashSet<uint> processes)
    {
        if (processes.Count == 0)
        {
            return IntPtr.Zero;
        }

        var result = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (processes.Contains(owner) && IsWindowVisible(window) && !IsIconic(window) &&
                DwmGetWindowAttribute(window, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked == 0)
            {
                result = window;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        return result;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out int value, int size);
}


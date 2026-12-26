using System.Text.RegularExpressions;

namespace ChatGPTGuideAssistant.GuideCore;

public static class RegistrationPageDetection
{
    private static readonly string NormalizedTestMessage = NormalizeMessage(ConnectionTest.Message);
    private static readonly Regex ChineseOcrSpacing = new(@"(?<=[\u3400-\u9fff])[ \t]+(?=[\u3400-\u9fff])");

    public static bool IsPhoneVerification(BrowserPageState? page) => page is
        BrowserPageState.PhoneVerification or BrowserPageState.PhoneCodeSent or
        BrowserPageState.PhoneNumberUsed or BrowserPageState.PhoneSendError or
        BrowserPageState.PhoneVerificationBlocked or BrowserPageState.PhoneVerificationStepExpired or
        BrowserPageState.PhoneCodeInvalid;

    public static bool IsChatGptSite(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.IdnHost.ToLowerInvariant() is "chatgpt.com" or "www.chatgpt.com" or "chat.openai.com" or
            "auth.openai.com" or "auth0.openai.com";

    public static BrowserPageState BrowserRegistration(string text, bool previousPhoneVerification = false)
    {
        text = ChineseOcrSpacing.Replace(text, string.Empty);
        if (Contains(text, "unable to load site", "unable to load this site", "this site can't be reached",
                "this site can’t be reached", "unable to connect", "service unavailable",
                "bad gateway", "无法加载网站", "无法打开此网页", "网页无法打开", "页面无法加载",
                "网络错误", "无法连接", "连接失败", "安全连接失败", "err_connection",
                "err_network_changed", "err_timed_out", "err_name_not_resolved", "err_internet_disconnected",
                "dns_probe_finished_nxdomain", "err_failed", "502 bad gateway", "503 service unavailable"))
        {
            return BrowserPageState.NetworkError;
        }

        var handoff = BrowserHandoff(text);
        if (handoff != BrowserPageState.Unknown)
        {
            return handoff;
        }

        if (Contains(text, "phone_suspended", "验证过程中出错", "手机验证失败", "phone verification failed") &&
            (previousPhoneVerification || Contains(text, "手机", "phone")))
        {
            return BrowserPageState.PhoneVerificationBlocked;
        }

        if (Contains(text, "invalid_auth_step", "验证步骤已失效", "authentication step is invalid") &&
            (previousPhoneVerification || Contains(text, "手机", "phone")))
        {
            return BrowserPageState.PhoneVerificationStepExpired;
        }

        if (Contains(text, "auth.openai.com/log-in-or-create-account", "auth.openai.com/login",
                "auth.openai.com/log-in", "auth.openai.com/sign-up", "auth.openai.com/create-account"))
        {
            return BrowserPageState.Login;
        }

        var phonePage = Contains(text, "add-phone", "电话号码是必填项", "添加您的电话号码", "添加电话号码",
                "手机验证", "验证手机号", "验证手机号码", "phone verification", "verify your phone",
                "phone number is required", "add your phone number") ||
            Contains(text, "手机号码", "电话号码", "phone number") &&
            Contains(text, "短信", "sms", "whatsapp");
        if (Contains(text, "phone_suspended", "验证过程中出错", "手机验证失败", "phone verification failed") &&
            (phonePage || previousPhoneVerification))
        {
            return BrowserPageState.PhoneVerificationBlocked;
        }

        if (Contains(text, "invalid_auth_step", "验证步骤已失效", "authentication step is invalid") &&
            (phonePage || previousPhoneVerification))
        {
            return BrowserPageState.PhoneVerificationStepExpired;
        }

        if (Contains(text, "此号码已被使用", "该号码已被使用", "电话号码已被使用", "手机号已被使用",
                "phone number already used", "this phone number has already been used",
                "phone number is already in use", "use a different phone number") ||
            phonePage && Contains(text, "请使用其他号码", "number already in use"))
        {
            return BrowserPageState.PhoneNumberUsed;
        }

        if (Contains(text, "请检查您的手机", "请检查你的手机", "已向您的手机发送", "check your phone",
                "check your messages", "已向你的手机发送"))
        {
            return BrowserPageState.PhoneCodeSent;
        }

        if (phonePage)
        {
            var result = PhoneResult(text);
            return result == BrowserPageState.Unknown ? BrowserPageState.PhoneVerification : result;
        }

        if (Contains(text, "确认一下你的年龄", "你的年龄是多少", "年龄是多少", "how old are you",
                "what is your age", "enter your age") ||
            Contains(text, "全名", "姓名", "full name") &&
            Contains(text, "出生日期", "生日", "年龄", "date of birth", "birthday", "age"))
        {
            return BrowserPageState.NameAge;
        }

        if (Contains(text, "检查你的收件箱", "检查您的收件箱", "查看你的收件箱", "验证邮箱", "邮箱验证",
                "确认邮箱", "check your email", "check your inbox", "email verification", "verify your email"))
        {
            return BrowserPageState.Verification;
        }

        if (Contains(text, "创建密码", "设置密码", "create a password", "create your password", "set your password"))
        {
            return BrowserPageState.PasswordCreation;
        }

        if (Contains(text, "创建账户", "创建账号", "create account", "create an account", "create your account") ||
            Contains(text, "注册", "sign up", "signup") && Contains(text, "电子邮件地址", "email address"))
        {
            return BrowserPageState.Registration;
        }

        if (previousPhoneVerification)
        {
            var phoneResult = PhoneResult(text);
            if (phoneResult != BrowserPageState.Unknown)
            {
                return phoneResult;
            }
        }

        if (Contains(text, "登录", "log in", "login", "sign in", "继续登录"))
        {
            return BrowserPageState.Login;
        }

        return Contains(text, "openai", "chatgpt") ? BrowserPageState.OpenAi : BrowserPageState.Unknown;
    }

    private static BrowserPageState PhoneResult(string text)
    {
        if (Contains(text, "验证码错误", "验证码无效", "invalid verification code", "incorrect verification code",
                "incorrect code", "invalid code"))
        {
            return BrowserPageState.PhoneCodeInvalid;
        }

        if (Contains(text, "验证码发送失败", "无法发送验证码", "发送验证码失败", "发送时出错",
                "发送短信失败", "无法发送短信", "暂时无法发送", "failed to send the code",
                "unable to send the code", "couldn't send the code", "error sending the code"))
        {
            return BrowserPageState.PhoneSendError;
        }

        return Contains(text, "验证码已发送", "代码已发送", "输入收到的验证码", "verification code sent",
            "we've sent a code", "we have sent a code", "code sent", "enter the code sent")
            ? BrowserPageState.PhoneCodeSent : BrowserPageState.Unknown;
    }

    public static BrowserPageState BrowserHandoff(string text)
    {
        if (Contains(text, "chatgpt.com") &&
            (Contains(text, "始终允许", "always allow") &&
             Contains(text, "打开此类链接", "open links of this type") ||
             Contains(text, "想要打开此应用程序", "wants to open this application") &&
             Contains(text, "打开", "open") && Contains(text, "取消", "cancel")))
        {
            return BrowserPageState.OpenClientConfirmation;
        }

        if (Contains(text, "打开 ChatGPT", "打开ChatGPT", "open chatgpt") &&
            Contains(text, "可以关闭此标签页", "you can close this tab", "you're signed in", "you’re signed in"))
        {
            return BrowserPageState.DesktopSignInComplete;
        }

        if (Contains(text, "选择一个工作空间", "选择工作空间", "choose a workspace", "select a workspace") &&
            Contains(text, "个人账户", "个人帐户", "personal account", "personal workspace"))
        {
            return BrowserPageState.WorkspaceSelection;
        }

        return BrowserPageState.Unknown;
    }

    public static ChatGptPageState ClientSetup(string text)
    {
        if (Contains(text, "跳过设置", "skip setup") &&
            Contains(text, "前往 ChatGPT", "前往ChatGPT", "go to chatgpt"))
        {
            return ChatGptPageState.SkipSetupConfirmation;
        }

        if (Contains(text, "完成 Windows 设置", "完成Windows设置", "finish windows setup", "complete windows setup") ||
            Contains(text, "Windows 设置", "Windows setup") &&
            Contains(text, "允许此应用对你的设备进行更改", "allow this app to make changes to your device"))
        {
            return ChatGptPageState.WindowsSetup;
        }

        if (Contains(text, "欢迎使用 ChatGPT 桌面版", "欢迎使用ChatGPT桌面版",
                "welcome to chatgpt for desktop", "welcome to chatgpt desktop"))
        {
            if (Contains(text, "推荐个性化任务", "recommend personalized tasks"))
            {
                return ChatGptPageState.Occupation;
            }

            if (Contains(text, "跳过", "skip") ||
                Contains(text, "当前职位", "current role") && Contains(text, "正在思考", "hinking"))
            {
                return ChatGptPageState.Personalization;
            }
        }

        return ChatGptPageState.Unknown;
    }

    public static bool IsClientRegistrationScreen(string text)
    {
        var normalized = ChineseOcrSpacing.Replace(text, string.Empty);
        var hasLoginHeading = Contains(normalized, "登录 ChatGPT", "登录ChatGPT",
            "登入 ChatGPT", "登入ChatGPT", "log in to chatgpt", "sign in to chatgpt");
        var hasContinueLogin = Contains(normalized, "继续登录", "繼續登入",
            "continue to log in", "continue to sign in", "continue login");
        var hasAnotherLogin = Contains(normalized, "使用其他方式登录", "使用其他方式登入",
            "log in another way", "sign in another way", "use another method");
        var lines = normalized.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var hasSignUp = lines.Any(line => line.ToLowerInvariant() is "注册" or "註冊" or "立即注册" or
            "sign up" or "sign up for free" or "create account" or "create an account");
        // The native login screen can be recognized from both sign-in controls
        // even when OCR misses its low-contrast sign-up link.
        return hasLoginHeading && (hasContinueLogin && hasAnotherLogin ||
            hasSignUp && (hasContinueLogin || hasAnotherLogin ||
                lines.Any(line => line.Equals("Continue", StringComparison.OrdinalIgnoreCase))));
    }

    public static bool IsTestMessage(string text) => NormalizeMessage(text) == NormalizedTestMessage;

    private static string NormalizeMessage(string text) =>
        Regex.Replace(text, @"[\s,，?？]+", string.Empty);

    public static TestConversationObservation ObserveConversation(
        string id, bool hasReply, bool isGenerating, string statusText)
    {
        var attempt = Regex.Match(statusText,
            @"(?:reconnecting|重新连接|重连)\s*[:：….,，]*\s*(\d+)\s*[/／]\s*5\b",
            RegexOptions.IgnoreCase);
        var failedAfterFive = Regex.IsMatch(statusText,
            @"(?:(?:重新连接|重连)\s*(?:5|五)\s*次[^\r\n]{0,16}失败|(?:reconnect|retry)\w*\s+failed\s+after\s+5\s+attempts|(?:exceeded|reached)\s+(?:the\s+)?(?:maximum|limit)\s+(?:of\s+)?5\s+(?:retries|attempts))",
            RegexOptions.IgnoreCase);
        var error = failedAfterFive || Contains(statusText, "重连失败", "重新连接失败", "连接失败", "网络错误",
            "流中断", "流式传输中断", "stream disconnected before completion", "connection error",
            "connection failed", "error sending request", "network error", "retry limit exceeded");

        return new TestConversationObservation(id, HasTestMessage: true, hasReply,
            IsReconnecting: isGenerating || attempt.Success && !error,
            ReconnectAttempt: failedAfterFive ? ConnectionTest.RequiredReconnectAttempts :
                int.TryParse(attempt.Groups[1].Value, out var attemptNumber) ? attemptNumber : 0,
            HasConnectionError: error);
    }

    private static bool Contains(string text, params string[] values) =>
        values.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));
}

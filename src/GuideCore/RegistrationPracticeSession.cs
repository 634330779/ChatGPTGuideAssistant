namespace ChatGPTGuideAssistant.GuideCore;

public sealed record RegistrationPracticePage(string Title, string Action,
    string? FieldLabel = null, string? Example = null, string? Code = null);

public sealed class RegistrationPracticeSession
{
    private enum Stage { ClientLogin, Email, Password, EmailCode, Phone, PhoneCode, Profile, Handoff, Home, Reply }

    private const string EmailCode = "246810";
    private Stage _stage;

    public RegistrationPracticePage Page => _stage switch
    {
        Stage.ClientLogin => new("登录 ChatGPT", "注册"),
        Stage.Email => new("创建账户", "继续", "电子邮件地址", "practice@example.invalid"),
        Stage.Password => new("创建密码", "发送邮箱验证码", "演练密码", "Demo-Password-2026"),
        Stage.EmailCode => new("检查你的收件箱", "验证邮箱", "邮箱验证码", Code: EmailCode),
        Stage.Phone => new("电话号码是必填项", "发送模拟短信", "手机号"),
        Stage.PhoneCode => new("手机验证", "验证手机号", "短信验证码"),
        Stage.Profile => new("填写姓名和年龄", "继续", "姓名与年龄", "演练用户，25 岁"),
        Stage.Handoff => new("打开 ChatGPT", "打开模拟客户端"),
        Stage.Home => new("ChatGPT 对话", "发送测试消息", "测试消息", ConnectionTest.Message),
        _ => new("已收到模拟回复", "", "ChatGPT", "你好，连接测试已通过。")
    };

    public bool CanSkipPhone => _stage == Stage.EmailCode;
    public bool IsOnHomePage => _stage == Stage.Home;
    public bool IsEnteringPhone => _stage == Stage.Phone;
    public bool IsEnteringSmsCode => _stage == Stage.PhoneCode;
    public PhonePanelPractice PhonePanel { get; private set; } = new();
    public string? Error { get; private set; }

    public void Reset()
    {
        _stage = Stage.ClientLogin;
        PhonePanel = new PhonePanelPractice();
        Error = null;
    }

    public bool ReturnToPhoneAfterRetry()
    {
        if (!IsEnteringSmsCode || PhonePanel.Session.Snapshot.NumberState != PhonePanelNumberState.None)
        {
            return false;
        }

        _stage = Stage.Phone;
        Error = null;
        return true;
    }

    public void Continue(string input, bool skipPhone)
    {
        if (_stage == Stage.Reply)
        {
            return;
        }

        if (Page.Code is { } code && input.Trim() != code)
        {
            Error = "验证码错误，请输入本页显示的演练验证码。";
            return;
        }

        if (IsEnteringPhone && !PhonePanel.SendSms(input))
        {
            Error = "请先打开接码平台取号，再填写分配给你的模拟号码。";
            return;
        }

        if (IsEnteringSmsCode && input.Trim() != PhonePanel.SmsCode)
        {
            Error = PhonePanel.SmsCode is null ? "请回接码平台查看模拟短信。" :
                "验证码错误，请填写接码平台收到的最新验证码。";
            return;
        }

        Error = null;
        _stage = skipPhone && CanSkipPhone ? Stage.Profile : _stage + 1;
    }

    public DetectionSnapshot Capture()
    {
        var page = Page;
        var browserPage = _stage switch
        {
            Stage.ClientLogin or Stage.Home or Stage.Reply => BrowserPageState.Unknown,
            Stage.PhoneCode => RegistrationPageDetection.BrowserRegistration(
                PhonePanel.SmsCode is not null && Error is not null ? Error : "验证码已发送",
                previousPhoneVerification: true),
            Stage.Handoff => RegistrationPageDetection.BrowserRegistration($"{page.Title} 可以关闭此标签页"),
            _ => RegistrationPageDetection.BrowserRegistration($"{page.Title} {page.FieldLabel}")
        };
        var clientPage = _stage switch
        {
            Stage.ClientLogin when RegistrationPageDetection.IsClientRegistrationScreen(
                $"{page.Title}\n继续登录\n{page.Action}") => ChatGptPageState.Registration,
            Stage.Home or Stage.Reply => ChatGptPageState.Home,
            _ => ChatGptPageState.Unknown
        };
        var browserVisible = browserPage != BrowserPageState.Unknown;
        var home = clientPage == ChatGptPageState.Home;
        return new DetectionSnapshot
        {
            EdgeRunning = browserVisible,
            BrowserForeground = browserVisible,
            BrowserPageProbeCompleted = browserVisible,
            BrowserPage = browserPage,
            ChatGptInstalled = true,
            ChatGptProcessRunning = true,
            ChatGptWindowVisible = true,
            ChatGptForeground = !browserVisible,
            ChatGptPage = clientPage,
            ConversationListObserved = home,
            VisibleConversationIds = _stage == Stage.Reply ? ["practice-conversation"] : [],
            TestConversation = _stage == Stage.Reply
                ? RegistrationPageDetection.ObserveConversation("practice-conversation", hasReply: true,
                    isGenerating: false, statusText: string.Empty)
                : null,
            Evidence = [$"模拟页面：{page.Title}"]
        };
    }
}

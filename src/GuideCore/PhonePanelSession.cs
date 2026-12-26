using System.Text.Json;

namespace ChatGPTGuideAssistant.GuideCore;

public enum PhonePanelAccountState
{
    Unknown,
    Registration,
    EmailVerification,
    Authenticated,
    Expired
}

public enum PhonePanelPaymentState
{
    None,
    Pending,
    Paid,
    Failed,
    Expired,
    Cancelled,
    Refunded,
    Unknown
}

public enum PhonePanelActivityState
{
    None,
    Registering,
    SigningIn,
    VerifyingEmail,
    ConfirmingAccount,
    CreatingRecharge,
    ConfirmingRecharge
}

public enum PhoneVerificationChannel
{
    Sms,
    WhatsApp
}

public enum PhoneVerificationError
{
    None,
    PhoneSuspended,
    InvalidAuthStep,
    InvalidCode
}

public enum PhonePanelNumberState
{
    None,
    NumberReady,
    NumberUsed,
    SendFailed,
    WaitingForCode,
    CodeReceived,
    CodeTimedOut
}

public enum WorkbenchObservation
{
    Unknown,
    Assigned,
    Empty,
    Ended
}

public sealed record PhonePanelSnapshot
{
    public PhonePanelAccountState Account { get; init; }
    public PhonePanelActivityState Activity { get; init; }
    public PhonePanelNumberState NumberState { get; init; }
    public PhoneVerificationChannel? VerificationChannel { get; init; }
    public PhoneVerificationError VerificationError { get; init; }
    public DateTimeOffset? CodeWaitStartedUtc { get; init; }
    public int CodeTimeoutCount { get; init; }
    public int NumberAttempt { get; init; }
    public bool RegistrationCompleted { get; init; }
    public long? AvailableMinor { get; init; }
    public string? Currency { get; init; }
    public string? PaymentId { get; init; }
    public PhonePanelPaymentState Payment { get; init; }
    public bool RechargeConfirmed { get; init; }
    public string? Notice { get; init; }
}

// This state is scoped to one platform window and is never persisted with guide progress.
public sealed class PhonePanelSession
{
    public const string RegistrationUrl = "https://smspanel.dev/register?ref=F9C8BEB5D259FF91";
    public const string SmsUrl = "https://smspanel.dev/app#sms";
    public const string WorkbenchUrl = "https://smspanel.dev/app#workbench";
    public const string RecommendedRegionsText = "美国、印度、英国、哥伦比亚、日本、菲律宾";
    public const string MarketInstruction = "在「服务市场」打开「接码服务」，选择「单次取号」和 OpenAI/ChatGPT，再选择地区。取号后到「工作台」查看当前订单。";
    public const string CodeWaitInstruction = "在「工作台」的「单次取号」中查看短信。若倒计时结束仍未收到验证码，请返回「接码服务」。";
    public static readonly TimeSpan CodeWaitDuration = TimeSpan.FromMinutes(2);
    private const string ApiPrefix = "/api/v1/";
    private string? _accountId;
    private bool _registrationObserved;
    private readonly Dictionary<string, long> _lastResponse = new();
    private readonly HashSet<string> _trackedPayments = new();
    private long _accountBoundary;
    private long _lastPaymentResponse;
    private bool _rechargeConfirmationRequested;
    private bool _trackingWorkbenchOrder;
    private DateTimeOffset? _emptyWorkbenchSince;

    public PhonePanelSnapshot Snapshot { get; private set; } = new();
    public event Action<PhonePanelSnapshot>? SnapshotChanged;

    public static bool IsPlatform(Uri uri) =>
        IsHttpsPage(uri) && uri.IdnHost.Equals("smspanel.dev", StringComparison.OrdinalIgnoreCase);

    public static bool IsHttpsPage(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.HostNameType == UriHostNameType.Dns && string.IsNullOrEmpty(uri.UserInfo);

    public static bool IsPaymentProvider(Uri uri) =>
        IsHttpsPage(uri) && (IsOnDomain(uri.IdnHost, "alipay.com") ||
            IsOnDomain(uri.IdnHost, "tenpay.com") || IsOnDomain(uri.IdnHost, "weixin.qq.com"));

    private static bool IsOnDomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    public static bool IsDemo(Uri uri) =>
        uri.Query.TrimStart('?').Split('&').Any(part =>
            Uri.UnescapeDataString(part.Split('=')[0]).Equals("demo", StringComparison.OrdinalIgnoreCase) &&
            part.Contains('=') && Uri.UnescapeDataString(part[(part.IndexOf('=') + 1)..]) == "1");

    public static bool IsWorkspace(Uri uri) => IsPlatform(uri) && !IsDemo(uri) &&
        uri.AbsolutePath is "/app" or "/app.html";

    public static bool IsObservedEndpoint(Uri uri)
    {
        if (!IsPlatform(uri) || IsDemo(uri) || !uri.AbsolutePath.StartsWith(ApiPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var route = uri.AbsolutePath[ApiPrefix.Length..];
        return route is "me" or "balance" or "auth/register" or "auth/login" or "auth/logout" or
            "auth/email-verifications/confirm" or "cards/redeem" ||
            route == "recharge-requests" || route.StartsWith("recharge-requests/", StringComparison.Ordinal);
    }

    public void Navigate(Uri uri, long sequence)
    {
        _emptyWorkbenchSince = null;
        if (!IsPlatform(uri))
        {
            Set(Snapshot with { Notice = "正在打开平台支付页面，完成后请返回接码平台确认状态。" });
        }
        else if (IsDemo(uri))
        {
            ClearAccount(sequence);
            Set(Snapshot with { Notice = "当前页面的结果待确认，请返回接码平台正式页面。" });
        }
        else if (uri.AbsolutePath is "/login" or "/login.html")
        {
            ClearAccount(sequence);
        }
        else if (uri.AbsolutePath is "/register" or "/register.html")
        {
            ClearAccount(sequence);
            Set(Snapshot with { Account = PhonePanelAccountState.Registration });
        }
    }

    public void ReportUnavailable(string notice) =>
        Set(Snapshot with
        {
            Activity = PhonePanelActivityState.None,
            AvailableMinor = null,
            Currency = null,
            Notice = notice
        });

    public void RequestStarted(Uri uri, string method, long sequence)
    {
        if (!IsObservedEndpoint(uri) || method != "POST")
        {
            return;
        }

        var route = uri.AbsolutePath[ApiPrefix.Length..];
        var activity = (route, method) switch
        {
            ("auth/register", "POST") => PhonePanelActivityState.Registering,
            ("auth/login", "POST") => PhonePanelActivityState.SigningIn,
            ("auth/email-verifications/confirm", "POST") => PhonePanelActivityState.VerifyingEmail,
            ("recharge-requests", "POST") or ("cards/redeem", "POST") => PhonePanelActivityState.CreatingRecharge,
            _ => PhonePanelActivityState.None
        };
        if (activity != PhonePanelActivityState.None)
        {
            if (activity == PhonePanelActivityState.CreatingRecharge)
            {
                _lastPaymentResponse = sequence;
            }

            Set(Snapshot with
            {
                Activity = activity,
                PaymentId = activity == PhonePanelActivityState.CreatingRecharge ? null : Snapshot.PaymentId,
                Payment = activity == PhonePanelActivityState.CreatingRecharge ? PhonePanelPaymentState.None : Snapshot.Payment,
                Notice = null
            });
        }
    }

    public bool ConfirmRecharge()
    {
        if (Snapshot.Account != PhonePanelAccountState.Authenticated || Snapshot.RechargeConfirmed)
        {
            return false;
        }

        Set(Snapshot with
        {
            Activity = PhonePanelActivityState.ConfirmingRecharge,
            Notice = "正在检查充值到账，请稍候。"
        });
        _rechargeConfirmationRequested = true;
        return true;
    }

    public void ObserveVerificationPage()
    {
        if (Snapshot.Account != PhonePanelAccountState.Authenticated)
        {
            _registrationObserved = true;
            Set(Snapshot with
            {
                Account = PhonePanelAccountState.EmailVerification,
                Activity = PhonePanelActivityState.None
            });
        }
    }

    public void ObserveWorkbench(WorkbenchObservation observation, DateTimeOffset now)
    {
        if (observation != WorkbenchObservation.Empty)
        {
            _emptyWorkbenchSince = null;
        }

        if (Snapshot.Account != PhonePanelAccountState.Authenticated ||
            Snapshot.VerificationError != PhoneVerificationError.None)
        {
            return;
        }

        if (observation == WorkbenchObservation.Assigned)
        {
            if (ObserveNumberReady(true))
            {
                _trackingWorkbenchOrder = true;
            }
            return;
        }

        // A hidden tab or a missing element says nothing about the current order.
        // Manual confirmation and completed verification stay under user control.
        if (!_trackingWorkbenchOrder ||
            Snapshot.NumberState is not (PhonePanelNumberState.NumberReady or PhonePanelNumberState.WaitingForCode) ||
            observation is not (WorkbenchObservation.Empty or WorkbenchObservation.Ended))
        {
            return;
        }
        if (observation == WorkbenchObservation.Empty)
        {
            // A just-loaded workbench can show its empty placeholder before the first order arrives.
            _emptyWorkbenchSince ??= now;
            if (now - _emptyWorkbenchSince.Value < TimeSpan.FromSeconds(3))
            {
                return;
            }
        }

        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.None,
            VerificationChannel = null,
            CodeWaitStartedUtc = null,
            NumberAttempt = Snapshot.NumberAttempt + 1,
            Notice = "当前订单已结束或工作台已清空，请核对订单状态。"
        });
    }

    public bool ObserveNumberReady(bool isReady)
    {
        if (!isReady || Snapshot.Account != PhonePanelAccountState.Authenticated ||
            Snapshot.NumberState is PhonePanelNumberState.NumberReady or PhonePanelNumberState.WaitingForCode or
                PhonePanelNumberState.CodeReceived or PhonePanelNumberState.NumberUsed or
                PhonePanelNumberState.SendFailed or PhonePanelNumberState.CodeTimedOut)
        {
            return false;
        }

        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.NumberReady,
            VerificationChannel = null,
            VerificationError = PhoneVerificationError.None,
            CodeWaitStartedUtc = null,
            Notice = null
        });
        return true;
    }

    public bool MarkCodeSent(DateTimeOffset? sentAtUtc = null) =>
        MarkCodeSent(PhoneVerificationChannel.Sms, sentAtUtc);

    public bool MarkCodeSent(PhoneVerificationChannel channel, DateTimeOffset? sentAtUtc = null)
    {
        if (Snapshot.NumberState is not (PhonePanelNumberState.NumberReady or PhonePanelNumberState.SendFailed))
        {
            return false;
        }

        return StartCodeWait(channel, sentAtUtc);
    }

    public bool ConfirmCodeSent()
    {
        if (Snapshot.Account != PhonePanelAccountState.Authenticated ||
            Snapshot.VerificationError != PhoneVerificationError.None ||
            Snapshot.NumberState is not (PhonePanelNumberState.None or PhonePanelNumberState.NumberReady))
        {
            return false;
        }

        return StartCodeWait(Snapshot.VerificationChannel ?? PhoneVerificationChannel.Sms, null);
    }

    private bool StartCodeWait(PhoneVerificationChannel channel, DateTimeOffset? sentAtUtc)
    {
        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.WaitingForCode,
            VerificationChannel = channel,
            VerificationError = PhoneVerificationError.None,
            CodeWaitStartedUtc = sentAtUtc ?? DateTimeOffset.UtcNow,
            Notice = null
        });
        return true;
    }

    public bool MarkNumberUsed()
    {
        if (Snapshot.NumberState is not (PhonePanelNumberState.NumberReady or PhonePanelNumberState.SendFailed))
        {
            return false;
        }

        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.NumberUsed,
            VerificationChannel = null,
            VerificationError = PhoneVerificationError.None,
            CodeWaitStartedUtc = null,
            Notice = "ChatGPT 提示此号码已被使用，请换一个号码重新尝试。"
        });
        return true;
    }

    public bool MarkSendFailed() => MarkSendFailed(PhoneVerificationChannel.Sms);

    public bool MarkSendFailed(PhoneVerificationChannel channel)
    {
        if (Snapshot.NumberState is not (PhonePanelNumberState.NumberReady or PhonePanelNumberState.SendFailed))
        {
            return false;
        }

        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.SendFailed,
            VerificationChannel = channel,
            VerificationError = PhoneVerificationError.None,
            CodeWaitStartedUtc = null,
            Notice = channel == PhoneVerificationChannel.Sms
                ? "短信发送失败，请改选 WhatsApp 后再次点击“继续”。"
                : "WhatsApp 发送失败，请换一个号码重新尝试。"
        });
        return true;
    }

    public bool SelectVerificationChannel(PhoneVerificationChannel channel)
    {
        if (Snapshot.NumberState != PhonePanelNumberState.SendFailed ||
            channel == PhoneVerificationChannel.Sms)
        {
            return false;
        }

        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.NumberReady,
            VerificationChannel = channel,
            VerificationError = PhoneVerificationError.None,
            Notice = "已切换 WhatsApp，请回到 ChatGPT 官网再次点击“继续”。"
        });
        return true;
    }

    public bool MarkVerificationError(PhoneVerificationError error)
    {
        if (error == PhoneVerificationError.None)
        {
            return false;
        }

        var notice = error switch
        {
            PhoneVerificationError.PhoneSuspended => "官网暂时拒绝本次号码，请回到接码平台换一个号码重试。",
            PhoneVerificationError.InvalidAuthStep => "当前验证步骤已失效，请重新进入登录和手机验证流程。",
            PhoneVerificationError.InvalidCode => "验证码未通过，请回接码平台确认最新短信。仍然失败时请换一个号码。",
            _ => "手机验证结果待确认，请刷新页面后重试。"
        };
        Set(Snapshot with { VerificationError = error, Notice = notice });
        return true;
    }

    public bool MarkCodeReceived()
    {
        if (Snapshot.NumberState != PhonePanelNumberState.WaitingForCode)
        {
            return false;
        }

        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.CodeReceived,
            VerificationError = PhoneVerificationError.None,
            CodeWaitStartedUtc = null,
            CodeTimeoutCount = 0,
            Notice = null
        });
        return true;
    }

    public bool MarkCodeWaitExpired(DateTimeOffset? nowUtc = null)
    {
        if (Snapshot.NumberState != PhonePanelNumberState.WaitingForCode ||
            Snapshot.CodeWaitStartedUtc is not { } startedAtUtc ||
            (nowUtc ?? DateTimeOffset.UtcNow) - startedAtUtc < CodeWaitDuration)
        {
            return false;
        }

        var timeoutCount = Snapshot.CodeTimeoutCount + 1;
        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.CodeTimedOut,
            VerificationError = PhoneVerificationError.None,
            VerificationChannel = null,
            CodeWaitStartedUtc = null,
            CodeTimeoutCount = timeoutCount,
            Notice = GetCodeTimeoutNotice(timeoutCount)
        });
        return true;
    }

    public static string GetCodeTimeoutNotice(int timeoutCount) => timeoutCount switch
    {
        >= 3 => "已连续三次未收到验证码。请更换节点或稍后到服务市场重新取号，请勿频繁取号。",
        2 => "已连续两次未收到验证码，请到服务市场重新取号。",
        _ => "倒计时已结束，仍未收到验证码。请到服务市场重新取号。"
    };

    public TimeSpan GetCodeWaitRemaining(DateTimeOffset? nowUtc = null)
    {
        if (Snapshot.NumberState != PhonePanelNumberState.WaitingForCode ||
            Snapshot.CodeWaitStartedUtc is not { } startedAtUtc)
        {
            return TimeSpan.Zero;
        }

        var remaining = CodeWaitDuration - ((nowUtc ?? DateTimeOffset.UtcNow) - startedAtUtc);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    public bool RetryNumberWithAnotherRegion()
    {
        if (Snapshot.Account != PhonePanelAccountState.Authenticated ||
            Snapshot.NumberState is not (PhonePanelNumberState.CodeTimedOut or PhonePanelNumberState.WaitingForCode or
                PhonePanelNumberState.NumberUsed or PhonePanelNumberState.SendFailed))
        {
            return false;
        }

        var attempt = Snapshot.NumberAttempt + 1;
        var notice = Snapshot.CodeTimeoutCount switch
        {
            >= 3 => "已连续三次未收到验证码，可能与网络、设备或当前时间段有关。请更换节点或稍后重试，请勿频繁取号。",
            2 => "已连续两次未收到验证码，建议更换推荐地区的号码后重试。",
            _ => "已开始新的取号尝试，建议优先选择美国、印度、英国、哥伦比亚、日本或菲律宾等地区。"
        };
        Set(Snapshot with
        {
            NumberState = PhonePanelNumberState.None,
            VerificationChannel = null,
            VerificationError = PhoneVerificationError.None,
            CodeWaitStartedUtc = null,
            NumberAttempt = attempt,
            Notice = notice
        });
        return true;
    }

    // Sequence numbers are allocated when a response arrives, before its body is read asynchronously.
    public void Observe(Uri uri, string method, int statusCode, string json, long sequence)
    {
        if (!IsObservedEndpoint(uri) || sequence < _accountBoundary)
        {
            return;
        }

        var route = uri.AbsolutePath[ApiPrefix.Length..];
        var key = route.StartsWith("recharge-requests/", StringComparison.Ordinal) ? route : method + " " + route;
        if (_lastResponse.TryGetValue(key, out var previous) && sequence <= previous)
        {
            return;
        }

        _lastResponse[key] = sequence;
        if (statusCode == 401 && route != "auth/login")
        {
            ClearAccount(sequence);
            Set(Snapshot with { Account = PhonePanelAccountState.Expired });
            return;
        }

        if (statusCode is < 200 or >= 300)
        {
            Set(Snapshot with
            {
                Activity = PhonePanelActivityState.None,
                AvailableMinor = route == "balance" ? null : Snapshot.AvailableMinor,
                Currency = route == "balance" ? null : Snapshot.Currency,
                Notice = "平台暂未确认操作结果，请查看网页提示或刷新重试。"
            });
            return;
        }

        if (route == "auth/logout")
        {
            ClearAccount(sequence);
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("data", out var data) ||
                (data.ValueKind != JsonValueKind.Object && !(route == "recharge-requests" &&
                    method == "GET" && data.ValueKind == JsonValueKind.Array)))
            {
                ReportUnavailable("页面结果待确认，请刷新重试，也可以手动返回手机验证。");
                return;
            }

            ApplyResponse(route, method, statusCode, data, sequence);
        }
        catch (JsonException)
        {
            ReportUnavailable("页面结果待确认，请刷新重试，也可以手动返回手机验证。");
        }
    }

    private void ApplyResponse(string route, string method, int statusCode, JsonElement data, long sequence)
    {
        if (route == "auth/register" && method == "POST")
        {
            ClearAccount(sequence);
            _registrationObserved = true;
            var waiting = statusCode == 202 ||
                (data.TryGetProperty("verification_required", out var required) && required.ValueKind == JsonValueKind.True);
            Set(Snapshot with
            {
                Account = waiting ? PhonePanelAccountState.EmailVerification : PhonePanelAccountState.Unknown,
                Activity = PhonePanelActivityState.None
            });
        }
        else if (route == "auth/email-verifications/confirm" && method == "POST")
        {
            _registrationObserved = true;
            Set(Snapshot with
            {
                Account = PhonePanelAccountState.Unknown,
                Activity = PhonePanelActivityState.ConfirmingAccount,
                Notice = null
            });
        }
        else if (route == "auth/login" && method == "POST")
        {
            ClearAccount(sequence);
            var requiresVerification = data.TryGetProperty("mfa_required", out var mfaRequired) &&
                mfaRequired.ValueKind == JsonValueKind.True;
            Set(Snapshot with
            {
                Activity = requiresVerification ? PhonePanelActivityState.None : PhonePanelActivityState.ConfirmingAccount
            });
        }
        else if (route == "me" && method == "GET")
        {
            var accountId = ReadString(data, "id");
            if (string.IsNullOrWhiteSpace(accountId))
            {
                ReportUnavailable("平台登录状态待确认，请刷新重试。");
                return;
            }

            if (_accountId is not null && _accountId != accountId)
            {
                ClearAccount(sequence);
            }

            _accountId = accountId;
            Set(Snapshot with
            {
                Account = PhonePanelAccountState.Authenticated,
                RegistrationCompleted = _registrationObserved,
                Activity = PhonePanelActivityState.None,
                Notice = null
            });
        }
        else if (Snapshot.Account == PhonePanelAccountState.Authenticated)
        {
            ApplyAccountResponse(route, method, data, sequence);
        }
    }

    private void ApplyAccountResponse(string route, string method, JsonElement data, long sequence)
    {
        if (route == "balance" && method == "GET")
        {
            if (data.TryGetProperty("available", out var available) && available.ValueKind == JsonValueKind.Object &&
                available.TryGetProperty("amount_minor", out var amount) && amount.ValueKind == JsonValueKind.Number &&
                amount.TryGetInt64(out var minor) && minor >= 0 &&
                ReadString(available, "currency") is { Length: 3 } currency)
            {
                var confirmed = minor > 0 || Snapshot.RechargeConfirmed || Snapshot.Payment == PhonePanelPaymentState.Paid;
                var notice = !confirmed && _rechargeConfirmationRequested
                    ? "暂未检测到余额，请确认平台充值已完成后稍后刷新。"
                    : null;
                Set(Snapshot with
                {
                    Activity = PhonePanelActivityState.None,
                    AvailableMinor = minor,
                    Currency = currency,
                    RechargeConfirmed = confirmed,
                    Notice = notice
                });
            }
            else
            {
                Set(Snapshot with { AvailableMinor = null, Currency = null, Notice = "余额暂未确认，请刷新重试。" });
            }
        }
        else if (route == "cards/redeem" && method == "POST")
        {
            _lastPaymentResponse = sequence;
            Set(Snapshot with
            {
                Activity = PhonePanelActivityState.None,
                PaymentId = null,
                Payment = PhonePanelPaymentState.Paid,
                RechargeConfirmed = true,
                Notice = null
            });
        }
        else if (route == "recharge-requests" && method == "GET" && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var payment in data.EnumerateArray())
            {
                if (Snapshot.PaymentId is not null && ReadString(payment, "id") == Snapshot.PaymentId)
                {
                    ApplyPayment(payment, select: false, sequence);
                }
            }
        }
        else if (route == "recharge-requests" && method == "POST")
        {
            ApplyPayment(data, select: true, sequence);
        }
        else if (route.StartsWith("recharge-requests/", StringComparison.Ordinal))
        {
            var id = ReadString(data, "id");
            var canSelect = method == "GET" && ReadString(data, "status") == "pending" &&
                id is not null && !_trackedPayments.Contains(id);
            if (route == "recharge-requests/" + Uri.EscapeDataString(id ?? "") ||
                route == "recharge-requests/" + Uri.EscapeDataString(id ?? "") + "/cancel")
            {
                ApplyPayment(data, canSelect, sequence);
            }
        }
    }

    private void ApplyPayment(JsonElement data, bool select, long sequence)
    {
        var id = ReadString(data, "id");
        if (data.ValueKind != JsonValueKind.Object || sequence < _lastPaymentResponse || string.IsNullOrWhiteSpace(id) ||
            (data.TryGetProperty("mock", out var mock) && mock.ValueKind == JsonValueKind.True) ||
            (!select && Snapshot.PaymentId != id))
        {
            return;
        }

        var state = ReadString(data, "status") switch
        {
            "pending" => PhonePanelPaymentState.Pending,
            "paid" => PhonePanelPaymentState.Paid,
            "failed" => PhonePanelPaymentState.Failed,
            "expired" => PhonePanelPaymentState.Expired,
            "cancelled" => PhonePanelPaymentState.Cancelled,
            "refunded" => PhonePanelPaymentState.Refunded,
            _ => PhonePanelPaymentState.Unknown
        };
        if (Snapshot.PaymentId == id && state == PhonePanelPaymentState.Pending &&
            Snapshot.Payment is not (PhonePanelPaymentState.None or PhonePanelPaymentState.Pending or PhonePanelPaymentState.Unknown))
        {
            return;
        }

        _lastPaymentResponse = sequence;
        _trackedPayments.Add(id);
        Set(Snapshot with
        {
            Activity = PhonePanelActivityState.None,
            PaymentId = id,
            Payment = state,
            RechargeConfirmed = state == PhonePanelPaymentState.Paid || Snapshot.RechargeConfirmed,
            Notice = null
        });
    }

    private void ClearAccount(long sequence)
    {
        _accountBoundary = sequence;
        _accountId = null;
        _registrationObserved = false;
        _lastPaymentResponse = 0;
        _rechargeConfirmationRequested = false;
        _lastResponse.Clear();
        _trackedPayments.Clear();
        Set(new PhonePanelSnapshot());
    }

    private void Set(PhonePanelSnapshot snapshot)
    {
        if (snapshot.NumberState == PhonePanelNumberState.None)
        {
            _trackingWorkbenchOrder = false;
            _emptyWorkbenchSince = null;
        }
        if (Snapshot != snapshot)
        {
            Snapshot = snapshot;
            SnapshotChanged?.Invoke(snapshot);
        }
    }

    private static string? ReadString(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}

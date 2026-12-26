namespace ChatGPTGuideAssistant.GuideCore;

public sealed class PhonePanelPractice
{
    public const string PlatformEmailCode = "864209";
    public static readonly TimeSpan SmsDeliveryDelay = TimeSpan.FromSeconds(10);
    private long _sequence;

    public PhonePanelPractice() =>
        Session.Navigate(new Uri(PhonePanelSession.RegistrationUrl), ++_sequence);

    public PhonePanelSession Session { get; } = new();
    public bool IsMarketOpen { get; private set; }
    public string? Number { get; private set; }
    public string? SmsCode => Session.Snapshot.NumberState == PhonePanelNumberState.CodeReceived
        ? (135790 + Session.Snapshot.NumberAttempt % 100).ToString("D6", System.Globalization.CultureInfo.InvariantCulture)
        : null;

    public void Register()
    {
        if (Session.Snapshot.Account == PhonePanelAccountState.Registration)
        {
            Observe("auth/register", "POST", """{"verification_required":true}""", 202);
        }
    }

    public bool VerifyEmail(string input)
    {
        if (Session.Snapshot.Account != PhonePanelAccountState.EmailVerification ||
            input.Trim() != PlatformEmailCode)
        {
            return false;
        }

        Observe("auth/email-verifications/confirm", "POST", "{}");
        SignIn();
        return true;
    }

    public void SignIn()
    {
        if (Session.Snapshot.Account == PhonePanelAccountState.Authenticated)
        {
            return;
        }

        Observe("me", "GET", """{"id":"practice-platform-account"}""");
        Observe("balance", "GET", """{"available":{"amount_minor":0,"currency":"USD"}}""");
    }

    public void CreateRecharge()
    {
        var snapshot = Session.Snapshot;
        if (snapshot.Account == PhonePanelAccountState.Authenticated &&
            snapshot.Payment == PhonePanelPaymentState.None && !snapshot.RechargeConfirmed)
        {
            Observe("recharge-requests", "POST", """{"id":"practice-order","status":"pending"}""");
        }
    }

    public void CompleteRecharge()
    {
        if (Session.Snapshot.Payment == PhonePanelPaymentState.Pending)
        {
            Observe("recharge-requests/practice-order", "GET", """{"id":"practice-order","status":"paid"}""");
            Observe("balance", "GET", """{"available":{"amount_minor":500,"currency":"USD"}}""");
        }
    }

    public void OpenMarket()
    {
        if (!Session.Snapshot.RechargeConfirmed)
        {
            return;
        }

        IsMarketOpen = true;
        if (Session.Snapshot.NumberState == PhonePanelNumberState.CodeTimedOut)
        {
            Number = null;
            Session.RetryNumberWithAnotherRegion();
        }
    }

    public void IssueNumber(bool unitedKingdom)
    {
        if (!IsMarketOpen || Session.Snapshot.NumberState != PhonePanelNumberState.None)
        {
            return;
        }

        var attempt = Session.Snapshot.NumberAttempt % 10;
        Number = unitedKingdom ? $"+44 7700 90012{attempt}" : $"+1 202 555 014{attempt}";
        Session.ObserveNumberReady(true);
    }

    public bool SendSms(string input, DateTimeOffset? nowUtc = null) =>
        Number is { } number &&
        string.Concat(input.Where(char.IsAsciiDigit)) == string.Concat(number.Where(char.IsAsciiDigit)) &&
        Session.MarkCodeSent(nowUtc);

    public void Refresh(DateTimeOffset nowUtc)
    {
        if (!Session.MarkCodeWaitExpired(nowUtc) &&
            Session.Snapshot.CodeWaitStartedUtc is { } sentAt && nowUtc - sentAt >= SmsDeliveryDelay)
        {
            Session.MarkCodeReceived();
        }
    }

    public void SimulateTimeout()
    {
        if (Session.Snapshot.CodeWaitStartedUtc is { } sentAt)
        {
            Session.MarkCodeWaitExpired(sentAt + PhonePanelSession.CodeWaitDuration);
        }
    }

    // Feed the real parser the same response shapes it expects, without issuing network requests.
    private void Observe(string route, string method, string data, int status = 200) =>
        Session.Observe(new Uri("https://smspanel.dev/api/v1/" + route), method, status,
            "{\"data\":" + data + "}", ++_sequence);
}

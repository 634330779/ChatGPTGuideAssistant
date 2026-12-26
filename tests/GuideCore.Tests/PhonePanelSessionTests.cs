using ChatGPTGuideAssistant.GuideCore;
using Xunit;

namespace ChatGPTGuideAssistant.Tests;

public sealed class PhonePanelSessionTests
{
    [Theory]
    [InlineData("https://mapi.alipay.com/", true)]
    [InlineData("https://pay.weixin.qq.com/", true)]
    [InlineData("https://pay.tenpay.com/", true)]
    [InlineData("http://mapi.alipay.com/", false)]
    [InlineData("https://pay.weixin.qq.com:8443/", false)]
    [InlineData("https://pay.weixin.qq.com@other.example/", false)]
    [InlineData("https://alipay.com.other.example/", false)]
    [InlineData("https://notalipay.com/", false)]
    public void OnlyOfficialPaymentOriginsCanLoadInsideTheAssistant(string url, bool expected) =>
        Assert.Equal(expected, PhonePanelSession.IsPaymentProvider(new Uri(url)));

    [Fact]
    public void RegistrationRequiresVerificationAndAnAuthenticatedAccount()
    {
        var session = new PhonePanelSession();
        session.Navigate(new Uri(PhonePanelSession.RegistrationUrl), 1);
        Observe(session, "auth/register", "POST", """{"verification_required":true}""", 2, 202);
        Assert.Equal(PhonePanelAccountState.EmailVerification, session.Snapshot.Account);
        Assert.False(session.Snapshot.RegistrationCompleted);

        Observe(session, "auth/email-verifications/confirm", "POST", "{}", 3);
        Assert.False(session.Snapshot.RegistrationCompleted);
        Observe(session, "me", "GET", """{"id":"account-1"}""", 4);
        Assert.True(session.Snapshot.RegistrationCompleted);
        Assert.Equal(PhonePanelAccountState.Authenticated, session.Snapshot.Account);
    }

    [Fact]
    public void AFailedVerificationDoesNotCompleteRegistration()
    {
        var session = new PhonePanelSession();
        Observe(session, "auth/register", "POST", "{}", 1, 202);
        Observe(session, "auth/email-verifications/confirm", "POST", "{}", 2, 400);
        Assert.Equal(PhonePanelAccountState.EmailVerification, session.Snapshot.Account);
        Assert.False(session.Snapshot.RegistrationCompleted);
    }

    [Fact]
    public void RegistrationAndVerificationShowActivityOnlyWhileRequestsAreRunning()
    {
        var session = new PhonePanelSession();
        session.Navigate(new Uri(PhonePanelSession.RegistrationUrl), 1);
        Assert.Equal(PhonePanelActivityState.None, session.Snapshot.Activity);

        session.RequestStarted(Api("auth/register"), "POST", 2);
        Assert.Equal(PhonePanelActivityState.Registering, session.Snapshot.Activity);
        Observe(session, "auth/register", "POST", """{"verification_required":true}""", 3, 202);
        Assert.Equal(PhonePanelAccountState.EmailVerification, session.Snapshot.Account);
        Assert.Equal(PhonePanelActivityState.None, session.Snapshot.Activity);

        session.RequestStarted(Api("auth/email-verifications/confirm"), "POST", 4);
        Assert.Equal(PhonePanelActivityState.VerifyingEmail, session.Snapshot.Activity);
        Observe(session, "auth/email-verifications/confirm", "POST", "{}", 5);
        Assert.Equal(PhonePanelActivityState.ConfirmingAccount, session.Snapshot.Activity);
        Observe(session, "me", "GET", """{"id":"account-1"}""", 6);
        Assert.Equal(PhonePanelActivityState.None, session.Snapshot.Activity);
    }

    [Fact]
    public void FailedAuthenticationRequestStopsItsActivityIndicator()
    {
        var session = new PhonePanelSession();
        session.RequestStarted(Api("auth/login"), "POST", 1);
        Assert.Equal(PhonePanelActivityState.SigningIn, session.Snapshot.Activity);

        Observe(session, "auth/login", "POST", "{}", 2, 401);
        Assert.Equal(PhonePanelActivityState.None, session.Snapshot.Activity);
        Assert.NotNull(session.Snapshot.Notice);
    }

    [Fact]
    public void ExistingAccountAndBalanceDoNotImplyANewRegistrationOrPayment()
    {
        var session = SignedIn();
        Observe(session, "balance", "GET", """{"available":{"amount_minor":12860,"currency":"USD"}}""", 2);
        Assert.False(session.Snapshot.RegistrationCompleted);
        Assert.Equal(12860, session.Snapshot.AvailableMinor);
        Assert.Equal("USD", session.Snapshot.Currency);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
    }

    [Fact]
    public void OnlyTheSelectedPaymentCanBecomePaidAndRefunded()
    {
        var session = SignedIn();
        Observe(session, "recharge-requests", "GET", """[{"id":"old","status":"paid"}]""", 2);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
        Observe(session, "recharge-requests/old", "GET", """{"id":"old","status":"paid"}""", 3);
        Assert.Null(session.Snapshot.PaymentId);

        Observe(session, "recharge-requests", "POST", """{"id":"current","status":"pending"}""", 4);
        Observe(session, "recharge-requests", "GET", """[{"id":"old","status":"paid"},{"id":"current","status":"pending"}]""", 5);
        Assert.Equal(PhonePanelPaymentState.Pending, session.Snapshot.Payment);
        Observe(session, "recharge-requests/current", "GET", """{"id":"current","status":"paid"}""", 6);
        Assert.Equal(PhonePanelPaymentState.Paid, session.Snapshot.Payment);
        Observe(session, "recharge-requests", "GET", """[{"id":"current","status":"refunded"}]""", 7);
        Assert.Equal(PhonePanelPaymentState.Refunded, session.Snapshot.Payment);
    }

    [Theory]
    [InlineData("failed", PhonePanelPaymentState.Failed)]
    [InlineData("expired", PhonePanelPaymentState.Expired)]
    [InlineData("cancelled", PhonePanelPaymentState.Cancelled)]
    [InlineData("refunded", PhonePanelPaymentState.Refunded)]
    [InlineData("new-status", PhonePanelPaymentState.Unknown)]
    public void ExistingPendingOrdersCanBeContinued(string status, PhonePanelPaymentState expected)
    {
        var session = SignedIn();
        Observe(session, "recharge-requests/continue", "GET", """{"id":"continue","status":"pending"}""", 2);
        Observe(session, "recharge-requests/continue", "GET", $$"""{"id":"continue","status":"{{status}}"}""", 3);
        Assert.Equal(expected, session.Snapshot.Payment);
    }

    [Fact]
    public void MismatchedAndMockPaymentsAreIgnored()
    {
        var session = SignedIn();
        Observe(session, "recharge-requests", "POST", """{"id":"fake","status":"paid","mock":true}""", 2);
        Observe(session, "recharge-requests/somebody-else", "GET", """{"id":"fake","status":"pending"}""", 3);
        Assert.Null(session.Snapshot.PaymentId);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
    }

    [Fact]
    public void CardRedemptionUsesItsOwnSuccessfulResponse()
    {
        var session = SignedIn();
        Observe(session, "cards/redeem", "POST", "{}", 2, 400);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
        Observe(session, "cards/redeem", "POST", "{}", 3);
        Assert.Equal(PhonePanelPaymentState.Paid, session.Snapshot.Payment);
    }

    [Fact]
    public void StartingANewRechargeClearsThePreviouslyDisplayedPaymentResult()
    {
        var session = SignedIn();
        Observe(session, "recharge-requests", "POST", """{"id":"previous","status":"paid"}""", 2);
        session.RequestStarted(Api("recharge-requests"), "POST", 3);
        Assert.Null(session.Snapshot.PaymentId);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
        Assert.Equal(PhonePanelActivityState.CreatingRecharge, session.Snapshot.Activity);

        Observe(session, "recharge-requests", "POST", "not json", 4, 400);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
        Assert.Equal(PhonePanelActivityState.None, session.Snapshot.Activity);
        Assert.NotNull(session.Snapshot.Notice);
    }

    [Fact]
    public void WorkspaceLinksAreRestrictedToOfficialNonDemoConsole()
    {
        Assert.Equal("#sms", new Uri(PhonePanelSession.SmsUrl).Fragment);
        Assert.Equal("#workbench", new Uri(PhonePanelSession.WorkbenchUrl).Fragment);
        Assert.True(PhonePanelSession.IsWorkspace(new Uri(PhonePanelSession.SmsUrl)));
        Assert.True(PhonePanelSession.IsWorkspace(new Uri(PhonePanelSession.WorkbenchUrl)));
        Assert.True(PhonePanelSession.IsWorkspace(new Uri("https://smspanel.dev/app.html?lang=zh-CN#workbench")));
        Assert.False(PhonePanelSession.IsWorkspace(new Uri("https://smspanel.dev/app?demo=1#workbench")));
        Assert.False(PhonePanelSession.IsWorkspace(new Uri("https://smspanel.dev/login#workbench")));
        Assert.False(PhonePanelSession.IsWorkspace(new Uri("http://smspanel.dev/app#workbench")));
        Assert.False(PhonePanelSession.IsWorkspace(new Uri("https://example.org/app#workbench")));
    }

    [Fact]
    public void EmptyWorkbenchMustBeStableAndUninterrupted()
    {
        var session = SignedIn();
        var now = DateTimeOffset.UtcNow;
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now);
        Assert.Equal(PhonePanelNumberState.NumberReady, session.Snapshot.NumberState);
        session.ObserveWorkbench(WorkbenchObservation.Empty, now);
        session.ObserveWorkbench(WorkbenchObservation.Empty, now.AddSeconds(1));
        session.ObserveWorkbench(WorkbenchObservation.Unknown, now.AddSeconds(2));
        session.ObserveWorkbench(WorkbenchObservation.Empty, now.AddSeconds(5));
        session.Navigate(new Uri("https://smspanel.dev/app#orders"), 2);
        session.Navigate(new Uri(PhonePanelSession.WorkbenchUrl), 3);
        session.ObserveWorkbench(WorkbenchObservation.Empty, now.AddSeconds(10));
        Assert.Equal(PhonePanelNumberState.NumberReady, session.Snapshot.NumberState);
        session.ObserveWorkbench(WorkbenchObservation.Empty, now.AddSeconds(15));
        Assert.Equal(PhonePanelNumberState.None, session.Snapshot.NumberState);
        Assert.Equal(1, session.Snapshot.NumberAttempt);
        session.ObserveWorkbench(WorkbenchObservation.Empty, now.AddSeconds(20));
        Assert.Equal(1, session.Snapshot.NumberAttempt);
    }

    [Fact]
    public void CancelledOrExpiredOrderStopsCountdownAndKeepsBalance()
    {
        var session = SignedIn();
        var now = DateTimeOffset.UtcNow;
        Observe(session, "balance", "GET", """{"available":{"amount_minor":300,"currency":"USD"}}""", 2);
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now);
        Assert.True(session.MarkCodeSent(now));
        session.ObserveWorkbench(WorkbenchObservation.Unknown, now.AddSeconds(1));
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now.AddSeconds(2));
        Assert.Equal(now, session.Snapshot.CodeWaitStartedUtc);
        session.ObserveWorkbench(WorkbenchObservation.Ended, now.AddSeconds(3));
        Assert.Equal(PhonePanelNumberState.None, session.Snapshot.NumberState);
        Assert.Null(session.Snapshot.CodeWaitStartedUtc);
        Assert.Null(session.Snapshot.VerificationChannel);
        Assert.False(session.MarkCodeWaitExpired(now.AddMinutes(3)));
        Assert.True(session.Snapshot.RechargeConfirmed);
        Assert.Equal(300, session.Snapshot.AvailableMinor);
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now.AddSeconds(5));
        Assert.Equal(PhonePanelNumberState.NumberReady, session.Snapshot.NumberState);
    }

    [Fact]
    public void ManualConfirmationAndReceivedCodeSurviveUnrelatedWorkbenchChanges()
    {
        var now = DateTimeOffset.UtcNow;
        var manual = SignedIn();
        Assert.True(manual.ObserveNumberReady(true));
        manual.ObserveWorkbench(WorkbenchObservation.Assigned, now);
        manual.ObserveWorkbench(WorkbenchObservation.Ended, now);
        manual.ObserveWorkbench(WorkbenchObservation.Empty, now);
        manual.ObserveWorkbench(WorkbenchObservation.Empty, now.AddSeconds(5));
        Assert.Equal(PhonePanelNumberState.NumberReady, manual.Snapshot.NumberState);

        var completed = SignedIn();
        completed.ObserveWorkbench(WorkbenchObservation.Assigned, now);
        Assert.True(completed.MarkCodeSent(now));
        Assert.True(completed.MarkCodeReceived());
        completed.ObserveWorkbench(WorkbenchObservation.Ended, now.AddSeconds(10));
        Assert.Equal(PhonePanelNumberState.CodeReceived, completed.Snapshot.NumberState);
    }

    [Fact]
    public void WorkbenchCannotSignInOrResumeAfterTimeout()
    {
        var now = DateTimeOffset.UtcNow;
        var session = new PhonePanelSession();
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now);
        Assert.Equal(PhonePanelNumberState.None, session.Snapshot.NumberState);
        session = SignedIn();
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now);
        Assert.True(session.MarkCodeSent(now));
        Assert.True(session.MarkCodeWaitExpired(now.AddMinutes(2)));
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now.AddMinutes(3));
        session.ObserveWorkbench(WorkbenchObservation.Ended, now.AddMinutes(4));
        Assert.Equal(PhonePanelNumberState.CodeTimedOut, session.Snapshot.NumberState);
        session.Navigate(new Uri("https://smspanel.dev/app?demo=1#workbench"), 2);
        session.ObserveWorkbench(WorkbenchObservation.Assigned, now.AddMinutes(5));
        Assert.Equal(PhonePanelNumberState.None, session.Snapshot.NumberState);
    }

    [Fact]
    public void DetectedNumberStartsTheChatGptInputGuidance()
    {
        var session = SignedIn();

        Assert.True(session.ObserveNumberReady(true));
        Assert.Equal(PhonePanelNumberState.NumberReady, session.Snapshot.NumberState);
        Assert.True(session.MarkCodeSent(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(PhonePanelNumberState.WaitingForCode, session.Snapshot.NumberState);
    }

    [Fact]
    public void ThirdCodeTimeoutExplainsWhenToChangeNode()
    {
        var session = SignedIn();
        var sentAt = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            session.ObserveNumberReady(true);
            session.MarkCodeSent(sentAt);
            Assert.True(session.MarkCodeWaitExpired(sentAt.Add(PhonePanelSession.CodeWaitDuration)));
            if (attempt < 2)
            {
                session.RetryNumberWithAnotherRegion();
            }
        }

        Assert.Equal(3, session.Snapshot.CodeTimeoutCount);
        Assert.Contains("连续三次", session.Snapshot.Notice);
        Assert.Contains("更换节点", session.Snapshot.Notice);
    }

    [Fact]
    public void ManualSendConfirmationStartsOneTwoMinuteCountdown()
    {
        var session = SignedIn();

        Assert.True(session.ConfirmCodeSent());
        var sentAt = Assert.IsType<DateTimeOffset>(session.Snapshot.CodeWaitStartedUtc);
        Assert.Equal(TimeSpan.FromMinutes(2), session.GetCodeWaitRemaining(sentAt));
        Assert.Equal(TimeSpan.FromSeconds(1), session.GetCodeWaitRemaining(sentAt.AddSeconds(119)));
        Assert.False(session.ConfirmCodeSent());
        Assert.False(session.MarkCodeSent(sentAt.AddSeconds(1)));
        Assert.Equal(sentAt, session.Snapshot.CodeWaitStartedUtc);

        Assert.True(session.MarkCodeReceived());
        Assert.Equal(TimeSpan.Zero, session.GetCodeWaitRemaining(sentAt.AddSeconds(30)));
        Assert.False(session.MarkCodeWaitExpired(sentAt.AddMinutes(2)));
    }

    [Fact]
    public void TwoMinuteWaitExpiresAndCanStartAnotherRegionAttempt()
    {
        var session = SignedIn();
        var sentAt = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        session.ObserveNumberReady(true);
        session.MarkCodeSent(sentAt);

        Assert.False(session.MarkCodeWaitExpired(sentAt.AddSeconds(119)));
        Assert.True(session.MarkCodeWaitExpired(sentAt.Add(PhonePanelSession.CodeWaitDuration)));
        Assert.Equal(PhonePanelNumberState.CodeTimedOut, session.Snapshot.NumberState);
        Assert.Contains("请到服务市场重新取号", session.Snapshot.Notice);
        Assert.False(session.ObserveNumberReady(true));
        Assert.False(session.ConfirmCodeSent());

        Assert.True(session.RetryNumberWithAnotherRegion());
        Assert.Equal(PhonePanelNumberState.None, session.Snapshot.NumberState);
        Assert.Equal(1, session.Snapshot.NumberAttempt);
    }

    [Fact]
    public void NumberDetectionDoesNotReadAdvanceAfterCodeIsSent()
    {
        var session = SignedIn();
        session.ObserveNumberReady(true);
        session.MarkCodeSent(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero));

        Assert.False(session.ObserveNumberReady(true));
        Assert.Equal(PhonePanelNumberState.WaitingForCode, session.Snapshot.NumberState);
    }

    [Fact]
    public void UsedNumberAndSendErrorShowTheExpectedRecoveryGuidance()
    {
        var session = SignedIn();
        session.ObserveNumberReady(true);

        Assert.True(session.MarkSendFailed());
        Assert.Equal(PhonePanelNumberState.SendFailed, session.Snapshot.NumberState);
        Assert.Contains("WhatsApp", session.Snapshot.Notice);

        Assert.True(session.MarkCodeSent(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(PhonePanelNumberState.WaitingForCode, session.Snapshot.NumberState);
    }

    [Fact]
    public void UsedNumberCanBeReplacedWithAnotherNumber()
    {
        var session = SignedIn();
        session.ObserveNumberReady(true);

        Assert.True(session.MarkNumberUsed());
        Assert.Equal(PhonePanelNumberState.NumberUsed, session.Snapshot.NumberState);
        Assert.Contains("换一个号码", session.Snapshot.Notice);
        Assert.True(session.RetryNumberWithAnotherRegion());
        Assert.Equal(PhonePanelNumberState.None, session.Snapshot.NumberState);
    }

    [Fact]
    public void CodeTimeoutAttemptsUseTheConfiguredEscalationGuidance()
    {
        var session = SignedIn();
        var sentAt = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        session.ObserveNumberReady(true);
        session.MarkCodeSent(sentAt);
        session.MarkCodeWaitExpired(sentAt.Add(PhonePanelSession.CodeWaitDuration));
        session.RetryNumberWithAnotherRegion();
        Assert.Equal(1, session.Snapshot.CodeTimeoutCount);
        Assert.Contains("美国、印度、英国", session.Snapshot.Notice);

        session.ObserveNumberReady(true);
        session.MarkCodeSent(sentAt);
        session.MarkCodeWaitExpired(sentAt.Add(PhonePanelSession.CodeWaitDuration));
        Assert.True(session.RetryNumberWithAnotherRegion());
        Assert.Equal(2, session.Snapshot.CodeTimeoutCount);
        Assert.Contains("连续两次", session.Snapshot.Notice);
    }

    [Fact]
    public void RechargeConfirmationWaitsForBalanceAndThenEntersServiceMarket()
    {
        var session = SignedIn();

        Assert.True(session.ConfirmRecharge());
        Assert.Equal(PhonePanelActivityState.ConfirmingRecharge, session.Snapshot.Activity);
        Observe(session, "me", "GET", """{"id":"account-1"}""", 2);
        Observe(session, "balance", "GET", """{"available":{"amount_minor":0,"currency":"USD"}}""", 3);
        Assert.False(session.Snapshot.RechargeConfirmed);
        Assert.Contains("暂未检测到余额", session.Snapshot.Notice);

        Observe(session, "balance", "GET", """{"available":{"amount_minor":1000,"currency":"USD"}}""", 4);
        Assert.True(session.Snapshot.RechargeConfirmed);
        Assert.Equal(PhonePanelActivityState.None, session.Snapshot.Activity);
        Assert.Null(session.Snapshot.Notice);
    }

    [Fact]
    public void PositiveBalanceAutomaticallyConfirmsRecharge()
    {
        var session = SignedIn();

        Observe(session, "balance", "GET", """{"available":{"amount_minor":1000,"currency":"USD"}}""", 2);

        Assert.True(session.Snapshot.RechargeConfirmed);
    }

    [Fact]
    public void WhatsAppFailureRequiresAReplacementNumber()
    {
        var session = SignedIn();
        session.ObserveNumberReady(true);

        Assert.True(session.MarkSendFailed());
        Assert.True(session.SelectVerificationChannel(PhoneVerificationChannel.WhatsApp));
        Assert.Equal(PhonePanelNumberState.NumberReady, session.Snapshot.NumberState);
        Assert.Equal(PhoneVerificationChannel.WhatsApp, session.Snapshot.VerificationChannel);

        Assert.True(session.MarkSendFailed(PhoneVerificationChannel.WhatsApp));
        Assert.Contains("换一个号码", session.Snapshot.Notice);
        Assert.True(session.RetryNumberWithAnotherRegion());
        Assert.Equal(PhonePanelNumberState.None, session.Snapshot.NumberState);
    }

    [Theory]
    [InlineData(PhoneVerificationError.PhoneSuspended, "官网暂时拒绝")]
    [InlineData(PhoneVerificationError.InvalidAuthStep, "验证步骤已失效")]
    [InlineData(PhoneVerificationError.InvalidCode, "验证码未通过")]
    public void VerificationErrorsExposeSpecificRecoveryGuidance(PhoneVerificationError error, string expected)
    {
        var session = SignedIn();

        Assert.True(session.MarkVerificationError(error));
        Assert.Contains(expected, session.Snapshot.Notice);
    }

    [Theory]
    [InlineData("auth/logout", "POST", 200)]
    [InlineData("balance", "GET", 401)]
    public void LogoutAndExpirationClearAccountData(string route, string method, int status)
    {
        var session = SignedIn();
        Observe(session, "balance", "GET", """{"available":{"amount_minor":1000,"currency":"USD"}}""", 2);
        Observe(session, "recharge-requests", "POST", """{"id":"one","status":"paid"}""", 3);
        Observe(session, route, method, "{}", 4, status);
        Assert.Null(session.Snapshot.AvailableMinor);
        Assert.Null(session.Snapshot.PaymentId);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
        Assert.NotEqual(PhonePanelAccountState.Authenticated, session.Snapshot.Account);
    }

    [Fact]
    public void SwitchingAccountsClearsPreviousBalanceAndPayment()
    {
        var session = SignedIn();
        Observe(session, "balance", "GET", """{"available":{"amount_minor":1000,"currency":"USD"}}""", 2);
        Observe(session, "recharge-requests", "POST", """{"id":"one","status":"paid"}""", 3);
        Observe(session, "me", "GET", """{"id":"account-2"}""", 4);
        Assert.Equal(PhonePanelAccountState.Authenticated, session.Snapshot.Account);
        Assert.Null(session.Snapshot.AvailableMinor);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
    }

    [Fact]
    public void StaleResponsesAndPendingListsCannotReverseATerminalPayment()
    {
        var session = SignedIn();
        Observe(session, "recharge-requests", "POST", """{"id":"one","status":"pending"}""", 2);
        Observe(session, "recharge-requests/one", "GET", """{"id":"one","status":"paid"}""", 5);
        Observe(session, "recharge-requests", "GET", """[{"id":"one","status":"pending"}]""", 4);
        Observe(session, "recharge-requests", "GET", """[{"id":"one","status":"pending"}]""", 6);
        Assert.Equal(PhonePanelPaymentState.Paid, session.Snapshot.Payment);

        session.Navigate(new Uri("https://smspanel.dev/login"), 7);
        Observe(session, "me", "GET", """{"id":"account-1"}""", 6);
        Assert.NotEqual(PhonePanelAccountState.Authenticated, session.Snapshot.Account);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("123")]
    [InlineData("{\"available\":null}")]
    [InlineData("{\"available\":{\"amount_minor\":\"1.00\",\"currency\":\"USD\"}}")]
    [InlineData("{\"available\":{\"amount_minor\":-1,\"currency\":\"USD\"}}")]
    public void UnexpectedBalancesStayUnconfirmed(string data)
    {
        var session = SignedIn();
        Observe(session, "balance", "GET", data, 2);
        Assert.Null(session.Snapshot.AvailableMinor);
        Assert.NotNull(session.Snapshot.Notice);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"data\":null}")]
    public void MalformedResponsesDoNotCrashOrReportSuccess(string json)
    {
        var session = SignedIn();
        session.Observe(Api("recharge-requests"), "POST", 200, json, 2);
        Assert.Equal(PhonePanelPaymentState.None, session.Snapshot.Payment);
        Assert.NotNull(session.Snapshot.Notice);
    }

    [Theory]
    [InlineData("http://smspanel.dev/api/v1/me")]
    [InlineData("https://smspanel.dev.other.test/api/v1/me")]
    [InlineData("https://smspanel.dev:8443/api/v1/me")]
    [InlineData("https://other.test/api/v1/me")]
    public void ForeignResponsesAreIgnored(string uri)
    {
        var session = new PhonePanelSession();
        session.Observe(new Uri(uri), "GET", 200, """{"data":{"id":"fake"}}""", 1);
        Assert.Equal(PhonePanelAccountState.Unknown, session.Snapshot.Account);
    }

    [Fact]
    public void DemoNavigationClearsRealAccountState()
    {
        var session = SignedIn();
        var uri = new Uri("https://smspanel.dev/app?demo=1#services");
        Assert.True(PhonePanelSession.IsDemo(uri));
        session.Navigate(uri, 2);
        Assert.Equal(PhonePanelAccountState.Unknown, session.Snapshot.Account);
        Assert.NotNull(session.Snapshot.Notice);
    }

    [Fact]
    public void PaymentRedirectKeepsCurrentOrderAndAccountUntilReturn()
    {
        var session = SignedIn();
        Observe(session, "recharge-requests", "POST", """{"id":"current","status":"pending"}""", 2);
        session.Navigate(new Uri("https://payments.example/checkout"), 3);

        Assert.Equal(PhonePanelAccountState.Authenticated, session.Snapshot.Account);
        Assert.Equal("current", session.Snapshot.PaymentId);
        Assert.Equal(PhonePanelPaymentState.Pending, session.Snapshot.Payment);

        session.Navigate(new Uri("https://smspanel.dev/app#services"), 4);
        Observe(session, "recharge-requests/current", "GET", """{"id":"current","status":"paid"}""", 5);
        Assert.Equal(PhonePanelPaymentState.Paid, session.Snapshot.Payment);
    }

    [Fact]
    public void ExplicitLoginNavigationClearsPreviousAccountState()
    {
        var session = SignedIn();
        Observe(session, "balance", "GET", """{"available":{"amount_minor":1000,"currency":"USD"}}""", 2);
        session.Navigate(new Uri("https://smspanel.dev/login"), 3);
        Assert.Equal(PhonePanelAccountState.Unknown, session.Snapshot.Account);
        Assert.Null(session.Snapshot.AvailableMinor);
    }

    private static PhonePanelSession SignedIn()
    {
        var session = new PhonePanelSession();
        Observe(session, "me", "GET", """{"id":"account-1"}""", 1);
        return session;
    }

    private static void Observe(PhonePanelSession session, string route, string method, string data, long sequence, int status = 200) =>
        session.Observe(Api(route), method, status, "{\"data\":" + data + "}", sequence);

    private static Uri Api(string route) => new("https://smspanel.dev/api/v1/" + route);
}

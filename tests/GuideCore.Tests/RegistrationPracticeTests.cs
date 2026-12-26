using ChatGPTGuideAssistant.GuideCore;
using Xunit;

namespace ChatGPTGuideAssistant.Tests;

public class RegistrationPracticeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PracticeReachesConnectionSuccessThroughTheExistingWorkflow(bool skipPhone)
    {
        var practice = new RegistrationPracticeSession();
        var workflow = new WorkflowEngine(WorkflowDefinitionLoader.CreateDemoDefinition());
        Assert.True(workflow.ConfirmCurrentStep());
        Detect("open-registration");

        practice.Continue("", skipPhone: false);
        Detect("registration-page");
        practice.Continue("", skipPhone: false);
        Detect("email-verification", BrowserPageState.PasswordCreation);
        practice.Continue("", skipPhone: false);
        Detect("email-verification", BrowserPageState.Verification);

        practice.Continue("000000", skipPhone);
        Assert.NotNull(practice.Error);
        Detect("email-verification", BrowserPageState.Verification);

        practice.Continue(practice.Page.Code!, skipPhone);
        Assert.Null(practice.Error);
        if (!skipPhone)
        {
            Detect("phone-verification", BrowserPageState.PhoneVerification);
            practice.Continue("+1 202 555 0140", skipPhone: false);
            Assert.NotNull(practice.Error);
            Detect("phone-verification", BrowserPageState.PhoneVerification);
            var panel = practice.PhonePanel;
            panel.Register();
            Assert.Equal(PhonePanelAccountState.EmailVerification, panel.Session.Snapshot.Account);
            Assert.False(panel.VerifyEmail("000000"));
            Assert.True(panel.VerifyEmail(PhonePanelPractice.PlatformEmailCode));
            Assert.True(panel.Session.Snapshot.RegistrationCompleted);
            panel.OpenMarket();
            Assert.False(panel.IsMarketOpen);
            RechargeAndOpenMarket(panel);
            panel.IssueNumber(unitedKingdom: false);
            Assert.Equal(PhonePanelNumberState.NumberReady, panel.Session.Snapshot.NumberState);
            Assert.Null(panel.SmsCode);
            practice.Continue(panel.Number!, skipPhone: false);
            Detect("phone-verification", BrowserPageState.PhoneCodeSent);
            Assert.Equal(PhonePanelNumberState.WaitingForCode, panel.Session.Snapshot.NumberState);
            practice.Continue("135790", skipPhone: false);
            Assert.NotNull(practice.Error);
            Assert.True(practice.IsEnteringSmsCode);
            var sentAt = panel.Session.Snapshot.CodeWaitStartedUtc!.Value;
            panel.Refresh(sentAt.AddSeconds(1));
            Assert.Null(panel.SmsCode);
            panel.Refresh(sentAt + PhonePanelPractice.SmsDeliveryDelay);
            Assert.Equal(PhonePanelNumberState.CodeReceived, panel.Session.Snapshot.NumberState);
            practice.Continue("000000", skipPhone: false);
            Detect("phone-verification", BrowserPageState.PhoneCodeInvalid);
            practice.Continue(panel.SmsCode!, skipPhone: false);
        }

        Detect("name-age", BrowserPageState.NameAge);
        practice.Continue("", skipPhone: false);
        Detect("client-login", BrowserPageState.DesktopSignInComplete);
        practice.Continue("", skipPhone: false);
        Detect("connection-test");
        Assert.True(workflow.GetView().IsConnectionTestReady);
        Assert.False(workflow.GetView().IsCompleted);

        practice.Continue("", skipPhone: false);
        Detect("connection-test");
        Assert.True(workflow.GetView().IsCompleted);
        Assert.Equal(ConnectionTestStatus.Succeeded, workflow.GetView().ConnectionTest);

        practice.Reset();
        Assert.Null(practice.Error);
        Assert.Equal(ChatGptPageState.Registration, practice.Capture().ChatGptPage);
        Assert.Null(practice.Capture().TestConversation);
        Assert.Null(practice.PhonePanel.Number);
        Assert.Equal(PhonePanelAccountState.Registration, practice.PhonePanel.Session.Snapshot.Account);

        void Detect(string stepId, BrowserPageState? browserPage = null)
        {
            var snapshot = practice.Capture();
            if (browserPage.HasValue)
            {
                Assert.Equal(browserPage.Value, snapshot.BrowserPage);
            }
            for (var index = 0; index < WorkflowEngine.RequiredStableMatches; index++)
            {
                workflow.ApplyDetection(snapshot);
            }
            Assert.Equal(stepId, workflow.GetView().Step.Id);
        }
    }

    [Fact]
    public void TimeoutCanReturnToTheMarketAndTheNewNumberMustBeEntered()
    {
        var practice = new RegistrationPracticeSession();
        practice.Continue("", skipPhone: false);
        practice.Continue("", skipPhone: false);
        practice.Continue("", skipPhone: false);
        practice.Continue(practice.Page.Code!, skipPhone: false);
        var panel = practice.PhonePanel;
        panel.SignIn();
        RechargeAndOpenMarket(panel);
        panel.IssueNumber(unitedKingdom: false);
        var firstNumber = panel.Number!;
        practice.Continue(firstNumber, skipPhone: false);

        panel.SimulateTimeout();
        Assert.Equal(PhonePanelNumberState.CodeTimedOut, panel.Session.Snapshot.NumberState);
        Assert.Null(panel.SmsCode);
        panel.OpenMarket();
        Assert.True(practice.ReturnToPhoneAfterRetry());
        Assert.Null(panel.Number);
        panel.IssueNumber(unitedKingdom: true);
        Assert.StartsWith("+44", panel.Number);
        practice.Continue(firstNumber, skipPhone: false);
        Assert.True(practice.IsEnteringPhone);
        practice.Continue(panel.Number!, skipPhone: false);
        Assert.True(practice.IsEnteringSmsCode);
        Assert.Equal(PhonePanelNumberState.WaitingForCode, panel.Session.Snapshot.NumberState);
    }

    private static void RechargeAndOpenMarket(PhonePanelPractice panel)
    {
        Assert.Equal(0, panel.Session.Snapshot.AvailableMinor);
        panel.CreateRecharge();
        Assert.Equal(PhonePanelPaymentState.Pending, panel.Session.Snapshot.Payment);
        panel.CompleteRecharge();
        Assert.Equal(500, panel.Session.Snapshot.AvailableMinor);
        panel.OpenMarket();
        Assert.True(panel.IsMarketOpen);
    }
}

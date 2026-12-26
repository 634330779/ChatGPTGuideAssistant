using ChatGPTGuideAssistant.GuideCore;
using Xunit;

namespace ChatGPTGuideAssistant.Tests;

public sealed class WorkflowTests
{
    [Fact]
    public void GuideCompletesWithPhoneVerificationAndAReplyToTheConnectionTest()
    {
        var engine = NewEngine();
        Assert.False(engine.ApplyDetection(new()));
        Assert.True(engine.ConfirmCurrentStep());

        Assert.Equal("client-window", engine.GetView().Step.Id);
        Advance(engine, ClientRegistration(), "open-registration");
        var registrationPage = new DetectionSnapshot { BrowserPage = BrowserPageState.Registration, BrowserForeground = true };
        Advance(engine, registrationPage, "registration-page");
        Assert.False(engine.ApplyDetection(registrationPage));
        Assert.True(engine.GetView().IsConditionMet);
        Assert.False(engine.ApplyDetection(registrationPage));
        Assert.False(engine.GetView().IsCompleted);
        Assert.True(engine.ConfirmCurrentStep());
        Assert.Equal("email-verification", engine.GetView().Step.Id);
        Assert.False(engine.ApplyDetection(new DetectionSnapshot { BrowserPage = BrowserPageState.PasswordCreation, BrowserForeground = true }));
        Assert.False(engine.ApplyDetection(new DetectionSnapshot { BrowserPage = BrowserPageState.Verification, BrowserForeground = true }));
        Assert.False(engine.GetView().IsConditionMet);
        var phoneVerification = new DetectionSnapshot { BrowserPage = BrowserPageState.PhoneVerification, BrowserForeground = true };
        Advance(engine, phoneVerification, "phone-verification");
        Assert.False(engine.ApplyDetection(phoneVerification));
        Assert.False(engine.GetView().IsConditionMet);
        var nameAge = new DetectionSnapshot { BrowserPage = BrowserPageState.NameAge, BrowserForeground = true };
        Advance(engine, nameAge, "name-age");
        Assert.False(engine.ApplyDetection(nameAge));
        Assert.False(engine.GetView().IsCompleted);
        Assert.True(engine.GetView().Step.AllowManualConfirmation);
        Advance(engine, new()
        {
            BrowserForeground = true,
            BrowserPage = BrowserPageState.OpenClientConfirmation
        }, "client-login");
        var home = ClientHome("old-conversation");
        Advance(engine, home, "connection-test");
        Assert.False(engine.GetView().IsCompleted);
        Assert.False(engine.ConfirmCurrentStep());
        Assert.False(engine.ApplyDetection(home with
        {
            TestConversation = new("old-conversation", true, true, false, 0, false)
        }));
        Assert.True(engine.ApplyDetection(home with
        {
            TestConversation = new("new-conversation", true, true, false, 0, false)
        }));
        Assert.True(engine.GetView().IsCompleted);
        Assert.Equal(ConnectionTestStatus.Succeeded, engine.GetView().ConnectionTest);
    }

    [Fact]
    public void RegistrationCanContinueWhenNoPhoneOrProfilePageIsRequired()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "email-verification"
        });
        var handoff = new DetectionSnapshot
        {
            BrowserForeground = true, BrowserPage = BrowserPageState.DesktopSignInComplete
        };
        Advance(engine, handoff, "client-login");
    }

    [Fact]
    public void ExistingAccountSkipsRegistrationAndStillRequiresClientLoginAndATestReply()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "open-registration"
        });

        Assert.True(engine.ContinueWithExistingAccount());
        Assert.Equal("client-login", engine.GetView().Step.Id);
        Assert.False(engine.GetView().IsCompleted);
        Advance(engine, ClientHome(), "connection-test");
        Assert.False(engine.GetView().IsCompleted);
    }

    [Fact]
    public void BrowserDetectionReturnsToTheCurrentEarlierRegistrationStep()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "phone-verification"
        });
        var loginPage = new DetectionSnapshot
        {
            BrowserForeground = true,
            BrowserPage = BrowserPageState.Login
        };

        Assert.False(engine.ApplyDetection(loginPage));
        Assert.Equal("phone-verification", engine.GetView().Step.Id);
        Assert.True(engine.ApplyDetection(loginPage));
        Assert.Equal("registration-page", engine.GetView().Step.Id);
    }

    [Fact]
    public void RefreshingAfterNetworkErrorAdvancesImmediatelyWhenTheOfficialAuthPageAppears()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "open-registration"
        });

        engine.ResumeAutomaticAdvance();
        var authPage = new DetectionSnapshot
        {
            BrowserForeground = true,
            BrowserPage = BrowserPageState.Login,
            BrowserPageProbeCompleted = true
        };

        Assert.True(engine.ApplyDetection(authPage));
        Assert.Equal("registration-page", engine.GetView().Step.Id);
    }

    [Fact]
    public void MissingMatchOrDetectionErrorBreaksTheStreak()
    {
        var engine = NewEngine();
        engine.ConfirmCurrentStep();
        var client = ClientRegistration();
        Assert.False(engine.ApplyDetection(client));
        Assert.False(engine.ApplyDetection(new()));
        Assert.False(engine.ApplyDetection(client));

        engine.InvalidateDetection();

        Advance(engine, client, "open-registration");
    }

    [Fact]
    public void BrowserAndClientProcessAloneDoNotAdvanceToTheRegistrationPrompt()
    {
        var engine = NewEngine();
        engine.ConfirmCurrentStep();

        var installed = new DetectionSnapshot { ChatGptInstalled = true };
        var processWithoutWindow = installed with
        {
            ChatGptProcessRunning = true, EdgeRunning = true, BrowserForeground = true,
            BrowserPage = BrowserPageState.Registration
        };
        Assert.False(engine.ApplyDetection(installed));
        Assert.False(engine.ApplyDetection(processWithoutWindow));
        Assert.False(engine.ApplyDetection(processWithoutWindow));
        Assert.Equal("client-window", engine.GetView().Step.Id);
    }

    [Fact]
    public void BothPartsOfTheFirstStepAllowManualConfirmation()
    {
        var engine = NewEngine();
        Assert.True(engine.ConfirmCurrentStep());
        Assert.Equal("client-window", engine.GetView().Step.Id);
        Assert.True(engine.ConfirmCurrentStep());
        Assert.Equal("open-registration", engine.GetView().Step.Id);
        Assert.True(engine.ConfirmCurrentStep());
        Assert.Equal("registration-page", engine.GetView().Step.Id);
    }

    [Theory]
    [InlineData("client-window")]
    [InlineData("open-registration")]
    public void VisibleSignedInClientJumpsToConnectionTest(string stepId)
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = stepId
        });
        var homeInBackground = ClientHome() with { ChatGptForeground = false };

        Assert.False(engine.ApplyDetection(homeInBackground with { ChatGptWindowVisible = false }));
        Assert.False(engine.ApplyDetection(homeInBackground));
        Assert.True(engine.ApplyDetection(homeInBackground));
        Assert.Equal("connection-test", engine.GetView().Step.Id);
    }

    [Fact]
    public void ClientWindowHomeTakesPriorityDuringTheFirstDetection()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "client-window"
        });
        var home = ClientHome() with
        {
            ChatGptForeground = false,
            BrowserForeground = true,
            BrowserPage = BrowserPageState.Registration
        };

        Assert.False(engine.ApplyDetection(home));
        Assert.True(engine.ApplyDetection(home));
        Assert.Equal("connection-test", engine.GetView().Step.Id);
    }

    [Fact]
    public void HomePageDoesNotOverrideWelcomeOrForegroundRegistration()
    {
        var engine = NewEngine();
        var home = ClientHome();
        Assert.False(engine.ApplyDetection(home));
        Assert.False(engine.ApplyDetection(home));
        Assert.Equal("start", engine.GetView().Step.Id);
        Assert.True(engine.ConfirmCurrentStep());
        Advance(engine, home with { ChatGptPage = ChatGptPageState.Registration }, "open-registration");

        var browser = home with
        {
            ChatGptForeground = false, BrowserForeground = true, BrowserPage = BrowserPageState.Registration
        };
        Advance(engine, browser, "registration-page");
    }

    [Fact]
    public void BackPausesAutomaticAdvanceUntilResumed()
    {
        var engine = NewEngine();
        engine.ConfirmCurrentStep();
        var client = ClientRegistration();
        Advance(engine, client, "open-registration");
        Assert.True(engine.MovePrevious());

        Assert.False(engine.ApplyDetection(client));
        Assert.False(engine.ApplyDetection(client));
        Assert.True(engine.GetView().IsAutomaticAdvancePaused);

        engine.ResumeAutomaticAdvance();
        Advance(engine, client, "open-registration");
    }

    [Fact]
    public void ReturningFromCompletionReopensTheLastStep()
    {
        var engine = NewEngine();
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var restored = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "connection-test", IsCompleted = true
        });

        Assert.True(restored.MovePrevious());
        Assert.False(restored.GetView().IsCompleted);
        Assert.Equal("connection-test", restored.GetView().Step.Id);
        engine.Reset();
        Assert.Equal("start", engine.GetView().Step.Id);
    }

    [Fact]
    public void WaitingLongEnoughEnablesHintAndStepChangeResetsTimer()
    {
        var time = new TestClock();
        var engine = new WorkflowEngine(WorkflowDefinitionLoader.CreateDemoDefinition(), clock: time);
        engine.ConfirmCurrentStep();
        Assert.False(engine.GetView().IsPastTimeout);
        time.Now += TimeSpan.FromSeconds(15).Ticks;
        Assert.True(engine.GetView().IsPastTimeout);
        engine.ResumeAutomaticAdvance();
        Assert.False(engine.GetView().IsPastTimeout);
        time.Now += TimeSpan.FromSeconds(15).Ticks;
        Assert.True(engine.GetView().IsPastTimeout);
        Advance(engine, ClientRegistration(), "open-registration");
        Assert.False(engine.GetView().IsPastTimeout);
    }

    [Theory]
    [InlineData("browser-running")]
    [InlineData("browser-foreground")]
    [InlineData("client-running")]
    [InlineData("finish-demo")]
    public void EarlierEnvironmentStepsResumeWithTheClientWindowCheck(string savedStep)
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = savedStep,
        });

        Assert.Equal("client-window", engine.GetView().Step.Id);
        Advance(engine, ClientRegistration(), "open-registration");
    }

    [Fact]
    public void UnknownSavedStepStartsOver()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var progress = new WorkflowProgress
        {
            WorkflowId = definition.Id,
            StepId = "removed",
            IsCompleted = true
        };
        var engine = new WorkflowEngine(definition, progress);
        Assert.False(engine.GetView().IsCompleted);
        Assert.Equal("start", engine.GetView().Step.Id);
    }

    [Fact]
    public void PageSignalsMatchTheDetectedPageState()
    {
        var definition = new WorkflowDefinition
        {
            Id = "page-signals",
            Name = "Page signals",
            Steps = new[]
            {
                new WorkflowStepDefinition
                {
                    Id = "registration",
                    Title = "Registration",
                    Instruction = "",
                    RequiredSignal = DetectionSignal.BrowserRegistrationPage,
                    AutoAdvance = true
                }
            }
        };
        var engine = new WorkflowEngine(definition);
        var snapshot = new DetectionSnapshot { BrowserPage = BrowserPageState.Registration, BrowserForeground = true };

        Assert.False(engine.ApplyDetection(snapshot));
        Assert.True(engine.ApplyDetection(snapshot));
        Assert.True(engine.GetView().IsCompleted);
    }

    [Theory]
    [InlineData(BrowserPageState.PhoneVerification)]
    [InlineData(BrowserPageState.PhoneCodeSent)]
    [InlineData(BrowserPageState.PhoneNumberUsed)]
    [InlineData(BrowserPageState.PhoneSendError)]
    public void PhoneResultPagesRemainPhoneVerificationPages(BrowserPageState page)
    {
        var snapshot = new DetectionSnapshot { BrowserPage = page };

        Assert.True(snapshot.HasSignal(DetectionSignal.BrowserPhoneVerificationPage));
    }

    [Fact]
    public void NameAgePageSignalsPhoneVerificationCompletionAndShowsThePromptStep()
    {
        var snapshot = new DetectionSnapshot { BrowserPage = BrowserPageState.NameAge };

        Assert.True(snapshot.HasSignal(DetectionSignal.BrowserPhoneVerificationCompletePage));
        Assert.True(snapshot.HasSignal(DetectionSignal.BrowserNameAgePage));

        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var step = definition.Steps.Single(item => item.Id == "name-age");
        Assert.Contains("姓名可以自行填写", step.Instruction);
        Assert.Contains("20 岁以上", step.Instruction);
    }

    [Fact]
    public void OptionalPagesCanBeSkippedAndTheLegacyCompletedGuideRemainsComplete()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var legacyProgress = new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "client-login", IsCompleted = true
        };
        var legacy = new WorkflowEngine(definition, legacyProgress);
        Assert.True(legacy.GetView().IsCompleted);
        Assert.Equal(ConnectionTestStatus.Waiting, legacy.GetView().ConnectionTest);

        var engine = new WorkflowEngine(definition, legacyProgress with { StepId = "name-age", IsCompleted = false });
        var home = ClientHome();
        Assert.False(engine.ApplyDetection(home with { ChatGptForeground = false }));
        Advance(engine, home, "client-login");
        Advance(engine, home, "connection-test");
        Assert.False(engine.GetView().IsCompleted);
    }

    [Fact]
    public void ConnectionTestWaitsForThreeDistinctTerminalFailuresAndCanBeRetried()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition, new WorkflowProgress
        {
            WorkflowId = definition.Id, StepId = "connection-test"
        });
        var home = ClientHome("previous-run");
        engine.ApplyDetection(home);

        void Observe(string id, int attempt, bool reconnecting, bool error, bool replied = false)
        {
            engine.ApplyDetection(home with { TestConversation = new(id, true, replied, reconnecting, attempt, error) });
        }

        Observe("one", 5, true, false);
        Observe("one", 0, false, false);
        Assert.Equal(ConnectionTestStatus.Waiting, engine.GetView().ConnectionTest);
        Observe("one", 0, false, true);
        Observe("one", 0, false, true);
        Assert.Equal(1, engine.GetView().TestConversationCount);
        Observe("two", 5, false, true);
        Observe("three", 4, false, true);
        Assert.Equal(ConnectionTestStatus.Waiting, engine.GetView().ConnectionTest);
        Observe("three", 5, false, true);
        Assert.Equal(ConnectionTestStatus.Failed, engine.GetView().ConnectionTest);
        Assert.False(engine.GetView().IsCompleted);

        engine.ResumeAutomaticAdvance();
        engine.ApplyDetection(ClientHome("one", "two", "three"));
        Observe("three", 0, false, false, replied: true);
        Assert.Equal(ConnectionTestStatus.Waiting, engine.GetView().ConnectionTest);
        Observe("four", 0, false, false, replied: true);
        Assert.Equal(ConnectionTestStatus.Succeeded, engine.GetView().ConnectionTest);
        Assert.True(engine.GetView().IsCompleted);
    }

    [Theory]
    [InlineData("选择一个工作空间 个人账户 继续", BrowserPageState.WorkspaceSelection)]
    [InlineData("https://chatgpt.com 想要打开此应用程序。打开 取消", BrowserPageState.OpenClientConfirmation)]
    [InlineData("你已登录，可以关闭此标签页 打开 ChatGPT", BrowserPageState.DesktopSignInComplete)]
    public void ClassifiesBrowserHandoffScreens(string text, BrowserPageState expected) =>
        Assert.Equal(expected, RegistrationPageDetection.BrowserHandoff(text));

    [Theory]
    [InlineData("登录 ChatGPT\n继续登录\n使用其他方式登录\n注册", true)]
    [InlineData("登 录 ChatGPT\n继 续 登 录\n使 用 其 他 方 式 登 录", true)]
    [InlineData("登录ChatGPT\n继 续 登 录\n注 册", true)]
    [InlineData("Log in to ChatGPT\nContinue\nSign up", true)]
    [InlineData("Sign in to ChatGPT\nContinue to sign in\nCreate an account", true)]
    [InlineData("登录 ChatGPT\n继续登录", false)]
    [InlineData("新建聊天\n帮我解决注册和登录的问题", false)]
    [InlineData("登录 ChatGPT\n继续登录\n请先完成注册流程", false)]
    [InlineData("ChatGPT\n注册", false)]
    public void RecognizesTheNativeRegistrationScreenFromLoginControlsAndSignUpText(string text, bool expected) =>
        Assert.Equal(expected, RegistrationPageDetection.IsClientRegistrationScreen(text));

    [Fact]
    public void ClientRegistrationScreenAndBrowserAuthPageCompleteTheCombinedFirstStage()
    {
        var engine = NewEngine();
        Assert.True(engine.ConfirmCurrentStep());

        Advance(engine, ClientRegistration(), "open-registration");
        Advance(engine, new DetectionSnapshot
        {
            BrowserForeground = true,
            BrowserPage = BrowserPageState.Login,
            BrowserPageProbeCompleted = true
        }, "registration-page");
    }

    [Fact]
    public void BrowserPageSignalsRemainAvailableWhenTheBrowserIsBehindTheAssistant()
    {
        var snapshot = new DetectionSnapshot
        {
            BrowserForeground = false,
            BrowserPage = BrowserPageState.Registration,
            BrowserPageProbeCompleted = true
        };

        Assert.True(snapshot.HasSignal(DetectionSignal.BrowserAuthPage));
        Assert.True(snapshot.HasSignal(DetectionSignal.BrowserRegistrationPage));
    }

    [Theory]
    [InlineData("创建账户 电子邮件地址 通过手机号码继续", BrowserPageState.Registration)]
    [InlineData("Create your account Email address Continue with phone number", BrowserPageState.Registration)]
    [InlineData("https://auth.openai.com/log-in-or-create-account?auth_page=test", BrowserPageState.Login)]
    [InlineData("创建密码 使用一次性验证码注册", BrowserPageState.PasswordCreation)]
    [InlineData("Create a password Sign up with a one-time code", BrowserPageState.PasswordCreation)]
    [InlineData("检查你的收件箱 验证码已发送 使用密码继续", BrowserPageState.Verification)]
    [InlineData("Check your inbox We've sent a code to your email", BrowserPageState.Verification)]
    [InlineData("电话号码是必填项 短信 WhatsApp", BrowserPageState.PhoneVerification)]
    [InlineData("电话号码是必填项 验证码发送失败", BrowserPageState.PhoneSendError)]
    [InlineData("电话号码是必填项 验证码已发送", BrowserPageState.PhoneCodeSent)]
    [InlineData("此电话号码已被使用", BrowserPageState.PhoneNumberUsed)]
    [InlineData("电话号码是必填项 phone_suspended 验证过程中出错", BrowserPageState.PhoneVerificationBlocked)]
    [InlineData("电话号码是必填项 invalid_auth_step", BrowserPageState.PhoneVerificationStepExpired)]
    [InlineData("电话号码是必填项 验证码错误", BrowserPageState.PhoneCodeInvalid)]
    [InlineData("全名 出生日期 继续", BrowserPageState.NameAge)]
    [InlineData("Unable to load site Please try again later", BrowserPageState.NetworkError)]
    [InlineData("无法加载网站 ERR_CONNECTION_RESET", BrowserPageState.NetworkError)]
    [InlineData("auth.openai.com/log-in-or-create-account Unable to connect Service unavailable", BrowserPageState.NetworkError)]
    [InlineData("This site can’t be reached DNS_PROBE_FINISHED_NXDOMAIN", BrowserPageState.NetworkError)]
    public void ClassifiesRegistrationPages(string text, BrowserPageState expected) =>
        Assert.Equal(expected, RegistrationPageDetection.BrowserRegistration(text));

    [Fact]
    public void AGenericCodeScreenOnlyContinuesAPhoneVerificationAlreadyInProgress()
    {
        const string text = "ChatGPT 验证码已发送";
        Assert.Equal(BrowserPageState.OpenAi, RegistrationPageDetection.BrowserRegistration(text));
        Assert.Equal(BrowserPageState.PhoneCodeSent, RegistrationPageDetection.BrowserRegistration(text, previousPhoneVerification: true));
    }

    [Theory]
    [InlineData("https://auth.openai.com/create-account", true)]
    [InlineData("https://chatgpt.com/", true)]
    [InlineData("http://auth.openai.com/", false)]
    [InlineData("https://auth.openai.com.example.com/", false)]
    [InlineData("https://auth.openai.com@example.com/", false)]
    [InlineData("https://auth.openai.com:8443/", false)]
    public void RegistrationDetectionRequiresAnOfficialHttpsOrigin(string url, bool expected) =>
        Assert.Equal(expected, RegistrationPageDetection.IsChatGptSite(new Uri(url)));

    [Theory]
    [InlineData("欢迎使用 ChatGPT 桌面版 推荐个性化任务 继续", ChatGptPageState.Occupation)]
    [InlineData("欢迎使用 ChatGPT 桌面版 正在思考 跳过", ChatGptPageState.Personalization)]
    [InlineData("跳过设置？继续设置 前往 ChatGPT", ChatGptPageState.SkipSetupConfirmation)]
    [InlineData("完成 Windows 设置 完成设置", ChatGptPageState.WindowsSetup)]
    public void ClassifiesClientSetupScreens(string text, ChatGptPageState expected) =>
        Assert.Equal(expected, RegistrationPageDetection.ClientSetup(text));

    [Theory]
    [InlineData("正在重新连接 5 /5", false, 5, true, false)]
    [InlineData("Reconnecting 5/5 stream disconnected before completion", false, 5, false, true)]
    [InlineData("正在思考", true, 0, true, false)]
    [InlineData("重连五次后失败", false, 5, false, true)]
    public void ParsesReconnectProgressSeparatelyFromTerminalError(
        string text, bool generating, int attempt, bool reconnecting, bool error)
    {
        var result = RegistrationPageDetection.ObserveConversation("test", false, generating, text);
        Assert.Equal(attempt, result.ReconnectAttempt);
        Assert.Equal(reconnecting, result.IsReconnecting);
        Assert.Equal(error, result.HasConnectionError);
    }

    private static DetectionSnapshot ClientHome(params string[] ids) => new()
    {
        ChatGptWindowVisible = true,
        ChatGptForeground = true,
        ChatGptPage = ChatGptPageState.Home,
        ConversationListObserved = true,
        VisibleConversationIds = ids
    };

    private static DetectionSnapshot ClientRegistration() => new()
    {
        ChatGptWindowVisible = true,
        ChatGptForeground = true,
        ChatGptPage = ChatGptPageState.Registration
    };

    private static WorkflowEngine NewEngine() => new(WorkflowDefinitionLoader.CreateDemoDefinition());

    private static void Advance(WorkflowEngine engine, DetectionSnapshot snapshot, string nextStep)
    {
        Assert.False(engine.ApplyDetection(snapshot));
        Assert.True(engine.ApplyDetection(snapshot));
        Assert.Equal(nextStep, engine.GetView().Step.Id);
    }

    private sealed class TestClock : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
    }
}

namespace ChatGPTGuideAssistant.GuideCore;

public enum DetectionSignal
{
    None,
    BrowserRunning,
    BrowserForeground,
    BrowserOpenAiPage,
    BrowserLoginPage,
    BrowserRegistrationPage,
    BrowserAuthPage,
    BrowserVerificationPage,
    BrowserPhoneVerificationPage,
    BrowserPhoneVerificationCompletePage,
    BrowserNameAgePage,
    ChatGptProcessRunning,
    ChatGptWindowVisible,
    ChatGptLoginPage,
    ChatGptHomePage,
    PostRegistrationStarted,
    ConnectionTestPassed,
    RegistrationEmailCompleted,
    RegistrationProfileReached
}

public enum WorkflowAction
{
    None,
    OpenBrowser,
    OpenClient,
    OpenPhonePanel
}

public enum BrowserPageState
{
    Unknown,
    OpenAi,
    Login,
    Registration,
    NetworkError,
    Verification,
    PhoneVerification,
    PhoneCodeSent,
    PhoneNumberUsed,
    PhoneSendError,
    PhoneVerificationBlocked,
    PhoneVerificationStepExpired,
    PhoneCodeInvalid,
    NameAge,
    WorkspaceSelection,
    OpenClientConfirmation,
    DesktopSignInComplete,
    PasswordCreation
}

public enum ChatGptPageState
{
    Unknown,
    Login,
    Home,
    Occupation,
    Personalization,
    SkipSetupConfirmation,
    WindowsSetup,
    Registration
}

public enum ConnectionTestStatus
{
    Waiting,
    Succeeded,
    Failed
}

public enum ConversationSource
{
    Accessibility,
    Screen
}

public sealed record TestConversationObservation(
    string ConversationId, bool HasTestMessage, bool HasReply, bool IsReconnecting,
    int ReconnectAttempt, bool HasConnectionError);

public sealed record WorkflowStepDefinition
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Instruction { get; init; }
    public DetectionSignal RequiredSignal { get; init; }
    public bool AutoAdvance { get; init; }
    public bool AllowManualConfirmation { get; init; } = true;
    public string? TimeoutHint { get; init; }
    public WorkflowAction Action { get; init; }
}

public sealed record WorkflowDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<WorkflowStepDefinition> Steps { get; init; }
}

public sealed record DetectionSnapshot
{
    public bool EdgeRunning { get; init; }
    public bool ChromeRunning { get; init; }
    public bool BrowserForeground { get; init; }
    public BrowserPageState BrowserPage { get; init; }
    public bool BrowserPageProbeCompleted { get; init; }
    public bool? ChatGptInstalled { get; init; }
    public bool ChatGptProcessRunning { get; init; }
    public bool ChatGptWindowVisible { get; init; }
    public bool ChatGptForeground { get; init; }
    public ChatGptPageState ChatGptPage { get; init; }
    public bool ConversationListObserved { get; init; }
    public ConversationSource ConversationSource { get; init; }
    public IReadOnlyList<string> VisibleConversationIds { get; init; } = Array.Empty<string>();
    public TestConversationObservation? TestConversation { get; init; }
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();

    public bool HasSignal(DetectionSignal signal) => signal switch
    {
        DetectionSignal.None => true,
        DetectionSignal.BrowserRunning => EdgeRunning || ChromeRunning,
        DetectionSignal.BrowserForeground => BrowserForeground,
        DetectionSignal.BrowserOpenAiPage => BrowserPage != BrowserPageState.Unknown,
        DetectionSignal.BrowserLoginPage => BrowserPage == BrowserPageState.Login,
        DetectionSignal.BrowserRegistrationPage => BrowserPage == BrowserPageState.Registration,
        DetectionSignal.BrowserAuthPage => BrowserPage is BrowserPageState.Login or BrowserPageState.Registration,
        DetectionSignal.BrowserVerificationPage => BrowserPage == BrowserPageState.Verification,
        DetectionSignal.BrowserPhoneVerificationPage => RegistrationPageDetection.IsPhoneVerification(BrowserPage),
        DetectionSignal.BrowserPhoneVerificationCompletePage => BrowserPage == BrowserPageState.NameAge,
        DetectionSignal.BrowserNameAgePage => BrowserPage == BrowserPageState.NameAge,
        DetectionSignal.ChatGptProcessRunning => ChatGptProcessRunning,
        DetectionSignal.ChatGptWindowVisible => ChatGptWindowVisible,
        DetectionSignal.ChatGptLoginPage => ChatGptPage is ChatGptPageState.Login or ChatGptPageState.Registration,
        DetectionSignal.ChatGptHomePage => ChatGptPage == ChatGptPageState.Home,
        DetectionSignal.PostRegistrationStarted =>
            BrowserForeground && BrowserPage is (BrowserPageState.WorkspaceSelection or
                BrowserPageState.OpenClientConfirmation or BrowserPageState.DesktopSignInComplete) ||
            ChatGptForeground && ChatGptPage is (ChatGptPageState.Occupation or ChatGptPageState.Personalization or
                ChatGptPageState.SkipSetupConfirmation or ChatGptPageState.WindowsSetup or ChatGptPageState.Home),
        DetectionSignal.RegistrationProfileReached =>
            BrowserForeground && BrowserPage == BrowserPageState.NameAge ||
            HasSignal(DetectionSignal.PostRegistrationStarted),
        DetectionSignal.RegistrationEmailCompleted =>
            BrowserForeground && RegistrationPageDetection.IsPhoneVerification(BrowserPage) ||
            HasSignal(DetectionSignal.RegistrationProfileReached),
        _ => false
    };
}

public sealed record WorkflowProgress
{
    public required string WorkflowId { get; init; }
    public required string StepId { get; init; }
    public bool IsCompleted { get; init; }
    public bool LastAdvanceWasManual { get; init; }
    public DateTimeOffset LastUpdatedUtc { get; init; }
}

public sealed record WorkflowView
{
    public required WorkflowStepDefinition Step { get; init; }
    public required int StepIndex { get; init; }
    public required int TotalSteps { get; init; }
    public required bool IsCompleted { get; init; }
    public required bool IsConditionMet { get; init; }
    public required int StableMatches { get; init; }
    public required bool IsAutomaticAdvancePaused { get; init; }
    public required bool IsPastTimeout { get; init; }
    public ConnectionTestStatus ConnectionTest { get; init; }
    public bool IsConnectionTestReady { get; init; }
    public int TestConversationCount { get; init; }
}

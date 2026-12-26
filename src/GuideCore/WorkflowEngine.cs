namespace ChatGPTGuideAssistant.GuideCore;

public sealed class WorkflowEngine
{
    public const int RequiredStableMatches = 2;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(15);

    private readonly WorkflowDefinition _definition;
    private readonly TimeProvider _clock;
    private readonly ConnectionTest _connectionTest = new();
    private readonly int _connectionTestStepIndex;
    private int _currentStepIndex;
    private int _stableMatches;
    private int _stableClientHomeMatches;
    private bool _isCompleted;
    private bool _lastAdvanceWasManual;
    private bool _automaticAdvancePaused;
    private bool _browserRegistrationRefreshPending;
    private bool _conditionMet;
    private long _stepStarted;

    public WorkflowEngine(WorkflowDefinition definition, WorkflowProgress? progress = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Steps.Count == 0)
        {
            throw new ArgumentException("Workflow must contain at least one step.", nameof(definition));
        }

        _definition = definition;
        _clock = clock ?? TimeProvider.System;
        _connectionTestStepIndex = definition.Id == "demo-environment-check"
            ? FindStepIndex("connection-test") : -1;
        _stepStarted = _clock.GetTimestamp();
        if (progress?.WorkflowId == definition.Id)
        {
            var index = FindStepIndex(progress.StepId);
            if (index < 0 && definition.Id == "demo-environment-check")
            {
                index = progress.StepId switch
                {
                    "browser-running" or "browser-foreground" or "client-running" or "finish-demo" =>
                        FindStepIndex("client-window"),
                    _ => -1
                };
            }

            if (index >= 0)
            {
                _currentStepIndex = index;
                _isCompleted = progress.IsCompleted && (index == definition.Steps.Count - 1 ||
                    definition.Steps[index].Id == "client-login" &&
                    definition.Steps[^1].RequiredSignal == DetectionSignal.ConnectionTestPassed);
                _lastAdvanceWasManual = progress.LastAdvanceWasManual;
            }
        }
    }

    public WorkflowDefinition Definition => _definition;
    public bool NeedsDetectionConfirmation => _stableMatches > 0 || _stableClientHomeMatches > 0;

    // Returns true only when the persisted progress changed.
    public bool ApplyDetection(DetectionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var step = CurrentStep;
        if (CanJumpToConnectionTest(snapshot, step))
        {
            if (++_stableClientHomeMatches < RequiredStableMatches)
            {
                return false;
            }

            _currentStepIndex = _connectionTestStepIndex;
            _lastAdvanceWasManual = false;
            EnterCurrentStep();
            _connectionTest.Observe(snapshot);
            return true;
        }

        if (step.Id != "client-window" && TryGetBrowserStepId(snapshot) is { } browserStepId)
        {
            var browserStepIndex = FindStepIndex(browserStepId);
            if (step.Id == "open-registration" && browserStepId == "registration-page" &&
                _browserRegistrationRefreshPending)
            {
                _browserRegistrationRefreshPending = false;
                MoveToStep(browserStepId, manual: false);
                return true;
            }

            if (browserStepIndex == _currentStepIndex)
            {
                _stableMatches = 0;
            }
            else if (browserStepIndex >= 0)
            {
                if (++_stableMatches < RequiredStableMatches)
                {
                    return false;
                }

                MoveToStep(browserStepId, manual: false);
                return true;
            }
        }

        _stableClientHomeMatches = 0;
        if (step.RequiredSignal == DetectionSignal.ConnectionTestPassed)
        {
            if (_isCompleted || _automaticAdvancePaused)
            {
                return false;
            }

            _connectionTest.Observe(snapshot);
            _conditionMet = _connectionTest.Status == ConnectionTestStatus.Succeeded;
            if (_conditionMet)
            {
                AdvanceToNextStep(manual: false);
                return true;
            }

            return false;
        }

        _conditionMet = snapshot.HasSignal(step.RequiredSignal);
        if (step.RequiredSignal == DetectionSignal.ChatGptHomePage &&
            _definition.Steps[^1].RequiredSignal == DetectionSignal.ConnectionTestPassed)
        {
            _conditionMet &= snapshot.ChatGptForeground;
        }
        if (_isCompleted || _automaticAdvancePaused || !step.AutoAdvance || !_conditionMet)
        {
            _stableMatches = 0;
            return false;
        }

        _stableMatches++;
        if (_stableMatches < RequiredStableMatches)
        {
            return false;
        }

        AdvanceToNextStep(manual: false);
        if (CurrentStep.RequiredSignal == DetectionSignal.ConnectionTestPassed)
        {
            _connectionTest.Observe(snapshot);
        }
        return true;
    }

    public void InvalidateDetection()
    {
        _conditionMet = false;
        _stableMatches = 0;
        _stableClientHomeMatches = 0;
    }

    public void ResumeAutomaticAdvance()
    {
        _automaticAdvancePaused = false;
        _browserRegistrationRefreshPending = CurrentStep.Id == "open-registration";
        if (_connectionTest.Status == ConnectionTestStatus.Failed)
        {
            _connectionTest.Reset();
        }
        EnterCurrentStep();
    }

    public bool ConfirmCurrentStep()
    {
        if (_isCompleted || !CurrentStep.AllowManualConfirmation)
        {
            return false;
        }

        AdvanceToNextStep(manual: true);
        return true;
    }

    public bool ContinueWithExistingAccount()
    {
        if (_isCompleted || CurrentStep.Id != "open-registration")
        {
            return false;
        }

        var index = FindStepIndex("client-login");
        if (index <= _currentStepIndex)
        {
            return false;
        }

        _currentStepIndex = index;
        _lastAdvanceWasManual = true;
        _automaticAdvancePaused = false;
        EnterCurrentStep();
        return true;
    }

    public bool MovePrevious()
    {
        if (!_isCompleted && _currentStepIndex == 0)
        {
            return false;
        }

        if (!_isCompleted)
        {
            _currentStepIndex--;
        }

        _isCompleted = false;
        _lastAdvanceWasManual = false;
        _automaticAdvancePaused = true;
        _connectionTest.Reset();
        EnterCurrentStep();
        return true;
    }

    public void Reset()
    {
        _currentStepIndex = 0;
        _isCompleted = false;
        _lastAdvanceWasManual = false;
        _automaticAdvancePaused = false;
        _browserRegistrationRefreshPending = false;
        _connectionTest.Reset();
        EnterCurrentStep();
    }

    public WorkflowProgress ExportProgress() => new()
    {
        WorkflowId = _definition.Id,
        StepId = CurrentStep.Id,
        IsCompleted = _isCompleted,
        LastAdvanceWasManual = _lastAdvanceWasManual,
        LastUpdatedUtc = _clock.GetUtcNow()
    };

    public WorkflowView GetView() => new()
    {
        Step = CurrentStep,
        StepIndex = _currentStepIndex,
        TotalSteps = _definition.Steps.Count,
        IsCompleted = _isCompleted,
        IsConditionMet = _conditionMet,
        StableMatches = _stableMatches,
        IsAutomaticAdvancePaused = _automaticAdvancePaused,
        IsPastTimeout = _clock.GetElapsedTime(_stepStarted) >= StepTimeout,
        ConnectionTest = _isCompleted && CurrentStep.RequiredSignal == DetectionSignal.ConnectionTestPassed
            ? ConnectionTestStatus.Succeeded : _connectionTest.Status,
        IsConnectionTestReady = _connectionTest.IsReady,
        TestConversationCount = _connectionTest.Count
    };

    private WorkflowStepDefinition CurrentStep => _definition.Steps[_currentStepIndex];

    private bool CanJumpToConnectionTest(DetectionSnapshot snapshot, WorkflowStepDefinition step) =>
        !_isCompleted && !_automaticAdvancePaused &&
        step.Id is ("client-window" or "open-registration" or "client-login") &&
        _currentStepIndex > 0 && _currentStepIndex < _connectionTestStepIndex &&
        _definition.Steps[_connectionTestStepIndex].RequiredSignal == DetectionSignal.ConnectionTestPassed &&
        snapshot.ChatGptWindowVisible && snapshot.ChatGptPage == ChatGptPageState.Home &&
        (step.Id == "client-window" || snapshot.BrowserPage is BrowserPageState.Unknown or BrowserPageState.OpenAi);

    private string? TryGetBrowserStepId(DetectionSnapshot snapshot) => snapshot.BrowserPage switch
    {
        BrowserPageState.NetworkError => "open-registration",
        BrowserPageState.Login or BrowserPageState.Registration => "registration-page",
        BrowserPageState.PasswordCreation or BrowserPageState.Verification => "email-verification",
        BrowserPageState.PhoneVerification or BrowserPageState.PhoneCodeSent or
            BrowserPageState.PhoneNumberUsed or BrowserPageState.PhoneSendError or
            BrowserPageState.PhoneVerificationBlocked or BrowserPageState.PhoneVerificationStepExpired or
            BrowserPageState.PhoneCodeInvalid => "phone-verification",
        BrowserPageState.NameAge => "name-age",
        BrowserPageState.WorkspaceSelection or BrowserPageState.OpenClientConfirmation or
            BrowserPageState.DesktopSignInComplete => "client-login",
        _ => null
    };

    private int FindStepIndex(string stepId)
    {
        for (var index = 0; index < _definition.Steps.Count; index++)
        {
            if (_definition.Steps[index].Id == stepId)
            {
                return index;
            }
        }

        return -1;
    }

    private void AdvanceToNextStep(bool manual)
    {
        if (_currentStepIndex == _definition.Steps.Count - 1)
        {
            _isCompleted = true;
        }
        else
        {
            _currentStepIndex++;
        }

        _lastAdvanceWasManual = manual;
        _automaticAdvancePaused = false;
        EnterCurrentStep();
    }

    private void MoveToStep(string stepId, bool manual)
    {
        var index = FindStepIndex(stepId);
        if (index < 0)
        {
            return;
        }

        _currentStepIndex = index;
        _lastAdvanceWasManual = manual;
        _automaticAdvancePaused = false;
        EnterCurrentStep();
    }

    private void EnterCurrentStep()
    {
        _stepStarted = _clock.GetTimestamp();
        InvalidateDetection();
    }
}

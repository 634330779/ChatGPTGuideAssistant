namespace ChatGPTGuideAssistant.GuideCore;

public enum NodeGuideStep
{
    Register,
    Recharge,
    Purchase,
    Download,
    Import,
    EnableProxy,
    Completed
}

public sealed class NodeGuideSession
{
    private bool _reviewingStep;
    private bool _authenticated;

    public NodeGuideStep Step { get; private set; }
    public bool CanGoBack => Step is > NodeGuideStep.Register and < NodeGuideStep.Completed;
    public bool CanConfirmStep => _authenticated && Step < NodeGuideStep.Completed;
    public bool ImportConfirmedManually { get; private set; }

    public void ObservePlatform(PhonePanelSnapshot snapshot)
    {
        _authenticated = snapshot.Account == PhonePanelAccountState.Authenticated;
        if (!_authenticated)
        {
            Step = NodeGuideStep.Register;
            ImportConfirmedManually = false;
            _reviewingStep = false;
            return;
        }

        if (_reviewingStep)
        {
            return;
        }

        if (Step == NodeGuideStep.Register)
        {
            Advance();
        }

        if (Step == NodeGuideStep.Recharge && (snapshot.AvailableMinor > 0 || snapshot.RechargeConfirmed))
        {
            Advance();
        }
    }

    public void ObserveActiveSubscription()
    {
        if (!_reviewingStep && Step == NodeGuideStep.Purchase)
        {
            Advance();
        }
    }

    public void ConfirmExistingClient()
    {
        if (Step == NodeGuideStep.Download)
        {
            Advance();
        }
    }

    public void ObserveClient(bool installed, bool imported, bool proxyEnabled)
    {
        if (_reviewingStep)
        {
            return;
        }

        var stepDetected = Step switch
        {
            NodeGuideStep.Download => installed,
            NodeGuideStep.Import => imported,
            NodeGuideStep.EnableProxy => proxyEnabled && (imported || ImportConfirmedManually),
            _ => false
        };
        if (stepDetected)
        {
            Advance();
        }
    }

    public void GoBack()
    {
        if (!CanGoBack)
        {
            return;
        }

        Step--;
        ImportConfirmedManually = false;
        _reviewingStep = true;
    }

    public void ConfirmCurrentStep()
    {
        if (CanConfirmStep)
        {
            ImportConfirmedManually |= Step == NodeGuideStep.Import;
            Advance();
        }
    }

    private void Advance()
    {
        Step++;
        _reviewingStep = false;
    }
}

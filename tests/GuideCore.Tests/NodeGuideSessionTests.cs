using ChatGPTGuideAssistant.GuideCore;
using Xunit;

namespace ChatGPTGuideAssistant.Tests;

public sealed class NodeGuideSessionTests
{
    private static readonly PhonePanelSnapshot SignedIn = new() { Account = PhonePanelAccountState.Authenticated };

    [Fact]
    public void AdvancesThroughSixStepsOnlyAfterTheirEvidenceAndReturnsOnce()
    {
        var guide = new NodeGuideSession();
        guide.ObservePlatform(new());
        Assert.Equal(NodeGuideStep.Register, guide.Step);

        guide.ObservePlatform(SignedIn with { AvailableMinor = 0 });
        Assert.Equal(NodeGuideStep.Recharge, guide.Step);

        guide.ObservePlatform(SignedIn with { RechargeConfirmed = true });
        Assert.Equal(NodeGuideStep.Purchase, guide.Step);
        guide.ObserveClient(true, true, true);
        Assert.Equal(NodeGuideStep.Purchase, guide.Step);

        guide.ObserveActiveSubscription();
        guide.ObserveClient(false, false, false);
        Assert.Equal(NodeGuideStep.Download, guide.Step);
        guide.ObserveClient(true, false, false);
        Assert.Equal(NodeGuideStep.Import, guide.Step);

        guide.ObserveClient(true, true, false);
        Assert.Equal(NodeGuideStep.EnableProxy, guide.Step);
        guide.ObserveClient(true, false, true);
        Assert.Equal(NodeGuideStep.EnableProxy, guide.Step);
        guide.ObserveClient(true, true, true);
        Assert.Equal(NodeGuideStep.Completed, guide.Step);
        guide.ObserveClient(true, true, true);
        Assert.Equal(NodeGuideStep.Completed, guide.Step);
    }

    [Fact]
    public void AnExistingPositiveBalanceImmediatelyAdvancesToPurchase()
    {
        var guide = new NodeGuideSession();
        guide.ObservePlatform(SignedIn with { AvailableMinor = 100 });
        Assert.Equal(NodeGuideStep.Purchase, guide.Step);
        guide.ObserveActiveSubscription();
        Assert.Equal(NodeGuideStep.Download, guide.Step);
        guide.ConfirmExistingClient();
        Assert.Equal(NodeGuideStep.Import, guide.Step);
    }

    [Fact]
    public void GoingBackKeepsTheStepVisibleUntilTheUserContinues()
    {
        var guide = new NodeGuideSession();
        var funded = SignedIn with { AvailableMinor = 100 };
        guide.ObservePlatform(funded);
        guide.GoBack();
        guide.ObservePlatform(funded);
        Assert.Equal(NodeGuideStep.Recharge, guide.Step);
        guide.GoBack();
        guide.ObservePlatform(funded);
        Assert.Equal(NodeGuideStep.Register, guide.Step);
        Assert.True(guide.CanConfirmStep);
        Assert.False(guide.CanGoBack);
        guide.ConfirmCurrentStep();
        Assert.Equal(NodeGuideStep.Recharge, guide.Step);
        guide.ObservePlatform(funded);
        Assert.Equal(NodeGuideStep.Purchase, guide.Step);
        guide.ConfirmCurrentStep();
        guide.ConfirmExistingClient();
        Assert.Equal(NodeGuideStep.Import, guide.Step);
        guide.GoBack();
        guide.ObserveClient(true, true, true);
        Assert.Equal(NodeGuideStep.Download, guide.Step);
        guide.ConfirmExistingClient();
        Assert.Equal(NodeGuideStep.Import, guide.Step);
    }

    [Fact]
    public void ManualConfirmationsRequireLoginAndAreClearedOnSignOut()
    {
        var guide = new NodeGuideSession();
        guide.ConfirmCurrentStep();
        Assert.False(guide.CanConfirmStep);
        Assert.Equal(NodeGuideStep.Register, guide.Step);

        guide.ObservePlatform(SignedIn);
        foreach (var step in new[] { NodeGuideStep.Recharge, NodeGuideStep.Purchase, NodeGuideStep.Download, NodeGuideStep.Import, NodeGuideStep.EnableProxy })
        {
            Assert.Equal(step, guide.Step);
            guide.ConfirmCurrentStep();
        }
        Assert.Equal(NodeGuideStep.Completed, guide.Step);
        Assert.True(guide.ImportConfirmedManually);

        guide.ObservePlatform(new() { Account = PhonePanelAccountState.Expired });
        Assert.Equal(NodeGuideStep.Register, guide.Step);
        Assert.False(guide.CanConfirmStep);
        Assert.False(guide.ImportConfirmedManually);
    }
}

using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using ChatGPTGuideAssistant.GuideCore;
using ChatGPTGuideAssistant.WindowsDetection;
using Microsoft.Web.WebView2.Core;

namespace ChatGPTGuideAssistant;

public partial class PhonePanelWindow
{
    private void UpdateNodeGuide()
    {
        if (_nodeProgress is not { } progress)
        {
            return;
        }

        NodeBackButton.IsEnabled = !_nodeTransitioning && progress.CanGoBack;
        NodeConfirmStepButton.IsEnabled = !_nodeTransitioning && progress.CanConfirmStep;
        NodeConfirmStepButton.ToolTip = progress.CanConfirmStep ? null : "登录 SMS Panel 后可以继续";
        if (_displayedNodeStep == progress.Step)
        {
            return;
        }

        var step = progress.Step;
        var previous = _displayedNodeStep;
        var manualAdvance = _nodeManualAdvancePending;
        _nodeManualAdvancePending = false;
        _displayedNodeStep = step;
        var version = ++_nodeStepVersion;
        _nodeTransitioning = previous is not null;
        var current = (int)step;
        NodeProgress.ItemsSource = NodeSteps.Select((item, index) =>
        {
            var complete = index < current;
            var status = complete ? "已完成" : index == current ? "当前步骤" : "未完成";
            var label = complete ? $"✓ {item.Label}" : item.Label;
            return new NodeStepDisplay(label, $"{item.Label}，{status}", index == 0, index == current, complete);
        }).ToArray();

        NodeCurrentTitle.Text = current < NodeSteps.Length ? $"第 {current + 1} 步 · {NodeSteps[current].Label}" : "重新检测官网";
        NodeCurrentInstruction.Text = current < NodeSteps.Length
            ? NodeSteps[current].Instruction : "正在返回主助手，重新检测官网。";
        AlreadyHaveClientButton.Visibility = step == NodeGuideStep.Download ? Visibility.Visible : Visibility.Collapsed;
        NodeTransitionText.Text = previous is null ? "" : GetNodeTransitionMessage(previous.Value, step, manualAdvance);
        NodeTransitionNotice.Visibility = previous is null ? Visibility.Collapsed : Visibility.Visible;
        NodeBackButton.IsEnabled = !_nodeTransitioning && progress.CanGoBack;
        NodeConfirmStepButton.IsEnabled = !_nodeTransitioning && progress.CanConfirmStep;
        AlreadyHaveClientButton.IsEnabled = !_nodeTransitioning;

        _pendingNodePage = step is >= NodeGuideStep.Purchase and < NodeGuideStep.Completed ? step : null;
        if (previous is not null)
        {
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (_closed || !IsVisible || version != _nodeStepVersion)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(1.2));
                if (_closed || !IsVisible || version != _nodeStepVersion)
                {
                    return;
                }

                _nodeTransitioning = false;
                NodeTransitionNotice.Visibility = Visibility.Collapsed;
                NodeBackButton.IsEnabled = progress.CanGoBack;
                NodeConfirmStepButton.IsEnabled = progress.CanConfirmStep;
                AlreadyHaveClientButton.IsEnabled = true;

                if (step == NodeGuideStep.Completed)
                {
                    Close();
                    NodeGuideFinished?.Invoke();
                }
                else
                {
                    NavigateNodeStep(step);
                    await RefreshNodeGuideAsync();
                }
            }, DispatcherPriority.Normal);
        }
    }

    private static string GetNodeTransitionMessage(NodeGuideStep previous, NodeGuideStep next, bool manual)
    {
        if ((int)next < (int)previous)
        {
            return $"即将返回第 {(int)next + 1} 步「{NodeSteps[(int)next].Label}」，请稍候。";
        }

        if (manual)
        {
            return $"已确认完成「{NodeSteps[(int)previous].Label}」，即将进入「{NodeSteps[(int)next].Label}」。";
        }

        return previous switch
        {
            NodeGuideStep.Register => "检测到你已登录 SMS Panel，即将进入充值余额。",
            NodeGuideStep.Recharge => "检测到你的余额已到账，即将打开购买订阅。",
            NodeGuideStep.Purchase => "检测到你已购买订阅，即将进入下载客户端。",
            NodeGuideStep.Download => "检测到你已准备好代理客户端，即将进入导入客户端。",
            NodeGuideStep.Import => "检测到订阅已导入，即将进入打开代理。",
            NodeGuideStep.EnableProxy => "检测到系统代理已开启，即将返回主助手重新检测官网。",
            _ => $"检测完成，即将进入「{NodeSteps[(int)next].Label}」。"
        };
    }

    private void NavigateNodeStep(NodeGuideStep step)
    {
        if (PlatformBrowser.CoreWebView2 is not { } core)
        {
            return;
        }

        var target = step switch
        {
            NodeGuideStep.Register when _nodeProgress?.CanConfirmStep == true => "https://smspanel.dev/app#profile",
            NodeGuideStep.Register when IsNetworkService(core.Source) => _initialUrl,
            NodeGuideStep.Recharge => "https://smspanel.dev/app#wallet",
            NodeGuideStep.Purchase => "https://proxy.smspanel.dev/#/plans",
            NodeGuideStep.Download or NodeGuideStep.Import => "https://proxy.smspanel.dev/#/dashboard",
            NodeGuideStep.EnableProxy => "https://proxy.smspanel.dev/#/nodes",
            _ => null
        };
        if (target is not null && core.Source != target)
        {
            try
            {
                core.Navigate(target);
            }
            catch (Exception exception) when (IsBrowserException(exception))
            {
                _browserError = "网页切换失败，请点击「刷新并重新检测」。";
                Render(_session.Snapshot);
            }
        }
    }

    private async Task RefreshNodeGuideAsync()
    {
        if (_nodeProgress is not { } progress || _closed || !IsVisible || _checkingNode ||
            progress.Step is < NodeGuideStep.Purchase or NodeGuideStep.Completed ||
            PlatformBrowser.CoreWebView2 is not { } core)
        {
            return;
        }

        var version = _nodeStepVersion;
        var step = progress.Step;
        _checkingNode = true;
        try
        {
            if (!_pageLoading && IsNetworkService(core.Source))
            {
                var source = core.Source;
                var page = await ReadNetworkPageAsync(core, step, _pendingNodePage == step);
                if (_closed || !IsVisible || version != _nodeStepVersion || source != core.Source)
                {
                    return;
                }

                if (Uri.TryCreate(page?.Subscription, UriKind.Absolute, out var subscription) &&
                    subscription.Scheme is "https" or "http" && subscription.UserInfo.Length == 0)
                {
                    _nodeSubscription = subscription;
                    progress.ObserveActiveSubscription();
                    UpdateNodeGuide();
                    if (step != progress.Step)
                    {
                        return;
                    }
                }
                else if (page?.Subscription == "inactive")
                {
                    _nodeSubscription = null;
                }

                if (_pendingNodePage == step)
                {
                    if (page?.TargetReady == true)
                    {
                        _pendingNodePage = null;
                    }
                    else if (page?.DashboardReady == true && step is NodeGuideStep.Purchase or NodeGuideStep.EnableProxy)
                    {
                        // The provider may return to its dashboard after completing single sign-on.
                        NavigateNodeStep(step);
                    }
                }
            }

            if (step >= NodeGuideStep.Download)
            {
                var expectedSubscription = _nodeSubscription;
                var allowOtherProfiles = step == NodeGuideStep.EnableProxy && progress.ImportConfirmedManually;
                var client = await Task.Run(() => ClashPartyDetection.Capture(expectedSubscription, allowOtherProfiles));
                if (!_closed && IsVisible && version == _nodeStepVersion)
                {
                    progress.ObserveClient(client.Installed, client.Imported, client.ProxyEnabled);
                    UpdateNodeGuide();
                }
            }
        }
        catch (Exception exception) when (IsBrowserException(exception) || exception is JsonException)
        {
            // Retry on the next refresh. An unavailable observation is not evidence of completion.
        }
        finally
        {
            _checkingNode = false;
        }
    }

    private static async Task<NetworkPage?> ReadNetworkPageAsync(CoreWebView2 core, NodeGuideStep step, bool pending)
    {
        var result = await core.ExecuteScriptAsync($$"""
            (() => {
                if (location.origin !== 'https://proxy.smspanel.dev' || window.NEBULAX_PREVIEW ||
                    new URL(location.href).searchParams.get('demo') === '1') return null;
                const route = location.hash.split('?')[0];
                const stage = {{(int)step}};
                const visible = element => Boolean(element?.getClientRects().length);
                const card = document.querySelector('section.subscribe-card');
                const dashboard = route === '#/dashboard' && visible(card);
                const plans = route === '#/plans' && visible(document.querySelector('.plan-grid'));
                const nodes = route === '#/nodes' && visible(document.querySelector('.node-grid'));
                let subscription = null;
                if (dashboard) {
                    if (visible(card.querySelector('.empty'))) subscription = 'inactive';
                    else if (visible(card.querySelector('.info-list .status.success'))) {
                        subscription = card.querySelector('.subscribe-url')?.textContent.trim() || null;
                    }
                }
                if (plans && stage === {{(int)NodeGuideStep.Purchase}}) {
                    // Use the portal's signed-in, read-only account endpoints while on the plans page.
                    // The authorization value stays inside its own origin.
                    const auth = localStorage.getItem('nebulax_auth_data');
                    if (auth && (!window.__guideSubscriptionCheck || window.__guideSubscriptionCheck.auth !== auth ||
                        Date.now() >= window.__guideSubscriptionCheck.nextCheck)) {
                        const check = { auth, nextCheck: Date.now() + 15000, subscription: null };
                        window.__guideSubscriptionCheck = check;
                        const read = async path => {
                            const response = await fetch(path, { headers: { Accept: 'application/json', Authorization: auth },
                                cache: 'no-store', signal: AbortSignal.timeout(5000) });
                            if (!response.ok) throw new Error();
                            const payload = await response.json();
                            if (payload.status === 'fail') throw new Error();
                            return payload.data || payload;
                        };
                        Promise.all([read('/api/v1/user/info'), read('/api/v1/user/getSubscribe')]).then(([user, plan]) => {
                            const active = !user.banned && (plan.is_admin_unlimited ||
                                (Number(plan.transfer_enable) > 0 &&
                                 (plan.expired_at === null || Number(plan.expired_at) > Date.now() / 1000)));
                            check.subscription = active ? plan.subscribe_url || null : 'inactive';
                        }).catch(() => {});
                    }
                    if (auth && window.__guideSubscriptionCheck?.auth === auth)
                        subscription = window.__guideSubscriptionCheck.subscription;
                }

                let targetReady = plans && stage === {{(int)NodeGuideStep.Purchase}} ||
                    nodes && stage === {{(int)NodeGuideStep.EnableProxy}};
                if (dashboard && {{(pending ? "true" : "false")}}) {
                    const section = stage === {{(int)NodeGuideStep.Download}}
                        ? document.querySelector('.client-download-grid')
                        : stage === {{(int)NodeGuideStep.Import}}
                            ? document.querySelector('.quick-subscribe-card') || card : null;
                    if (visible(section)) {
                        section.scrollIntoView({block: 'center'});
                        targetReady = true;
                    }
                }
                return { Subscription: subscription, DashboardReady: dashboard, TargetReady: targetReady };
            })()
            """).WaitAsync(TimeSpan.FromSeconds(6));
        return JsonSerializer.Deserialize<NetworkPage>(result);
    }

}

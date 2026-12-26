(() => {
    // WebView2 executes this after navigation. Recheck the page in case the tab changed.
    if (location.origin !== 'https://smspanel.dev' ||
        !['/app', '/app.html'].includes(location.pathname) || location.hash !== '#workbench' ||
        new URLSearchParams(location.search).get('demo') === '1' || document.readyState !== 'complete') {
        return 'unknown';
    }

    const visible = el => !!el && !el.closest('[hidden], [aria-hidden="true"]') &&
        el.getClientRects().length > 0 && getComputedStyle(el).visibility === 'visible';
    const workbench = document.querySelector('#workbench.app-view.active');
    const pane = workbench?.querySelector('#workbenchOneTimePane');
    if (!visible(workbench) || !visible(pane) ||
        !workbench.querySelector('#workbenchOneTimeTab[aria-selected="true"]')) return 'unknown';

    const content = pane.querySelector('#workbenchContent');
    const empty = pane.querySelector('#workbenchEmpty');
    if (visible(empty) && content?.hidden) return 'empty';
    if (!visible(content) || visible(empty)) return 'unknown';

    // Read only service and status labels, never the number, SMS, or order identifier.
    const service = content.querySelector('#workbenchService')?.textContent || '';
    const status = content.querySelector('.current-order #currentStatus');
    if (!/\b(openai|chatgpt)\b/i.test(service) || !visible(status)) return 'unknown';
    const label = status.textContent.trim().toLowerCase();
    if (['已取消', '已超时', '已过期', '失败', '已失败', 'cancelled', 'canceled', 'expired', 'failed'].includes(label)) {
        // A past order can be selected alongside another order that is still active.
        return visible(content.querySelector('#activeOrderTabs')) ? 'unknown' : 'ended';
    }
    const copy = content.querySelector('#activeOrderPane button#copyNumber:enabled');
    if (visible(copy) && ['等待短信', '号码已分配', 'waiting for sms', 'number assigned'].includes(label)) {
        return 'assigned';
    }
    return 'unknown';
})()

"""Offline checks for the script embedded in WebView2. Requires Python Playwright and Edge."""

from pathlib import Path
from playwright.sync_api import sync_playwright

SCRIPT = (Path(__file__).resolve().parents[2] / "src/GuideApp/Assets/observe-workbench.js").read_text("utf-8")
HTML = """<!doctype html><meta charset="utf-8">
<section id="sms"><button>按月保留号码，持续接收短信</button></section>
<section id="orders"><select><option>等待短信</option></select></section>
<section id="workbench" class="app-view active">
  <button id="workbenchOneTimeTab" aria-selected="true">单次取号</button>
  <div id="workbenchOneTimePane">
    <section id="workbenchEmpty" hidden>暂无进行中的服务</section>
    <div id="workbenchContent">
      <dd id="workbenchService">美国 / OpenAI/ChatGPT</dd>
      <article class="current-order">
        <span id="currentStatus">等待短信</span>
        <div id="activeOrderPane"><button id="copyNumber">复制号码</button></div>
      </article>
    </div>
  </div>
</section>"""


def run(page):
    # All requests are fulfilled in memory. The browser never contacts the platform.
    page.route("**/*", lambda route: route.fulfill(content_type="text/html; charset=utf-8", body=HTML))

    def expect(expected):
        result = page.evaluate(SCRIPT)
        assert result == expected, (page.url, expected, result)

    url = "https://smspanel.dev/app"
    for other in ("#services", "#orders", "#sms", "#wallet", "?demo=1#workbench"):
        page.goto(url + other)
        expect("unknown")
    page.goto("https://example.org/app#workbench")
    expect("unknown")
    page.goto(url + "#workbench")
    expect("assigned")
    for selector, change in [
        ("#workbench", "el.classList.remove('active')"),
        ("#workbenchOneTimeTab", "el.setAttribute('aria-selected','false')"),
        ("#workbenchOneTimePane", "el.hidden = true"),
        ("#currentStatus", "el.remove()"),
        ("#copyNumber", "el.disabled = true"),
        ("#copyNumber", "el.style.display = 'none'"),
        ("#workbenchService", "el.textContent = 'Another service'"),
        ("#workbenchContent", "el.hidden = true"),
    ]:
        page.locator(selector).evaluate("el => " + change)
        expect("unknown")
        page.reload()
    for status, expected in [
        ("等待短信", "assigned"), ("Waiting for SMS", "assigned"),
        ("未开始", "unknown"), ("已创建", "unknown"), ("已收码", "unknown"),
        ("已完成", "unknown"), ("订单说明：等待短信", "unknown"),
        ("已取消", "ended"), ("已超时", "ended"), ("失败", "ended"), ("Expired", "ended"),
    ]:
        page.locator("#currentStatus").evaluate("(el, status) => el.textContent = status", status)
        expect(expected)
    page.locator(".current-order").evaluate("""el => el.insertAdjacentHTML(
        'beforeend', '<div id="activeOrderTabs">其他活跃订单</div>')""")
    expect("unknown")
    page.evaluate("() => {workbenchContent.hidden = true; workbenchEmpty.hidden = false}")
    expect("empty")


if __name__ == "__main__":
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(channel="msedge", headless=True)
        run(browser.new_page())
        browser.close()
    print("Workbench DOM regression checks passed.")

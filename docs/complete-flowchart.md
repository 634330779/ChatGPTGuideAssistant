# ChatGPT 注册登录引导助手完整流程图

```mermaid
flowchart TD
    START([启动助手]) --> WELCOME[欢迎页<br/>带你轻松用上 ChatGPT]
    WELCOME --> START_USE[点击“开始使用”]
    START_USE --> LOOP[进入自动检测循环<br/>轮询 500 毫秒，窗口事件触发立即复查]

    LOOP --> STABLE[同一检测信号连续识别 2 次]
    STABLE --> CLIENT_WINDOW

    subgraph FIRST[第一阶段 · 客户端与官网]
        CLIENT_WINDOW{ChatGPT 客户端窗口状态}
        CLIENT_WINDOW -->|未打开| OPEN_CLIENT[提示打开 ChatGPT 客户端]
        OPEN_CLIENT --> LOOP
        CLIENT_WINDOW -->|登录或注册页| CLICK_REGISTER[提示用户在客户端点击“注册”]
        CLICK_REGISTER --> BROWSER_CHECK[开始检查 Edge 或 Chrome 的页面]
        CLIENT_WINDOW -->|已识别 ChatGPT 主界面| DIRECT_TEST[直接进入连接测试]
    end

    BROWSER_CHECK --> BROWSER_PAGE
    subgraph BROWSER[浏览器页面检测]
        BROWSER_PAGE{当前浏览器页面}
        BROWSER_PAGE -->|官方登录或注册页| EMAIL_GROUP[进入“邮箱注册与验证”]
        BROWSER_PAGE -->|官方页面加载失败| NODE_ERROR[显示“请更换网络节点后刷新页面”]
        BROWSER_PAGE -->|页面未打开或无法识别| BROWSER_WAIT[提示打开或切换到 ChatGPT 页面]
        NODE_ERROR --> NODE_RETRY[我已连接节点，重新检测]
        NODE_ERROR --> NODE_GET[我没有节点，获取节点]
        NODE_RETRY --> BROWSER_CHECK
        NODE_GET --> NODE_GUIDE[独立窗口显示节点步骤和 SMS Panel]
        NODE_GUIDE --> NODE_ACCOUNT[注册或登录平台账号]
        NODE_ACCOUNT --> NODE_EMAIL[完成平台邮箱验证]
        NODE_EMAIL --> NODE_RECHARGE[进入钱包充值并完成充值]
        NODE_RECHARGE --> NODE_PROXY[打开网络加速]
        NODE_PROXY --> NODE_SUBSCRIBE[购买订阅并查看节点列表]
        NODE_SUBSCRIBE --> NODE_CLIENT[在仪表盘下载 Windows 客户端]
        NODE_CLIENT --> NODE_CONFIG[复制订阅地址并导入客户端]
        NODE_CONFIG --> NODE_CONNECT[选择在线节点并连接]
        NODE_CONNECT --> NODE_RECHECK[刷新官网后点击“我已连接节点，重新检测”]
        NODE_RECHECK --> BROWSER_CHECK
        BROWSER_WAIT --> LOOP
    end

    subgraph EMAIL[邮箱注册与验证]
        EMAIL_GROUP --> LOGIN_OR_SIGNUP{浏览器当前页面}
        LOGIN_OR_SIGNUP -->|登录或注册页| AUTH_CONTINUE[按当前页面继续<br/>注册时推荐使用 QQ 邮箱]
        LOGIN_OR_SIGNUP -->|注册页| EMAIL_INPUT[填写注册邮箱并点击“继续”]
        AUTH_CONTINUE --> EMAIL_INPUT
        EMAIL_INPUT --> PASSWORD_OR_CODE{下一页类型}
        PASSWORD_OR_CODE -->|创建密码| PASSWORD[设置密码并点击“继续”]
        PASSWORD_OR_CODE -->|检查收件箱| EMAIL_CODE[查收 OpenAI 邮件并填写验证码]
        PASSWORD --> EMAIL_NEXT[自动检测下一页面]
        EMAIL_CODE --> EMAIL_NEXT
        EMAIL_NEXT -->|邮箱流程完成且无手机验证| PROFILE
        EMAIL_NEXT -->|检测到电话号码页面| PHONE_GROUP[进入“手机验证”]
    end

    subgraph PHONE[手机验证]
        PHONE_GROUP --> PHONE_PAGE[检测到电话号码是必填项]
        PHONE_PAGE --> PHONE_ACTION[显示“获取手机号并接码”按钮]
        PHONE_ACTION --> PHONE_PANEL
        PHONE_PAGE -->|已有可用手机号| ENTER_PHONE[填写手机号并选择短信或 WhatsApp]
        PHONE_PANEL --> PANEL_ACCOUNT{接码平台账户状态}
        PANEL_ACCOUNT -->|未注册| PANEL_REGISTER[注册接码平台账户]
        PANEL_ACCOUNT -->|未登录| PANEL_LOGIN[登录接码平台账户]
        PANEL_ACCOUNT -->|已登录| PANEL_BALANCE[查询账户余额]
        PANEL_REGISTER --> PANEL_EMAIL[验证平台邮箱]
        PANEL_EMAIL --> PANEL_BALANCE
        PANEL_LOGIN --> PANEL_BALANCE
        PANEL_BALANCE -->|余额不足| PANEL_RECHARGE[创建充值订单并完成充值]
        PANEL_BALANCE -->|余额可用| PANEL_NUMBER[选择服务并获取手机号]
        PANEL_RECHARGE --> PANEL_NUMBER
        PANEL_NUMBER --> ENTER_PHONE
        ENTER_PHONE --> SEND_CODE[在 ChatGPT 页面发送验证码]
        SEND_CODE --> SEND_RESULT{发送结果}
        SEND_RESULT -->|验证码已发送| WAIT_CODE[接码平台等待验证码，最长 2 分钟]
        SEND_RESULT -->|号码已使用| CHANGE_NUMBER[返回平台更换手机号]
        SEND_RESULT -->|发送失败| CHANGE_CHANNEL[切换到 WhatsApp 或重新取号]
        WAIT_CODE -->|收到验证码| FILL_PHONE_CODE[回到 ChatGPT 页面填写验证码]
        WAIT_CODE -->|超时| CHANGE_NUMBER
        CHANGE_NUMBER --> PANEL_NUMBER
        CHANGE_CHANNEL --> PANEL_NUMBER
        FILL_PHONE_CODE --> PHONE_NEXT[手机验证完成]
        PHONE_NEXT --> PROFILE
    end

    subgraph PROFILE_STEP[基本信息]
        PROFILE[进入基本信息页面]
        PROFILE --> NAME_AGE[填写姓名和年龄并点击“继续”]
        NAME_AGE --> HANDOFF{后续页面类型}
        HANDOFF -->|工作空间选择| CLIENT_LOGIN
        HANDOFF -->|打开 ChatGPT 客户端确认| CLIENT_LOGIN
        HANDOFF -->|桌面端登录完成| CLIENT_LOGIN
    end

    subgraph LOGIN[客户端登录与首次设置]
        CLIENT_LOGIN[进入客户端登录阶段]
        CLIENT_LOGIN --> OPEN_APP[浏览器提示打开 ChatGPT 时点击“打开”]
        OPEN_APP --> CLIENT_SETUP{客户端首次设置页面}
        CLIENT_SETUP -->|职业选择| OCCUPATION[选择职业并继续]
        CLIENT_SETUP -->|个性化任务| PERSONALIZATION[按提示跳过或继续]
        CLIENT_SETUP -->|跳过设置确认| SKIP_SETUP[点击“前往 ChatGPT”]
        CLIENT_SETUP -->|Windows 设置| WINDOWS_SETUP[完成 Windows 设置]
        CLIENT_SETUP -->|已是客户端主界面| DIRECT_TEST
        OCCUPATION --> CLIENT_SETUP
        PERSONALIZATION --> CLIENT_SETUP
        SKIP_SETUP --> CLIENT_SETUP
        WINDOWS_SETUP --> CLIENT_SETUP
    end

    DIRECT_TEST --> CONNECTION[进入连接测试]
    CONNECTION --> TEST_ACTION[提示在 ChatGPT 对话框输入并发送<br/>“你好，能正常工作吗”]
    TEST_ACTION --> THREE_CHATS[建议新建 3 个对话并分别发送测试消息]
    THREE_CHATS --> TEST_MONITOR[检测前台客户端、聊天列表和回复状态]
    TEST_MONITOR --> TEST_RESULT{连接测试结果}
    TEST_RESULT -->|任意测试对话收到正常回复| DONE([引导完成])
    TEST_RESULT -->|3 个对话均重连 5 次后失败| RETRY_NETWORK[提示更换网络节点]
    RETRY_NETWORK --> RETRY_TEST[点击“重新检测”后重新测试]
    RETRY_TEST --> TEST_ACTION

    PHONE_PANEL -.->|关闭窗口后保留会话| PHONE_GROUP
    LOOP -.->|重新检测按钮| LOOP
    LOOP -.->|上一步或重新开始| RESET[重置或暂停自动推进]
    RESET --> WELCOME

    classDef start fill:#e6f5ee,stroke:#13785b,color:#123f34,stroke-width:2px;
    classDef group fill:#eef8f3,stroke:#8bc5ad,color:#123f34,stroke-width:1px;
    classDef decision fill:#fff8e8,stroke:#d7a94d,color:#5b461b,stroke-width:1px;
    classDef error fill:#fff0ee,stroke:#d97365,color:#6a2d27,stroke-width:1px;
    classDef done fill:#e7f6ed,stroke:#2d8c5c,color:#15512f,stroke-width:2px;

    class START,WELCOME,START_USE,DONE start;
    class EMAIL_GROUP,PHONE_GROUP,PROFILE,CLIENT_LOGIN,CONNECTION group;
    class CLIENT_WINDOW,BROWSER_PAGE,LOGIN_OR_SIGNUP,PASSWORD_OR_CODE,PANEL_ACCOUNT,SEND_RESULT,HANDOFF,CLIENT_SETUP,TEST_RESULT decision;
    class NODE_ERROR,RETRY_NETWORK error;
```

## 自动推进规则

- 客户端主界面在第一阶段识别后，连续两次稳定识别直接进入连接测试。
- 浏览器已识别登录、注册、密码、邮箱或手机页面时，浏览器流程优先进入对应内部步骤。
- 界面顶部显示 5 个合并阶段，内部仍使用原来的 8 个步骤 ID 保存和恢复进度。
- 手机接码平台使用独立 WebView，会话、登录状态、余额和取号状态保留在助手进程中。
- 网络错误、号码已使用、发送失败和验证码超时都回到对应的重试分支。

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using ChatGPTGuideAssistant.GuideCore;

namespace ChatGPTGuideAssistant;

public partial class PhonePanelWindow
{
    private enum PracticeScreen { Register, SignIn, Email, Wallet, Payment, MarketEntry, Market, Order }

    private bool _practiceSigningIn;
    private PracticeScreen? _practiceScreen;

    private PracticeScreen GetPracticeScreen(PhonePanelSnapshot snapshot)
    {
        return snapshot.Account switch
        {
            PhonePanelAccountState.EmailVerification when !_practiceSigningIn => PracticeScreen.Email,
            PhonePanelAccountState.Authenticated when snapshot.NumberState != PhonePanelNumberState.None => PracticeScreen.Order,
            PhonePanelAccountState.Authenticated when _practice?.IsMarketOpen == true => PracticeScreen.Market,
            PhonePanelAccountState.Authenticated when snapshot.RechargeConfirmed => PracticeScreen.MarketEntry,
            PhonePanelAccountState.Authenticated when snapshot.Payment == PhonePanelPaymentState.Pending => PracticeScreen.Payment,
            PhonePanelAccountState.Authenticated => PracticeScreen.Wallet,
            _ => _practiceSigningIn ? PracticeScreen.SignIn : PracticeScreen.Register
        };
    }

    private void RenderPracticePlatform(PhonePanelSnapshot snapshot)
    {
        if (_practice is null)
        {
            return;
        }

        var screen = GetPracticeScreen(snapshot);
        if (_practiceScreen != screen)
        {
            PracticePlatformMessage.Text = "";
            _practiceScreen = screen;
        }

        var (title, detail, action) = screen switch
        {
            PracticeScreen.Register => ("注册接码平台", "演练邮箱 panel@example.invalid\n演练密码 Demo-Panel-2026", "注册模拟平台"),
            PracticeScreen.SignIn => ("登录接码平台", "使用演练账号 panel@example.invalid 登录。", "登录模拟平台"),
            PracticeScreen.Email => ("验证接码平台邮箱", $"模拟邮箱验证码为 {PhonePanelPractice.PlatformEmailCode}", "验证平台邮箱"),
            PracticeScreen.Wallet => ("钱包充值", "虚拟余额 $0.00。选择 $5.00 模拟充值后进入付款页。", "创建模拟充值订单"),
            PracticeScreen.Payment => ("确认付款", "模拟订单金额 $5.00。点击确认后余额会更新。", "确认模拟付款"),
            PracticeScreen.MarketEntry => ("服务市场", "虚拟余额已到账，打开接码服务进入单次取号。", "进入接码服务"),
            PracticeScreen.Market => ("接码服务 · 单次取号", "选择服务和地区后获取一个模拟号码。", "获取模拟号码"),
            _ => snapshot.NumberState switch
            {
                PhonePanelNumberState.WaitingForCode => ("等待短信", "模拟短信将在约十秒后出现在这里。", ""),
                PhonePanelNumberState.CodeReceived => ("已收到模拟短信", "把下方验证码填回 ChatGPT 手机验证页。", ""),
                PhonePanelNumberState.CodeTimedOut => ("模拟短信超时", "回到接码服务，换一个地区重新取号。", ""),
                _ => ("工作台 · 号码已就绪", "复制号码，返回 ChatGPT 填写号码并发送验证码。", "")
            }
        };
        PracticePlatformTitle.Text = title;
        PracticePlatformDetail.Text = detail;
        PracticePlatformEmailCode.Visibility = screen == PracticeScreen.Email ? Visibility.Visible : Visibility.Collapsed;
        PracticeMarketFields.Visibility = screen == PracticeScreen.Market ? Visibility.Visible : Visibility.Collapsed;
        PracticeOrderNumberRow.Visibility = screen == PracticeScreen.Order && _practice.Number is not null
            ? Visibility.Visible : Visibility.Collapsed;
        if (PracticeOrderNumber.Text != _practice.Number)
        {
            PracticeOrderNumber.Text = _practice.Number ?? "";
        }

        var sms = _practice.SmsCode;
        PracticeSmsRow.Visibility = sms is null ? Visibility.Collapsed : Visibility.Visible;
        if (PracticeSmsCode.Text != sms)
        {
            PracticeSmsCode.Text = sms ?? "";
        }

        PracticeTimeoutButton.Visibility = snapshot.NumberState == PhonePanelNumberState.WaitingForCode
            ? Visibility.Visible : Visibility.Collapsed;
        if (snapshot.NumberState == PhonePanelNumberState.WaitingForCode)
        {
            ReturnButton.Content = "返回 ChatGPT 验证页";
        }

        LoginButton.Content = _practiceSigningIn ? "返回注册" : "已有账号，前往登录";
        PracticePlatformAction.Content = action;
        PracticePlatformAction.Visibility = action.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdatePracticeMarketAction();
    }

    private void PracticeMarketSelection_Changed(object sender, SelectionChangedEventArgs e) =>
        UpdatePracticeMarketAction();

    private void UpdatePracticeMarketAction()
    {
        if (PracticePlatformAction is not null)
        {
            PracticePlatformAction.IsEnabled = _practiceScreen != PracticeScreen.Market ||
                (PracticeMarketService.SelectedIndex >= 0 && PracticeMarketRegion.SelectedIndex >= 0);
        }
    }

    private void PracticePlatformAction_Click(object sender, RoutedEventArgs e)
    {
        if (_practice is not { } practice)
        {
            return;
        }

        switch (_practiceScreen)
        {
            case PracticeScreen.Register:
                practice.Register();
                PracticePlatformEmailCode.Focus();
                break;
            case PracticeScreen.SignIn:
                practice.SignIn();
                break;
            case PracticeScreen.Email:
                if (!practice.VerifyEmail(PracticePlatformEmailCode.Text))
                {
                    PracticePlatformMessage.Text = "验证码错误，请输入本页显示的六位验证码。";
                    PracticePlatformEmailCode.Focus();
                    PracticePlatformEmailCode.SelectAll();
                }
                break;
            case PracticeScreen.Wallet:
                practice.CreateRecharge();
                break;
            case PracticeScreen.Payment:
                practice.CompleteRecharge();
                break;
            case PracticeScreen.MarketEntry:
                OpenPracticeMarket();
                break;
            case PracticeScreen.Market when PracticeMarketService.SelectedIndex >= 0 && PracticeMarketRegion.SelectedIndex >= 0:
                practice.IssueNumber(unitedKingdom: PracticeMarketRegion.SelectedIndex == 1);
                break;
        }
    }

    private void OpenPracticeMarket()
    {
        if (_practice is null)
        {
            return;
        }

        PracticeMarketRegion.SelectedIndex = -1;
        _practice.OpenMarket();
        Render(_session.Snapshot);
    }

    private void PracticeTimeout_Click(object sender, RoutedEventArgs e) => _practice?.SimulateTimeout();

    private void CopyPracticeNumber_Click(object sender, RoutedEventArgs e) => CopyPracticeValue(_practice?.Number, "号码");

    private void CopyPracticeSms_Click(object sender, RoutedEventArgs e) => CopyPracticeValue(_practice?.SmsCode, "验证码");

    private void CopyPracticeValue(string? value, string name)
    {
        if (value is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(value);
            PracticePlatformMessage.Text = $"已复制{name}。";
        }
        catch (ExternalException)
        {
            PracticePlatformMessage.Text = $"剪贴板暂不可用，请在注册页手动填写{name}。";
        }
    }
}

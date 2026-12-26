using System.Windows;
using System.Windows.Automation;
using System.Text.RegularExpressions;
using ChatGPTGuideAssistant.GuideCore;

namespace ChatGPTGuideAssistant.WindowsDetection;

internal static class ClientConversationReader
{
    internal static (bool Observed, string[]? Ids, TestConversationObservation? Conversation) Read(
        AutomationElement root, IReadOnlyList<AutomationElement> elements)
    {
        var window = root.Current.BoundingRectangle;
        if (window.IsEmpty)
        {
            return default;
        }

        var nodes = elements.Select(element => new Node(element, element.Current)).Where(node =>
            !node.Info.IsOffscreen && !node.Bounds.IsEmpty && node.Bounds.Width > 0 && node.Bounds.Height > 0 &&
            window.IntersectsWith(node.Bounds)).ToArray();
        var newChat = nodes.FirstOrDefault(node => (node.Info.ControlType == ControlType.Button ||
                node.Info.ControlType == ControlType.Hyperlink) &&
            HasName(node, "新对话", "新聊天", "新建聊天", "New chat", "New thread"));
        if (newChat is null)
        {
            return default;
        }

        var composer = nodes.Where(node => node.Info.ControlType == ControlType.Edit &&
                node.Bounds.Top > window.Top + window.Height / 2 && node.Bounds.Width > window.Width / 4)
            .OrderByDescending(node => node.Bounds.Width).FirstOrDefault();
        var bodyLeft = composer is null
            ? Math.Min(newChat.Bounds.Right, window.Left + window.Width * .38)
            : Math.Min(composer.Bounds.Left, window.Left + window.Width * .52);
        var recent = nodes.FirstOrDefault(node => node.Bounds.Left < bodyLeft &&
            node.Bounds.Top >= newChat.Bounds.Top && HasName(node, "最近", "Recent", "Chats", "聊天"));
        if (newChat.Bounds.Width < 75 && recent is null && !nodes.Any(node =>
                node.Bounds.Left < bodyLeft && HasName(node, "项目", "Projects")))
        {
            return default;
        }

        var rows = nodes.Where(node => node.Bounds.Left < bodyLeft && node.Bounds.Right <= bodyLeft + 8 &&
                node.Bounds.Top >= (recent?.Bounds.Bottom ?? newChat.Bounds.Bottom) &&
                (node.Info.ControlType == ControlType.Hyperlink ||
                 node.Info.ControlType == ControlType.ListItem ||
                 node.Info.ControlType == ControlType.Button && node.Bounds.Width > 75) &&
                !string.IsNullOrWhiteSpace(node.Info.Name))
            .Select(node => new ThreadRow(node, ReadRoute(node.Element) ?? RuntimeId(node.Element)))
            .DistinctBy(row => row.Id).ToArray();
        var activeRoute = nodes.Where(node => node.Info.ControlType == ControlType.Document)
            .Select(node => ReadRoute(node.Element)).FirstOrDefault(route => route is not null);
        var ids = rows.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        if (activeRoute is not null)
        {
            ids.Add(activeRoute);
        }

        var body = nodes.Where(node => node.Bounds.Left >= bodyLeft - 12 &&
            node.Bounds.Bottom <= (composer?.Bounds.Top ?? window.Bottom - window.Height * .10)).ToArray();
        var message = body.Where(node => node.Info.ControlType == ControlType.Text &&
                node.Bounds.Top > window.Top + window.Height * .09 &&
                node.Bounds.Left > bodyLeft + (window.Right - bodyLeft) * .42 &&
                RegistrationPageDetection.IsTestMessage(node.Info.Name))
            .MinBy(node => node.Bounds.Top);
        if (message is null)
        {
            return (true, ids.ToArray(), null);
        }

        var conversationId = activeRoute ?? FindActiveRow(rows, body, message);
        if (conversationId is null)
        {
            return (true, ids.ToArray(), null);
        }

        var panelAfterMessage = body.Where(node => node.Bounds.Top >= message.Bounds.Bottom - 2).ToArray();
        var statusText = string.Join(" ", panelAfterMessage.Where(node => node.Info.ControlType == ControlType.Text ||
                node.Info.ControlType == ControlType.Button)
            .OrderBy(node => (int)(node.Bounds.Top / 6)).ThenBy(node => node.Bounds.Left)
            .Select(node => node.Info.Name));
        var reply = panelAfterMessage.Any(node => node.Info.ControlType == ControlType.Button &&
            node.Bounds.Left < bodyLeft + (window.Right - bodyLeft) * .6 &&
            HasName(node, "复制", "Copy", "复制回复", "Copy response", "回复不错", "回复不佳",
                "Good response", "Bad response")) &&
            panelAfterMessage.Any(node => node.Info.ControlType == ControlType.Text &&
                node.Bounds.Left < bodyLeft + (window.Right - bodyLeft) * .55 &&
                IsReplyText(node.Info.Name));
        var generating = nodes.Any(node => node.Info.ControlType == ControlType.Button &&
            node.Bounds.Left >= bodyLeft &&
            HasName(node, "停止", "停止回复", "停止生成", "停止流式传输", "Stop", "Stop generating", "Stop response", "Stop streaming"));

        return (true, ids.ToArray(),
            RegistrationPageDetection.ObserveConversation(conversationId, reply, generating, statusText));
    }

    private static bool IsReplyText(string text) =>
        !string.IsNullOrWhiteSpace(text) && !RegistrationPageDetection.IsTestMessage(text) &&
        !HasText(text, "正在思考", "Thinking", "正在重新连接", "Reconnecting", "重连", "重试", "Retry",
            "连接失败", "Network error", "Connection failed", "stream disconnected", "错误", "Error");

    private static string? FindActiveRow(ThreadRow[] rows, Node[] body, Node message)
    {
        var selected = rows.Where(row => IsSelected(row.Node.Element)).ToArray();
        if (selected.Length == 1)
        {
            return selected[0].Id;
        }

        var titleNodes = body.Where(node => node.Bounds.Bottom < message.Bounds.Top &&
            (node.Info.ControlType == ControlType.Text || node.Info.ControlType == ControlType.Button)).ToArray();
        var matches = rows.Where(row => titleNodes.Any(title =>
            string.Equals(title.Info.Name, row.Node.Info.Name, StringComparison.Ordinal))).ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    private static bool IsSelected(AutomationElement element) =>
        element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection) &&
            ((SelectionItemPattern)selection).Current.IsSelected ||
        element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) &&
            ((TogglePattern)toggle).Current.ToggleState == ToggleState.On ||
        AutomationProperty.LookupById(30102) is { } ariaProperties &&
            element.GetCurrentPropertyValue(ariaProperties, true) is string properties &&
            Regex.IsMatch(properties, @"(?:^|;)current=(?:true|page)(?:;|$)", RegexOptions.IgnoreCase);

    private static string? ReadRoute(AutomationElement element)
    {
        if ((element.Current.ControlType != ControlType.Hyperlink && element.Current.ControlType != ControlType.Document) ||
            !element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
        {
            return null;
        }

        var value = ((ValuePattern)pattern).Current.Value;
        var match = Regex.Match(value ?? string.Empty,
            @"/(?:local|c|conversation|threads)/([a-zA-Z0-9_-]{12,128})(?:[/?#]|$)");
        return match.Success ? "thread:" + match.Groups[1].Value : null;
    }

    private static string RuntimeId(AutomationElement element) =>
        $"{element.Current.ProcessId}:{string.Join(".", element.GetRuntimeId())}";

    private static bool HasName(Node node, params string[] values) =>
        values.Contains(node.Info.Name.Trim(), StringComparer.OrdinalIgnoreCase);

    private static bool HasText(string text, params string[] values) =>
        values.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));

    private sealed record Node(AutomationElement Element, AutomationElement.AutomationElementInformation Info)
    {
        public Rect Bounds => Info.BoundingRectangle;
    }

    private sealed record ThreadRow(Node Node, string Id);
}

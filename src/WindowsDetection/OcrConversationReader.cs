using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using ChatGPTGuideAssistant.GuideCore;

namespace ChatGPTGuideAssistant.WindowsDetection;

internal static class OcrConversationReader
{
    public static (bool Observed, string[]? Ids, TestConversationObservation? Conversation) Read(OcrFrame frame)
    {
        foreach (var lines in frame.Groups)
        {
            var result = Read(frame, lines);
            if (result.Observed)
            {
                return result;
            }
        }

        return default;
    }

    private static (bool Observed, string[]? Ids, TestConversationObservation? Conversation) Read(
        OcrFrame frame, OcrTextLine[] lines)
    {
        var sidebar = lines.Where(line => line.Bounds.Left < frame.Width * .16).ToArray();
        var newChat = sidebar.FirstOrDefault(line => IsNamed(line, "新对话", "新对活", "新聊天", "新建聊天", "newchat", "newthread"));
        newChat ??= sidebar.FirstOrDefault(line => IsNamed(line, "codex") &&
            sidebar.Any(item => IsNamed(item, "pullrequest")));
        if (newChat is null)
        {
            return default;
        }

        var recent = sidebar.FirstOrDefault(line =>
            line.Bounds.Top > newChat.Bounds.Bottom && IsNamed(line, "最近", "recent", "chats", "聊天"));
        var hasProjects = sidebar.Any(line => IsNamed(line, "项目", "projects", "pullrequest"));
        if (recent is null && !hasProjects)
        {
            return default;
        }

        var rows = sidebar.Where(line => line.Bounds.Top > (recent?.Bounds.Bottom ?? frame.Height * .20) &&
                line.Bounds.Top < frame.Height * .89 && IsTestMessage(line))
            .OrderByDescending(line => line.Bounds.Top).ToArray();
        var ids = Enumerable.Range(1, rows.Length).Select(number => $"test-row:{number}").ToArray();
        var message = FindTestMessage(frame, lines);
        if (message is null || rows.Length == 0)
        {
            return (true, ids, null);
        }

        var activeIndex = rows.Length == 1 ? 0 : FindSelectedRow(frame, rows);
        if (activeIndex < 0)
        {
            return (true, ids, null);
        }

        var answer = lines.Where(line => line.Bounds.Top >= message.Bounds.Bottom - 2 &&
            line.Bounds.Bottom < frame.Height * .81 &&
            line.Bounds.Left >= frame.Width * .19 && line.Bounds.Left <= frame.Width * .59).ToArray();
        var text = string.Join("\n", answer.Select(line =>
            Regex.Replace(line.Text, @"(?<=[\u3400-\u9fff])[ \t]+(?=[\u3400-\u9fff])", string.Empty)));
        var generating = answer.Any(line => IsNamed(line, "正在思考", "过在思考", "思考中", "thinking", "hinking", "working"));
        var status = RegistrationPageDetection.ObserveConversation(ids[activeIndex], false, generating, text);
        var reply = !status.IsReconnecting && !status.HasConnectionError && answer.Any(IsReply);
        return (true, ids, status with { HasReply = reply });
    }

    private static OcrTextLine? FindTestMessage(OcrFrame frame, OcrTextLine[] lines)
    {
        var rightSide = lines.Where(line => line.Bounds.Left > frame.Width * .50 &&
            line.Bounds.Top > frame.Height * .13 && line.Bounds.Bottom < frame.Height * .78).ToArray();
        return rightSide.Where(line => IsTestMessage(line) || IsNamed(line, "你好", "你好，", "你好,") &&
                rightSide.Any(next => next.Bounds.Left > line.Bounds.Right &&
                    next.Bounds.Left - line.Bounds.Right < line.Bounds.Height * 2 &&
                    Math.Abs(next.Bounds.Top - line.Bounds.Top) < line.Bounds.Height / 2 &&
                    IsNamed(next, "能正常工作吗", "能正常工作吗？", "能正堂工作吗")))
            .MinBy(line => line.Bounds.Top);
    }

    private static int FindSelectedRow(OcrFrame frame, OcrTextLine[] rows)
    {
        using var stream = new MemoryStream(frame.Image);
        using var bitmap = new Bitmap(stream);
        // Recent chats are added at the top. Numbering equal titles from the bottom keeps prior test IDs stable.
        var scores = rows.Select((row, index) => (index, score: HighlightContrast(bitmap, row)))
            .OrderByDescending(item => item.score).ToArray();
        return scores[0].score >= 5 && scores[0].score - scores[1].score >= 2 ? scores[0].index : -1;
    }

    private static double HighlightContrast(Bitmap bitmap, OcrTextLine row)
    {
        var y = (int)(row.Bounds.Top + row.Bounds.Height / 2);
        var offset = Math.Max(13, (int)(row.Bounds.Height * 1.2));
        if (y < offset || y + offset >= bitmap.Height)
        {
            return 0;
        }

        var samples = new[] { .176, .196, .216, .234 }
            .Select(fraction => (int)(bitmap.Width * fraction))
            .Where(x => x > row.Bounds.Right + 3)
            .Select(x => Math.Max(Math.Abs(Lightness(bitmap.GetPixel(x, y)) - Lightness(bitmap.GetPixel(x, y - offset))),
                Math.Abs(Lightness(bitmap.GetPixel(x, y)) - Lightness(bitmap.GetPixel(x, y + offset)))))
            .OrderBy(delta => delta).ToArray();
        return samples.Length == 0 ? 0 : samples[samples.Length / 2];
    }

    private static double Lightness(Color color) => (color.R + color.G + color.B) / 3.0;

    private static bool IsNamed(OcrTextLine line, params string[] names) =>
        names.Contains(Regex.Replace(line.Text, @"\s+", string.Empty), StringComparer.OrdinalIgnoreCase);

    private static bool IsTestMessage(OcrTextLine line) =>
        RegistrationPageDetection.IsTestMessage(line.Text.Replace("堂", "常", StringComparison.Ordinal).Replace('》', '，'));

    private static bool IsReply(OcrTextLine line)
    {
        var text = Regex.Replace(line.Text, @"\s+", string.Empty);
        return !IsTestMessage(line) &&
            Regex.IsMatch(text, @"(?:[\p{IsCJKUnifiedIdeographs}]{2,}|[a-zA-Z]{3,})") &&
            !Regex.IsMatch(text,
                @"^(?:正在|思考|已思考|重连|重新连接|重试|错误|等待|停止|取消|连接|无法|随心输入|试用|开始使用|请求批准|选择项目|获取|处理中|retry|think|work|stop|cancel|error|reconnect|request|waiting|tryagain|askanything|typeanything|chooseproject)",
                RegexOptions.IgnoreCase);
    }
}

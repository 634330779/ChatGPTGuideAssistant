namespace ChatGPTGuideAssistant.GuideCore;

public sealed class ConnectionTest
{
    public const string Message = "你好，能正常工作吗";
    public const int RequiredConversations = 3;
    public const int RequiredReconnectAttempts = 5;

    private readonly HashSet<string> _existingConversations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Attempt> _attempts = new(StringComparer.Ordinal);
    private bool _hasBaseline;
    private ConversationSource _source;

    public int Count => _attempts.Count;
    public bool IsReady => _hasBaseline;
    public ConnectionTestStatus Status { get; private set; }

    public void Observe(DetectionSnapshot snapshot)
    {
        if (!snapshot.ChatGptForeground || snapshot.ChatGptPage != ChatGptPageState.Home ||
            !snapshot.ConversationListObserved || Status != ConnectionTestStatus.Waiting)
        {
            return;
        }

        if (!_hasBaseline)
        {
            _existingConversations.UnionWith(snapshot.VisibleConversationIds);
            _hasBaseline = true;
            _source = snapshot.ConversationSource;
            return;
        }

        var observation = snapshot.TestConversation;
        if (snapshot.ConversationSource != _source || observation is null || !observation.HasTestMessage ||
            string.IsNullOrWhiteSpace(observation.ConversationId) ||
            _existingConversations.Contains(observation.ConversationId))
        {
            return;
        }

        if (!_attempts.TryGetValue(observation.ConversationId, out var attempt) &&
            _attempts.Count >= RequiredConversations)
        {
            return;
        }

        // A smaller reported attempt starts a new reconnect sequence for this conversation.
        var reconnectAttempt = observation.ReconnectAttempt > 0
            ? observation.ReconnectAttempt : attempt.ReconnectAttempt;
        var failed = !observation.IsReconnecting && observation.HasConnectionError &&
            reconnectAttempt >= RequiredReconnectAttempts;
        if (!observation.IsReconnecting && !observation.HasConnectionError && !observation.HasReply)
        {
            failed = attempt.Failed;
        }
        _attempts[observation.ConversationId] = new Attempt(reconnectAttempt, failed);
        if (observation.HasReply)
        {
            Status = ConnectionTestStatus.Succeeded;
        }
        else if (_attempts.Count == RequiredConversations && _attempts.Values.All(item => item.Failed))
        {
            Status = ConnectionTestStatus.Failed;
        }
    }

    public void Reset()
    {
        _existingConversations.Clear();
        _attempts.Clear();
        _hasBaseline = false;
        Status = ConnectionTestStatus.Waiting;
    }

    private readonly record struct Attempt(int ReconnectAttempt, bool Failed);
}

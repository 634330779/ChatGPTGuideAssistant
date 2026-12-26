namespace ChatGPTGuideAssistant.GuideCore;

public interface IEnvironmentDetector
{
    Task<DetectionSnapshot> CaptureAsync(CancellationToken cancellationToken = default);
}

using System.Text.Json;

namespace ChatGPTGuideAssistant.GuideCore;

public sealed class ProgressStore
{
    private const int MaxProgressBytes = 16 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;

    public ProgressStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChatGPTGuideAssistant",
            "progress.json");
    }

    public WorkflowProgress? Load(string workflowId)
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            using var stream = File.OpenRead(_filePath);
            if (stream.Length > MaxProgressBytes)
            {
                return null;
            }

            var progress = JsonSerializer.Deserialize<WorkflowProgress>(stream);
            return progress?.WorkflowId == workflowId ? progress : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(WorkflowProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, progress, JsonOptions);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public void Clear()
    {
        try
        {
            File.Delete(_filePath);
        }
        catch (DirectoryNotFoundException)
        {
            // A new profile does not have any progress to clear.
        }
    }
}

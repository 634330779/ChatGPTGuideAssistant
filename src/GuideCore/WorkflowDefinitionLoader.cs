using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatGPTGuideAssistant.GuideCore;

public static class WorkflowDefinitionLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static WorkflowDefinition LoadOrDefault(string path, out bool usedFallback)
    {
        try
        {
            using var stream = File.OpenRead(path);
            usedFallback = false;
            return Read(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            usedFallback = true;
            return CreateDemoDefinition();
        }
    }

    public static WorkflowDefinition CreateDemoDefinition()
    {
        using var stream = typeof(WorkflowDefinitionLoader).Assembly.GetManifestResourceStream("workflow.demo.json")
            ?? throw new InvalidOperationException("The embedded workflow is missing.");
        return Read(stream);
    }

    private static WorkflowDefinition Read(Stream stream)
    {
        var definition = JsonSerializer.Deserialize<WorkflowDefinition>(stream, JsonOptions);
        if (definition is null || string.IsNullOrWhiteSpace(definition.Id) ||
            string.IsNullOrWhiteSpace(definition.Name) || definition.Steps is not { Count: > 0 })
        {
            throw new JsonException("Invalid workflow metadata.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in definition.Steps)
        {
            if (step is null || string.IsNullOrWhiteSpace(step.Id) || !ids.Add(step.Id) ||
                string.IsNullOrWhiteSpace(step.Title) || string.IsNullOrWhiteSpace(step.Instruction) ||
                (step.RequiredSignal == DetectionSignal.None && step.AutoAdvance) ||
                (!step.AutoAdvance && !step.AllowManualConfirmation))
            {
                throw new JsonException("Invalid workflow step.");
            }
        }

        return definition;
    }
}

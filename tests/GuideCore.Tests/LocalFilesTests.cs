using ChatGPTGuideAssistant.GuideCore;
using Xunit;

namespace ChatGPTGuideAssistant.Tests;

public sealed class LocalFilesTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ChatGPTGuideTests-");

    [Fact]
    public void ProgressIsRestoredByIdAndCanBeCleared()
    {
        var definition = WorkflowDefinitionLoader.CreateDemoDefinition();
        var engine = new WorkflowEngine(definition);
        engine.ConfirmCurrentStep();
        var path = Path.Combine(_folder.FullName, "progress.json");
        var store = new ProgressStore(path);
        store.Save(engine.ExportProgress());

        var reopened = new WorkflowEngine(definition, store.Load(definition.Id));
        Assert.Equal(engine.GetView().Step.Id, reopened.GetView().Step.Id);
        Assert.True(reopened.ExportProgress().LastAdvanceWasManual);
        Assert.Null(store.Load("another-flow"));
        Assert.Single(_folder.GetFiles());

        store.Clear();
        Assert.Null(store.Load(definition.Id));
    }

    [Fact]
    public void CorruptProgressIsIgnored()
    {
        var path = Path.Combine(_folder.FullName, "progress.json");
        File.WriteAllText(path, "{");
        Assert.Null(new ProgressStore(path).Load("demo-environment-check"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"id":"test","name":"Test","steps":null}""")]
    [InlineData("""{"id":"test","name":"Test","steps":[{"id":"a","title":"A","instruction":"B","autoAdvance":true}]}""")]
    [InlineData("""{"id":"test","name":"Test","steps":[{"id":"a","title":"A","instruction":"B","requiredSignal":900}]}""")]
    public void InvalidWorkflowFallsBackToTheEmbeddedDemo(string json)
    {
        var path = Path.Combine(_folder.FullName, "workflow.json");
        File.WriteAllText(path, json);
        var definition = WorkflowDefinitionLoader.LoadOrDefault(path, out var usedFallback);
        Assert.True(usedFallback);
        Assert.Equal("demo-environment-check", definition.Id);
    }

    [Fact]
    public void ValidWorkflowLoadsFromDisk()
    {
        var path = Path.Combine(_folder.FullName, "workflow.json");
        File.WriteAllText(path, """{"id":"test","name":"Test","steps":[{"id":"start","title":"A","instruction":"B"}]}""");
        var definition = WorkflowDefinitionLoader.LoadOrDefault(path, out var usedFallback);
        Assert.False(usedFallback);
        Assert.Equal("start", Assert.Single(definition.Steps).Id);
    }

    public void Dispose() => _folder.Delete(recursive: true);
}

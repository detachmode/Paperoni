using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.Ai;
using Paperoni.AlbumProcessing.Processing;
using Paperoni.Contract;
using Reqnroll;
using Xunit.Abstractions;

namespace Paperoni.RealAi.Tests.StepDefinitions;

[Binding]
public class AiIntegrationSteps
{
    private readonly int _albumId = 1;
    private readonly ITestOutputHelper _output;
    private readonly AlbumAiPipeline _pipeline;
    private readonly string _scriptPath;
    private readonly ServiceProvider _services;
    private readonly string _tempDir;
    private string? _answer;

    public AiIntegrationSteps(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(Path.Combine(_tempDir, _albumId.ToString()));

        _scriptPath = Path.Combine(_tempDir, "pipeline.csx");
        File.WriteAllText(_scriptPath, @"will be filled via steps later");

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AlbumProcessing:ScriptFilePath"] = _scriptPath,
                ["AlbumProcessing:TestMode"] = "true",
                ["AlbumProcessing:TestModeOutputPath"] = _tempDir
            })
            .AddLiveAi(_tempDir)
            .Build();

        IServiceCollection serviceCollection = new ServiceCollection();
        serviceCollection
            .AddSingleton<IConfiguration>(config)
            .AddLogging();
        serviceCollection.AddSingleton(new WorkingDirectory { PaperoniWorkingDirectory = _tempDir });
        serviceCollection.AddAiService(config);
        serviceCollection.AddAlbumWorkerServices(config, false);
        _services = serviceCollection.BuildServiceProvider();
        _pipeline = _services.GetRequiredService<AlbumAiPipeline>();
    }

    [When("I ask {string}")]
    public async Task WhenIAsk(string question)
    {
        await WriteScript(question);
        var result = await _pipeline.RunAsync(_albumId, msg =>
        {
            _output.WriteLine(msg);
            return Task.CompletedTask;
        });
        _answer = result.FormattedContent;
    }

    [When("I send two images: a red square and a blue circle")]
    public void WhenISendTwoImages()
    {
        var redImage = File.ReadAllBytes("Images/red.png");
        var blueImage = File.ReadAllBytes("Images/blue.png");

        var albumDir = Path.Combine(_tempDir, _albumId.ToString());
        File.WriteAllBytes(Path.Combine(albumDir, "1.png"), redImage);
        File.WriteAllBytes(Path.Combine(albumDir, "2.png"), blueImage);
    }

    [When("I ask {string} with the images")]
    public async Task WhenIAskWithImages(string question)
    {
        await WriteScript(question);
        var result = await _pipeline.RunAsync(_albumId, msg =>
        {
            _output.WriteLine(msg);
            return Task.CompletedTask;
        });
        _answer = result.FormattedContent;
    }

    [Then("the answer should contain {string}")]
    public void ThenAnswerShouldContain(string expected)
    {
        Assert.NotNull(_answer);
        _output.WriteLine($"AI response: {_answer}");
        Assert.Contains(expected, _answer, StringComparison.OrdinalIgnoreCase);
    }

    [AfterScenario]
    public async Task Cleanup()
    {
        await _services.DisposeAsync();
        Directory.Delete(_tempDir, true);
    }

    private async Task WriteScript(string question)
    {
        var escapedQuestion = question.Replace("\"", "\\\"");
        await File.WriteAllTextAsync(_scriptPath,
            $$"""
              using System.ComponentModel;
              public record AiAnswer(
                [property: Description("Final answer text")] string Answer
              );
              var Schema = typeof(AiAnswer);

              var Prompt = "{{escapedQuestion}}";

              Func<AiAnswer, string> GetFilename = _ => "real-ai-test";
              Func<AiAnswer, string> Format = a => a.Answer;
              """);
    }
}

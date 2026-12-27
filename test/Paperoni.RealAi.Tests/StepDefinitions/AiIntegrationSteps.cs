using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.Ai;
using Paperoni.Ai.Extraction;
using Reqnroll;
using Xunit.Abstractions;

namespace Paperoni.RealAi.Tests.StepDefinitions;

[Binding]
public class AiIntegrationSteps
{
    private readonly IChatClient _chatClient;
    private readonly IDocumentExtractionService _extractionService;
    private readonly List<string> _imagePaths = [];
    private readonly ITestOutputHelper _output;
    private readonly ServiceProvider _services;
    private readonly string _tempDir;
    private string? _answer;

    public AiIntegrationSteps(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempDir);

        var config = new ConfigurationBuilder()
            .AddLiveAi(_tempDir)
            .Build();

        IServiceCollection serviceCollection = new ServiceCollection();
        serviceCollection
            .AddSingleton<IConfiguration>(config)
            .AddLogging();
        serviceCollection.AddAiService(config);
        _services = serviceCollection.BuildServiceProvider();
        _chatClient = _services.GetRequiredService<IChatClient>();
        _extractionService = _services.GetRequiredService<IDocumentExtractionService>();
    }

    [When("I ask {string}")]
    public async Task WhenIAsk(string question)
    {
        var response = await _chatClient.GetResponseAsync(question);
        _answer = response.Text;
    }

    [When("I send two images: a red square and a blue circle")]
    public void WhenISendTwoImages()
    {
        var redPath = Path.Combine(_tempDir, "1.png");
        var bluePath = Path.Combine(_tempDir, "2.png");
        File.Copy("Images/red.png", redPath, true);
        File.Copy("Images/blue.png", bluePath, true);
        _imagePaths.Add(redPath);
        _imagePaths.Add(bluePath);
    }

    [When("I ask {string} with the images")]
    public async Task WhenIAskWithImages(string question)
    {
        var request = new ExtractionRequest(question, typeof(AiAnswer), _imagePaths);
        var outcome = await _extractionService.ExtractAsync(
            request,
            (json, _) => Task.FromResult(
                JsonSerializer.Deserialize<AiAnswer>(json, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("Failed to deserialize AI answer.")),
            progress =>
            {
                _output.WriteLine($"{progress.Phase} (attempt {progress.Attempt}/{progress.MaxRetries})");
                return Task.CompletedTask;
            });
        _answer = outcome.Value.Answer;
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

    private sealed record AiAnswer(
        [property: Description("Final answer text")]
        string Answer);
}

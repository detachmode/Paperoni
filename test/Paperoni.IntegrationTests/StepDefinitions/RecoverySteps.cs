namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class RecoverySteps(DaemonScenario state)
{
    private string _originalScript = null!;

    [Given("the worker will exit while formatting the document")]
    public async Task InterruptAsync()
    {
        // Only the child worker runs this temporary script's formatter.
        _originalScript = await File.ReadAllTextAsync(state.App.Script);
        await File.AppendAllTextAsync(state.App.Script,
            "\nFormat = note => { System.Environment.Exit(73); return string.Empty; };");
    }

    [Given("the worker can format documents again")]
    public Task RestoreAsync() => File.WriteAllTextAsync(state.App.Script, _originalScript);

    [When("I restart Paperoni")]
    public Task RestartAsync() => state.App.RestartAsync();

    [When("I restart Paperoni while the AI request is pending")]
    public async Task RestartDuringProcessingAsync()
    {
        await state.App.WaitUntilAsync(() => Task.FromResult(!state.App.Ai.Requests.IsEmpty), "worker to reach AI");
        await RestartAsync();
    }

    [Then("the album is incomplete and still has its photos")]
    public async Task IncompleteAsync()
    {
        await state.WaitAsync("Incomplete");
        Assert.True(state.Album.GetProperty("hasImages").GetBoolean());
    }
}

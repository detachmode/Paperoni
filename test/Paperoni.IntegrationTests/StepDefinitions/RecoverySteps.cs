namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class RecoverySteps(DaemonScenario state)
{
    [Given("the AI stops responding")]
    public void AiStopsResponding()
    {
        state.App.Ai.HoldReply("Late");
    }

    [Then("processing fails during the {string} step")]
    public async Task FailsDuringStepAsync(string stepName)
    {
        await state.WaitAsync("Failed");
        var steps = state.Album.GetProperty("report").GetProperty("steps").EnumerateArray();
        var step = Assert.Single(steps, entry => entry.GetProperty("id").GetString() == stepName);
        Assert.Equal("failed", step.GetProperty("state").GetString());
    }

    [Then("the retry was not attempted again after timing out")]
    public void RetryNotRepeatedAfterTimeout()
    {
        Assert.Equal(1, state.App.Ai.Requests.Count - state.AiRequestsBeforeAction);
    }

    [When("Paperoni restarts while the AI request is still pending")]
    public async Task RestartWhileAiPendingAsync()
    {
        await state.App.WaitUntilAsync(() => Task.FromResult(!state.App.Ai.Requests.IsEmpty), "worker to reach AI");
        await state.App.RestartAsync();
    }

    [Then("the document is marked as incomplete")]
    public Task DocumentMarkedIncompleteAsync()
    {
        return state.WaitAsync("Incomplete");
    }

    [Then("the uploaded photos are still preserved")]
    public void UploadedPhotosPreserved()
    {
        Assert.True(state.Album.GetProperty("hasImages").GetBoolean());
    }
}

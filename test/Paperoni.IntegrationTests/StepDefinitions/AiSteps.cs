namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class AiSteps(DaemonScenario state)
{
    private TaskCompletionSource? _release;
    private FakeAiServer Ai => state.App.Ai;

    [Given("the AI will name the document {string}")]
    public void Reply(string title) => Ai.Reply(title);

    [Given("the AI will return invalid JSON")]
    public void Malformed() => Ai.ReplyRaw("invalid-output");

    [Given("the AI stops responding")]
    public void Timeout() => Delay("Late");

    [Given("the AI will delay the document {string}")]
    public void Delay(string title) => _release = Ai.HoldReply(title);

    [When("the AI finishes responding")]
    public void Release() => _release!.SetResult();

    [Then("the AI received {int} request(s)")]
    public void Count(int count) => Assert.Equal(count, Ai.Requests.Count);

    [Then("only one page reaches the configured AI model")]
    public void PageLimit()
    {
        var request = Assert.Single(Ai.Requests);
        Assert.Equal("local-test", request.GetProperty("model").GetString());
        var parts = request.GetProperty("messages")[0].GetProperty("content").EnumerateArray();
        Assert.Single(parts, part => part.GetProperty("type").GetString() == "image_url");
    }

    [Then("the correction request includes the previous answer and asks for a revision")]
    public void Correction()
    {
        Count(2);
        var messages = Ai.Requests.Last().GetProperty("messages");
        Assert.Contains(messages.EnumerateArray(), message =>
            message.GetProperty("role").GetString() == "assistant" &&
            message.GetProperty("content").ToString().Contains("invalid-output"));
        Assert.Equal("user", messages[messages.GetArrayLength() - 1].GetProperty("role").GetString());
    }
}

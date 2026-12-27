using Microsoft.Extensions.Configuration;

namespace Paperoni.RealAi.Tests;

internal static class LiveAiConfiguration
{
    public static IConfigurationBuilder AddLiveAi(this IConfigurationBuilder builder, string workingDirectory)
    {
        var endpoint = Environment.GetEnvironmentVariable("AI_ENDPOINT");
        return builder.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PaperoniWorkingDirectory"] = workingDirectory,
            ["Ai:Endpoint"] = endpoint ?? "http://localhost:2276",
            ["Ai:Model"] = Environment.GetEnvironmentVariable("AI_MODEL") ?? "qwen-3.6-35b-a3b-q4",
            ["Ai:ApiKey"] = endpoint is null ? null : Environment.GetEnvironmentVariable("AI_API_KEY")
        });
    }
}

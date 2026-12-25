using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Paperoni.ImageProcessing;

namespace Paperoni.Tests;

public sealed class NeuralWattCropTests
{
    [Theory]
    [InlineData("0.15", 200)]
    [InlineData("0.95", 422)]
    [InlineData("1.12", 502)]
    [InlineData(null, 502)]
    public async Task ValidatesNormalizedCornerDecisions(string? topLeftX, int status)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ai:Endpoint"] = "https://api.neuralwatt.com/v1",
            ["Ai:ApiKey"] = "test"
        }).Build();
        using var client = new HttpClient(new DecisionHandler(topLeftX));
        var detector = new NeuralWattCrop(config, client);
        var result = await detector.DecideAsync(new("data:image/jpeg;base64,/9j/2Q=="), CancellationToken.None);
        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        if (status == 200)
        {
            var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
            var corners = JsonSerializer.SerializeToElement(value).GetProperty("corners").Deserialize<CropPoint[]>();
            Assert.NotNull(corners);
            Assert.Equal([new CropPoint(.15, .12), new(.87, .12), new(.92, 1), new(0, .96)], corners);
        }
    }

    private sealed class DecisionHandler(string? topLeftX) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.neuralwatt.com/v1/systemone", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer test", request.Headers.Authorization?.ToString());
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            Assert.Single(body.GetProperty("images").EnumerateArray());
            var questions = body.GetProperty("questions");
            Assert.Equal(8, questions.EnumerateObject().Count());
            Assert.Equal("15%", questions.GetProperty("topLeftX").GetProperty("criteria").GetProperty("0.15").GetString());
            var answers = new
            {
                topLeftX = new { choice = topLeftX }, topLeftY = new { choice = "0.12" },
                topRightX = new { choice = "0.87" }, topRightY = new { choice = "0.12" },
                bottomRightX = new { choice = "0.92" }, bottomRightY = new { choice = "1.00" },
                bottomLeftX = new { choice = "0.00" }, bottomLeftY = new { choice = "0.96" }
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { answers }) };
        }
    }
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.Ai;
using Paperoni.ImageProcessing;

namespace Paperoni.Web.Features.Configuration;

internal sealed class ConfigurationEndpoints(
    IConfiguration configuration,
    AiSettings? ai = null,
    ImageProcessingOptions? imageProcessing = null)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/config", () => Results.Ok(new
        {
            aiMaxPages = ai?.MaxPages ?? configuration.GetValue("Ai:MaxPages", 6),
            summaryModel = string.IsNullOrWhiteSpace(configuration["Ai:Model"]) ? null : configuration["Ai:Model"],
            chatModel = string.IsNullOrWhiteSpace(configuration["Ai:ChatModel"])
                ? (string.IsNullOrWhiteSpace(configuration["Ai:Model"]) ? null : configuration["Ai:Model"])
                : configuration["Ai:ChatModel"],
            correctionMode = ResolveCorrectionMode().ToString()
        }));
    }

    private ImageCorrectionMode ResolveCorrectionMode()
    {
        if (imageProcessing is not null)
        {
            return imageProcessing.CorrectionMode;
        }

        return Enum.TryParse<ImageCorrectionMode>(
            configuration["ImageProcessing:CorrectionMode"], ignoreCase: true, out var mode)
            ? mode
            : ImageCorrectionMode.AutoLevels;
    }
}

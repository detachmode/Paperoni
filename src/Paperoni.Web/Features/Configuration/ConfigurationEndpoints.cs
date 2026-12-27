using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.Ai;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.Web.Features.Configuration;

internal sealed class ConfigurationEndpoints(
    AiSettings ai,
    ImageProcessingOptions imageProcessing)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/config",
            () => Results.Ok(new
            {
                aiMaxPages = ai.MaxPages,
                summaryModel = ai.EffectiveModel,
                chatModel = ai.EffectiveChatModel,
                correctionMode = imageProcessing.CorrectionMode.ToString(),
                version = VersionInfo.Version,
                commitSha = VersionInfo.CommitSha
            }));
    }
}

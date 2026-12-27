using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.Ai;
using Paperoni.Contract;

namespace Paperoni.Web.Features.Configuration;

internal sealed class ConfigurationEndpoints(AiSettings ai)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/config",
            () => Results.Ok(new
            {
                aiMaxPages = ai.MaxPages,
                summaryModel = ai.EffectiveModel,
                chatModel = ai.EffectiveChatModel,
                version = VersionInfo.Version,
                commitSha = VersionInfo.CommitSha
            }));
    }
}

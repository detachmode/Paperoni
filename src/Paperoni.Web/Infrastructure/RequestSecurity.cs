using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Paperoni.Web.Infrastructure;

internal static class RequestSecurity
{
    public static void UseRequestSecurity(this WebApplication app, IPAddress? address, IConfiguration configuration)
    {
        var allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "localhost", "127.0.0.1" };
        if (address is not null && !address.Equals(IPAddress.Any))
        {
            allowedHosts.Add(address.ToString());
        }
        if (configuration["Web:AllowedHosts"] is { } hosts)
        {
            allowedHosts.UnionWith(hosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var headers = context.Response.Headers;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' blob:; frame-ancestors 'self'; base-uri 'none'; form-action 'self'";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            if (!allowedHosts.Contains(request.Host.Host) ||
                ((HttpMethods.IsPost(request.Method) || HttpMethods.IsDelete(request.Method)) &&
                 request.Headers["X-Paperoni"] != "1"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        });
    }
}

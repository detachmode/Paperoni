using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Paperoni.Web.Infrastructure;

internal static class RequestSecurity
{
    public static void UseRequestSecurity(this WebApplication app, IPAddress? address, WebSettings settings)
    {
        var allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            SecurityHeaders.Localhost, SecurityHeaders.LoopbackV4, SecurityHeaders.LoopbackV6
        };
        if (address is not null && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any))
        {
            allowedHosts.Add(address.ToString());
        }

        if (!string.IsNullOrWhiteSpace(settings.AllowedHosts))
        {
            allowedHosts.UnionWith(settings.AllowedHosts.Split(';',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var headers = context.Response.Headers;
            headers.CacheControl = SecurityHeaders.NoStoreValue;
            headers.XContentTypeOptions = SecurityHeaders.NoSniffValue;
            headers.ContentSecurityPolicy = SecurityHeaders.ContentSecurityPolicyValue;
            headers[SecurityHeaders.CrossOriginResourcePolicyHeader] = SecurityHeaders.SameOriginValue;
            if (HttpMethods.IsGet(request.Method) && request.Path == "/metrics")
            {
                await next(context);
                return;
            }

            if (!allowedHosts.Contains(request.Host.Host) ||
                ((HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method) ||
                  HttpMethods.IsDelete(request.Method)) &&
                 request.Headers[SecurityHeaders.PaperoniHeaderName] != SecurityHeaders.PaperoniHeaderValue))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        });
    }
}

using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.OAuth.Challenges;

/// <summary>
/// Completes the <c>WWW-Authenticate</c> challenges on the MCP endpoint.
/// </summary>
/// <remarks>
/// The MCP authentication handler writes <c>resource_metadata</c> on a 401 but no
/// <c>scope</c>, and nothing emits the <c>insufficient_scope</c> error on a 403.
/// Both matter to a client: the scope list tells it what to ask for, and
/// <c>insufficient_scope</c> is the signal to run a step-up authorization instead
/// of giving up. The header is rewritten from <see cref="HttpResponse.OnStarting"/>
/// so it runs after the authentication handler has had its say.
/// </remarks>
public sealed class BearerChallengeMiddleware {
    private readonly RequestDelegate _next;
    private readonly McpOptions _options;

    public BearerChallengeMiddleware(RequestDelegate next, IOptions<McpOptions> options) {
        _next = next;
        _options = options.Value;
    }

    public Task InvokeAsync(HttpContext context) {
        // The MCP endpoint is the root of the path base; every other route here is a page, an
        // OAuth endpoint or a link, and answers its own way.
        if (!IsMcpEndpoint(context.Request.Path)) {
            return _next(context);
        }

        context.Response.OnStarting(static state => {
            var (response, options) = ((HttpResponse, McpOptions))state;

            // From configuration, not from the request: the RFC 9728 URL inserts the well-known
            // segment before the path base (/.well-known/oauth-protected-resource/mcp), which
            // the handler's own default (path base first) gets wrong for a server below the root.
            var resourceMetadata = options.ResourceMetadataUrl;
            var scopes = string.Join(' ', OAuthConfiguration.AllScopes);

            switch (response.StatusCode) {
                case StatusCodes.Status401Unauthorized:
                    response.Headers.WWWAuthenticate =
                        $"Bearer resource_metadata=\"{resourceMetadata}\", scope=\"{scopes}\"";
                    break;

                case StatusCodes.Status403Forbidden:
                    response.Headers.WWWAuthenticate =
                        "Bearer error=\"insufficient_scope\", "
                        + "error_description=\"The access token is missing a scope required for this request.\", "
                        + $"scope=\"{scopes}\", resource_metadata=\"{resourceMetadata}\"";
                    break;
            }
            return Task.CompletedTask;
        }, (context.Response, _options));

        return _next(context);
    }

    /// <summary>The MCP endpoint, as the path looks after the path base has been split off.</summary>
    internal static bool IsMcpEndpoint(PathString path) => !path.HasValue || path.Value == "/";
}

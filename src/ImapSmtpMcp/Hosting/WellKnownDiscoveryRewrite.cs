namespace ImapSmtpMcp.Hosting;

/// <summary>
/// Serves the authorization-server metadata at the URLs a client derives from an issuer with a
/// path, e.g. <c>https://host/mcp</c>.
/// </summary>
/// <remarks>
/// RFC 8414 inserts the well-known segment between host and path
/// (<c>/.well-known/oauth-authorization-server/mcp</c>), and MCP clients also try the OpenID
/// form the same way (<c>/.well-known/openid-configuration/mcp</c>). OpenIddict answers only
/// below its own base (<c>/mcp/.well-known/openid-configuration</c>, the third form clients
/// try), so these two are mapped onto that before the path base is split off. A reverse proxy in front of this host must route
/// these paths here as well when the host shares its host name with other applications.
/// <para>
/// The protected-resource metadata needs no mapping: the MCP authentication handler serves
/// <c>/.well-known/oauth-protected-resource/mcp</c> itself.
/// </para>
/// </remarks>
public static class WellKnownDiscoveryRewrite {
    /// <summary>Where OpenIddict serves its configuration document, below the path base.</summary>
    public const string ConfigurationPath = "/.well-known/openid-configuration";

    private static readonly string[] InsertedForms = [
        "/.well-known/oauth-authorization-server",
        "/.well-known/openid-configuration",
    ];

    public static IApplicationBuilder UseWellKnownDiscoveryRewrite(this IApplicationBuilder app, string pathBase) {
        if (string.IsNullOrEmpty(pathBase)) {
            // At the root both forms are already the plain well-known URLs.
            return app;
        }
        return app.Use((context, next) => {
            if (TryRewrite(context.Request.Path, pathBase, out var newPath)) {
                context.Request.Path = newPath;
            }
            return next(context);
        });
    }

    /// <summary>
    /// The path the request should continue with, below the path base, so that the path-base
    /// middleware after this one splits it off as usual.
    /// </summary>
    public static bool TryRewrite(PathString path, string pathBase, out PathString rewritten) {
        foreach (var form in InsertedForms) {
            if (path.Equals(form + pathBase, StringComparison.OrdinalIgnoreCase)
                || path.Equals(form + pathBase + "/", StringComparison.OrdinalIgnoreCase)) {
                rewritten = new PathString(pathBase + ConfigurationPath);
                return true;
            }
        }
        rewritten = path;
        return false;
    }
}

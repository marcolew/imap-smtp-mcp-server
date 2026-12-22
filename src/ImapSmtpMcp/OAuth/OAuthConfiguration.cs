using System.Security.Cryptography.X509Certificates;
using ImapSmtpMcp.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace ImapSmtpMcp.OAuth;

public static class OAuthConfiguration {
    /// <summary>Search and read messages, list folders, download attachments.</summary>
    public const string ReadScope = "mail:read";

    /// <summary>Change the mailbox: flags, moving, trash, folders and drafts. Never sends.</summary>
    public const string WriteScope = "mail:write";

    /// <summary>Send mail, reply and forward.</summary>
    public const string SendScope = "mail:send";

    public static readonly string[] AllScopes = [ReadScope, WriteScope, SendScope];

    /// <summary>
    /// Policy for the pages that follow the sign-in form (consent, signed-in): a signed-in cookie
    /// user, no scope. A bare <c>[Authorize]</c> would fall back to the default policy, which
    /// demands a token scope a sign-in cookie never carries.
    /// </summary>
    public const string InteractiveUserPolicy = "interactive-user";

    /// <summary>
    /// The resource identifiers accepted in RFC 8707 <c>resource</c> parameters: the canonical
    /// one, and the same with a trailing slash, which some clients send.
    /// </summary>
    public static string[] AcceptedResources(McpOptions mcp) =>
        [mcp.ResourceIdentifier, mcp.ResourceIdentifier + "/"];

    public static IServiceCollection AddMailOAuthServer(
        this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment) {

        services.Configure<OAuthOptions>(configuration.GetSection(OAuthOptions.SectionName));

        var oauth = configuration.GetSection(OAuthOptions.SectionName).Get<OAuthOptions>() ?? new OAuthOptions();
        var mcp = configuration.GetSection(McpOptions.SectionName).Get<McpOptions>() ?? new McpOptions();
        var storage = configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();

        services.AddDbContextFactory<AppDbContext>(options => {
            options.UseSqlite($"Data Source={storage.DatabasePath}");
            options.UseOpenIddict();
        });
        services.AddSingleton<AppDbInitializer>();

        // Sign-in cookies and antiforgery tokens are protected with this key ring; in the database,
        // so a restart does not sign the user out of a half-finished authorization.
        services.AddDataProtection()
            .SetApplicationName("ImapSmtpMcp")
            .PersistKeysToDbContext<AppDbContext>();

        services.AddOpenIddict()
            .AddCore(options => options
                .UseEntityFrameworkCore()
                .UseDbContext<AppDbContext>())

            .AddServer(options => {
                // The issuer must be the externally reachable URL, path included: clients compare it
                // with the one they discovered. Relative endpoint URIs resolve under it.
                options.SetIssuer(mcp.ResourceIdentifier);

                options.SetAuthorizationEndpointUris("connect/authorize")
                       .SetTokenEndpointUris("connect/token")
                       .SetRevocationEndpointUris("connect/revoke")
                       .SetIntrospectionEndpointUris("connect/introspect")
                       .SetUserInfoEndpointUris("connect/userinfo")
                       .SetEndSessionEndpointUris("connect/logout");

                // Authorization code with PKCE only: no implicit flow, no password grant.
                options.AllowAuthorizationCodeFlow()
                       .RequireProofKeyForCodeExchange()
                       .AllowRefreshTokenFlow();

                options.RegisterScopes([.. AllScopes, OpenIddictConstants.Scopes.OfflineAccess]);

                // MCP clients send RFC 8707 'resource' naming this server; an unregistered one is
                // rejected as invalid_target.
                options.RegisterResources(AcceptedResources(mcp));

                options.SetAccessTokenLifetime(TimeSpan.FromMinutes(oauth.AccessTokenLifetimeMinutes))
                       .SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(oauth.AuthorizationCodeLifetimeMinutes))
                       .SetRefreshTokenLifetime(TimeSpan.FromDays(oauth.RefreshTokenLifetimeDays));

                var certificates = oauth.Certificates;
                options.AddSigningCertificate(TokenCertificates.LoadOrCreate(
                    certificates.SigningPfxPath, certificates.SigningPfxPassword, storage.FullDataDirectory,
                    "token-signing", X509KeyUsageFlags.DigitalSignature));
                options.AddEncryptionCertificate(TokenCertificates.LoadOrCreate(
                    certificates.EncryptionPfxPath, certificates.EncryptionPfxPassword, storage.FullDataDirectory,
                    "token-encryption", X509KeyUsageFlags.KeyEncipherment));

                AdvertisePublicClientSupport(options, oauth.DynamicClientRegistration.Enabled, mcp);

                var aspNetCore = options.UseAspNetCore()
                       .EnableAuthorizationEndpointPassthrough()
                       .EnableTokenEndpointPassthrough()
                       .EnableUserInfoEndpointPassthrough()
                       .EnableEndSessionEndpointPassthrough()
                       .EnableStatusCodePagesIntegration();

                if (environment.IsDevelopment() || mcp.ResourceIdentifier.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        && new Uri(mcp.ResourceIdentifier).IsLoopback) {
                    // OpenIddict refuses plain HTTP, which is right behind a TLS-terminating proxy
                    // (the forwarded headers say https). Locally there is no proxy.
                    aspNetCore.DisableTransportSecurityRequirement();
                }
            })

            .AddValidation(options => {
                options.UseLocalServer();
                options.UseAspNetCore();
                // Reject tokens that were not issued for this server.
                options.AddAudiences(mcp.ResourceIdentifier);
            });

        return services;
    }

    /// <summary>
    /// Corrects the published metadata for public clients: lists <c>none</c> as a token endpoint
    /// authentication method (its absence says public clients are not supported), drops
    /// <c>plain</c> PKCE (OAuth 2.1 requires S256) and advertises the registration endpoint,
    /// which OpenIddict does not implement itself.
    /// </summary>
    private static void AdvertisePublicClientSupport(OpenIddictServerBuilder options, bool registrationEnabled, McpOptions mcp) =>
        options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(builder =>
            builder
                .SetOrder(int.MaxValue)
                .UseInlineHandler(context => {
                    context.TokenEndpointAuthenticationMethods.Add(OpenIddictConstants.ClientAuthenticationMethods.None);
                    context.CodeChallengeMethods.Remove(OpenIddictConstants.CodeChallengeMethods.Plain);
                    if (registrationEnabled) {
                        context.Metadata["registration_endpoint"] = mcp.Link("connect/register");
                    }
                    return default;
                }));
}

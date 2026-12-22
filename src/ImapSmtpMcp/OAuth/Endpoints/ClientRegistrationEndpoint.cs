using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace ImapSmtpMcp.OAuth.Endpoints;

/// <summary>
/// RFC 7591 dynamic client registration.
/// </summary>
/// <remarks>
/// OpenIddict has no built-in registration endpoint, so this is a plain handler
/// over its application manager.
///
/// Registration is open by default, which is deliberate rather than careless:
/// creating a client grants nothing. Obtaining a token still requires the
/// password of the local account (subject to lockout), an explicit consent click naming
/// the client, a redirect URI on the allowlist, and PKCE. What is left is the
/// risk of junk rows, which the rate limit bounds. Set
/// <c>RequireInitialAccessToken</c> to close it entirely, at the cost of
/// one-click onboarding.
/// </remarks>
public static class ClientRegistrationEndpoint {
    /// <summary>Registration attempts per client IP, keyed by the hour they fall in.</summary>
    private static readonly ConcurrentDictionary<(string Ip, long Hour), int> Attempts = new();

    public static IEndpointRouteBuilder MapClientRegistration(this IEndpointRouteBuilder endpoints) {
        endpoints.MapPost("/connect/register", HandleAsync)
            .AllowAnonymous()
            .WithName("ClientRegistration");
        return endpoints;
    }

    private static async Task<IResult> HandleAsync(
        HttpContext context,
        IOpenIddictApplicationManager applications,
        IOptions<OAuthOptions> oauthOptions,
        IOptions<McpOptions> mcpOptions,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken) {

        var logger = loggerFactory.CreateLogger(typeof(ClientRegistrationEndpoint).FullName!);
        var options = oauthOptions.Value.DynamicClientRegistration;

        if (!options.Enabled) {
            return Error("access_denied", "Dynamic client registration is disabled on this server.",
                StatusCodes.Status403Forbidden);
        }

        if (options.RequireInitialAccessToken) {
            var presented = context.Request.Headers.Authorization.ToString();
            var expected = $"Bearer {options.InitialAccessToken}";
            if (string.IsNullOrWhiteSpace(options.InitialAccessToken)
                || !CryptographicEquals(presented, expected)) {
                return Error("invalid_token", "A valid initial access token is required to register.",
                    StatusCodes.Status401Unauthorized);
            }
        }

        if (!WithinRateLimit(context, options.RequestsPerHourPerIp)) {
            logger.LogWarning("Client registration rate limit reached for {Ip}.",
                context.Connection.RemoteIpAddress);
            return Error("temporarily_unavailable", "Too many registration attempts. Try again later.",
                StatusCodes.Status429TooManyRequests);
        }

        ClientRegistrationRequest? request;
        try {
            request = await context.Request.ReadFromJsonAsync<ClientRegistrationRequest>(cancellationToken);
        }
        catch (JsonException ex) {
            return Error("invalid_client_metadata", $"The registration request is not valid JSON: {ex.Message}");
        }
        if (request is null) {
            return Error("invalid_client_metadata", "The registration request body is missing.");
        }
        if (request.RedirectUris is null || request.RedirectUris.Count == 0) {
            return Error("invalid_redirect_uri", "At least one redirect_uri is required.");
        }

        var allowedHosts = options.ParsedAllowedHosts.ToArray();
        var redirectUris = new List<Uri>();
        foreach (var raw in request.RedirectUris) {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) {
                return Error("invalid_redirect_uri", $"'{raw}' is not an absolute URI.");
            }
            var rejection = RedirectUriPolicy.Reject(uri, allowedHosts);
            if (rejection is not null) {
                logger.LogInformation("Rejected a client registration for redirect URI {Uri}.", uri);
                return Error("invalid_redirect_uri", rejection);
            }
            redirectUris.Add(RedirectUriPolicy.Normalize(uri));
        }

        var clientId = $"dcr-{Guid.NewGuid():N}";
        var descriptor = new OpenIddictApplicationDescriptor {
            ClientId = clientId,
            DisplayName = string.IsNullOrWhiteSpace(request.ClientName) ? clientId : request.ClientName,
            ClientType = ClientTypes.Public,
            // Native, so OpenIddict relaxes the port when matching loopback
            // redirect URIs; without it an ephemeral callback port never matches.
            ApplicationType = ApplicationTypes.Native,
            ConsentType = ConsentTypes.Explicit,
        };

        descriptor.Permissions.UnionWith([
            Permissions.Endpoints.Authorization,
            Permissions.Endpoints.Token,
            Permissions.Endpoints.Revocation,
            Permissions.Endpoints.EndSession,
            Permissions.GrantTypes.AuthorizationCode,
            Permissions.GrantTypes.RefreshToken,
            Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + OpenIddictConstants.Scopes.OfflineAccess,
            Permissions.Prefixes.Scope + OAuthConfiguration.ReadScope,
            Permissions.Prefixes.Scope + OAuthConfiguration.WriteScope,
            Permissions.Prefixes.Scope + OAuthConfiguration.SendScope,
        ]);
        foreach (var resource in OAuthConfiguration.AcceptedResources(mcpOptions.Value)) {
            descriptor.Permissions.Add(Permissions.Prefixes.Resource + resource);
        }
        descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        foreach (var uri in redirectUris) {
            descriptor.RedirectUris.Add(uri);
        }

        await applications.CreateAsync(descriptor, cancellationToken);
        logger.LogInformation(
            "Registered client {ClientId} ({DisplayName}) for {RedirectUris}.",
            clientId, descriptor.DisplayName, string.Join(", ", redirectUris));

        return Results.Json(new ClientRegistrationResponse {
            ClientId = clientId,
            ClientIdIssuedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ClientName = descriptor.DisplayName,
            // Echo the normalized URIs so the client can see a loopback port was
            // dropped, rather than wondering why its exact string came back changed.
            RedirectUris = [.. redirectUris.Select(u => u.ToString())],
            GrantTypes = ["authorization_code", "refresh_token"],
            ResponseTypes = ["code"],
            TokenEndpointAuthMethod = "none",
            ApplicationType = "native",
            Scope = string.Join(" ", OAuthConfiguration.AllScopes.Append(OpenIddictConstants.Scopes.OfflineAccess)),
        }, statusCode: StatusCodes.Status201Created);
    }

    private static bool WithinRateLimit(HttpContext context, int perHour) {
        if (perHour <= 0) {
            return true;
        }
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var hour = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600;

        // Drop counters from previous hours so the dictionary cannot grow forever.
        foreach (var key in Attempts.Keys.Where(k => k.Hour < hour)) {
            Attempts.TryRemove(key, out _);
        }
        return Attempts.AddOrUpdate((ip, hour), 1, (_, count) => count + 1) <= perHour;
    }

    /// <summary>Length-independent comparison, so the token cannot be guessed by timing.</summary>
    private static bool CryptographicEquals(string left, string right) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(left.PadRight(right.Length)),
            System.Text.Encoding.UTF8.GetBytes(right.PadRight(left.Length)));

    private static IResult Error(string error, string description, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new { error, error_description = description }, statusCode: status);

    private sealed class ClientRegistrationRequest {
        [JsonPropertyName("client_name")] public string? ClientName { get; set; }
        [JsonPropertyName("redirect_uris")] public List<string>? RedirectUris { get; set; }
        [JsonPropertyName("grant_types")] public List<string>? GrantTypes { get; set; }
        [JsonPropertyName("response_types")] public List<string>? ResponseTypes { get; set; }
        [JsonPropertyName("token_endpoint_auth_method")] public string? TokenEndpointAuthMethod { get; set; }
        [JsonPropertyName("application_type")] public string? ApplicationType { get; set; }
        [JsonPropertyName("scope")] public string? Scope { get; set; }
    }

    private sealed class ClientRegistrationResponse {
        [JsonPropertyName("client_id")] public string ClientId { get; set; } = "";
        [JsonPropertyName("client_id_issued_at")] public long ClientIdIssuedAt { get; set; }
        [JsonPropertyName("client_name")] public string ClientName { get; set; } = "";
        [JsonPropertyName("redirect_uris")] public string[] RedirectUris { get; set; } = [];
        [JsonPropertyName("grant_types")] public string[] GrantTypes { get; set; } = [];
        [JsonPropertyName("response_types")] public string[] ResponseTypes { get; set; } = [];
        [JsonPropertyName("token_endpoint_auth_method")] public string TokenEndpointAuthMethod { get; set; } = "";
        [JsonPropertyName("application_type")] public string ApplicationType { get; set; } = "";
        [JsonPropertyName("scope")] public string Scope { get; set; } = "";
    }
}

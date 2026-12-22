using System.Security.Claims;
using ImapSmtpMcp.Accounts;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace ImapSmtpMcp.OAuth.Endpoints;

/// <summary>
/// The OAuth 2.1 authorization-code endpoints. Sign-in is against the single local account; the
/// token subject is that account's security stamp, so changing the password ends every session.
/// </summary>
[ApiController]
public sealed class AuthorizationController : ControllerBase {
    private readonly IOpenIddictApplicationManager _applications;
    private readonly IOpenIddictAuthorizationManager _authorizations;
    private readonly LocalAccountService _accounts;
    private readonly McpOptions _mcpOptions;
    private readonly ILogger<AuthorizationController> _logger;

    public AuthorizationController(
        IOpenIddictApplicationManager applications,
        IOpenIddictAuthorizationManager authorizations,
        LocalAccountService accounts,
        IOptions<McpOptions> mcpOptions,
        ILogger<AuthorizationController> logger) {
        _applications = applications;
        _authorizations = authorizations;
        _accounts = accounts;
        _mcpOptions = mcpOptions.Value;
        _logger = logger;
    }

    // ── Authorization endpoint ────────────────────────────────────────────────

    [HttpGet("connect/authorize"), HttpPost("connect/authorize"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> Authorize() {
        var request = HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request could not be retrieved.");

        var result = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var account = result.Succeeded
            ? await _accounts.FindBySubjectAsync(result.Principal!.FindFirstValue(ClaimTypes.NameIdentifier) ?? "")
            : null;
        if (account is null) {
            // Redirect explicitly: a challenge here comes out of OpenIddict as a 401 with a
            // Location header, which a browser does not follow.
            return Redirect($"{Request.PathBase}/Account/Login?returnUrl={Uri.EscapeDataString(CurrentRequestUrl())}");
        }

        var application = await _applications.FindByClientIdAsync(request.ClientId!)
            ?? throw new InvalidOperationException("The calling client application could not be found.");
        var applicationId = (await _applications.GetIdAsync(application))!;
        var subject = account.SecurityStamp.ToString();

        var authorizations = await _authorizations.FindAsync(
            subject: subject,
            client: applicationId,
            status: Statuses.Valid,
            type: AuthorizationTypes.Permanent,
            scopes: request.GetScopes()).ToListAsync();

        // Explicit consent, unless these exact scopes were approved for this client before.
        if (authorizations.Count == 0 && !string.Equals(
                await _applications.GetConsentTypeAsync(application), ConsentTypes.Implicit, StringComparison.Ordinal)) {

            if (request.HasPromptValue(PromptValues.None)) {
                return Forbid(Properties(Errors.ConsentRequired, "Interactive consent is required."),
                    OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
            if (Request.HasFormContentType && Request.Form["submit.Deny"].Count > 0) {
                return Forbid(Properties(Errors.AccessDenied, "The user declined the authorization request."),
                    OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }
            var consented = Request.HasFormContentType && Request.Form["submit.Approve"].Count > 0;
            if (!consented) {
                return Redirect($"{Request.PathBase}/Account/Consent?returnUrl={Uri.EscapeDataString(CurrentRequestUrl())}");
            }
        }

        var identity = CreateIdentity(account, request.GetScopes());

        var authorization = authorizations.LastOrDefault()
            ?? await _authorizations.CreateAsync(
                identity: identity,
                subject: subject,
                client: applicationId,
                type: AuthorizationTypes.Permanent,
                scopes: identity.GetScopes());

        identity.SetAuthorizationId(await _authorizations.GetIdAsync(authorization));
        _logger.LogInformation("Authorized client {ClientId} for {Scopes}.", request.ClientId, string.Join(' ', identity.GetScopes()));

        return SignIn(new ClaimsPrincipal(identity), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // ── Token endpoint ────────────────────────────────────────────────────────

    [HttpPost("connect/token"), IgnoreAntiforgeryToken, Produces("application/json")]
    public async Task<IActionResult> Exchange() {
        var request = HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request could not be retrieved.");

        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType()) {
            throw new InvalidOperationException($"The grant type '{request.GrantType}' is not supported.");
        }

        var result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var subject = result.Principal?.GetClaim(Claims.Subject);

        // Checked on every exchange: a refresh token outlives a password change or an account
        // reset, and must stop working then rather than at its natural expiry.
        var account = string.IsNullOrEmpty(subject) ? null : await _accounts.FindBySubjectAsync(subject);
        if (account is null) {
            return Forbid(Properties(Errors.InvalidGrant, "The authorization is no longer valid. Sign in again."),
                OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        var identity = CreateIdentity(account, result.Principal!.GetScopes());
        identity.SetAuthorizationId(result.Principal!.GetAuthorizationId());
        return SignIn(new ClaimsPrincipal(identity), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // ── User info ─────────────────────────────────────────────────────────────

    [Microsoft.AspNetCore.Authorization.Authorize(AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)]
    [HttpGet("connect/userinfo"), HttpPost("connect/userinfo"), Produces("application/json")]
    public async Task<IActionResult> UserInfo() {
        var subject = User.GetClaim(Claims.Subject);
        var account = subject is null ? null : await _accounts.FindBySubjectAsync(subject);
        if (account is null) {
            return Challenge(Properties(Errors.InvalidToken, "The authorization is no longer valid."),
                OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        }
        return Ok(new Dictionary<string, object?> {
            [Claims.Subject] = subject,
            [Claims.Name] = account.UserName,
            [Claims.PreferredUsername] = account.UserName,
        });
    }

    // ── Sign out ──────────────────────────────────────────────────────────────

    [HttpGet("connect/logout"), HttpPost("connect/logout"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> Logout() {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return SignOut(
            new AuthenticationProperties { RedirectUri = $"{Request.PathBase}/Account/Login" },
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private ClaimsIdentity CreateIdentity(LocalAccount account, IEnumerable<string> scopes) {
        var identity = new ClaimsIdentity(
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: Claims.Name,
            roleType: Claims.Role);

        identity.SetClaim(Claims.Subject, account.SecurityStamp.ToString())
                .SetClaim(Claims.Name, account.UserName)
                .SetClaim(Claims.PreferredUsername, account.UserName);

        identity.SetScopes(scopes);
        identity.SetResources(_mcpOptions.ResourceIdentifier);
        identity.SetDestinations(claim => claim.Type switch {
            // The name travels in the access token too, for the audit log of tool calls.
            Claims.Name => [Destinations.AccessToken, Destinations.IdentityToken],
            Claims.PreferredUsername => [Destinations.IdentityToken],
            _ => [Destinations.AccessToken],
        });
        return identity;
    }

    /// <summary>
    /// The current authorization request as a local URL, so the sign-in and consent pages can hand
    /// the user back to exactly the request they interrupted.
    /// </summary>
    private string CurrentRequestUrl() =>
        Request.PathBase + Request.Path +
        QueryString.Create(Request.HasFormContentType ? Request.Form : Request.Query);

    private static AuthenticationProperties Properties(string error, string description) =>
        new(new Dictionary<string, string?> {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        });
}

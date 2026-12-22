using Microsoft.AspNetCore.Authorization;

namespace ImapSmtpMcp.OAuth.Scopes;

public sealed record ScopeRequirement(string Scope) : IAuthorizationRequirement;

/// <summary>Checks that a token carries a given scope.</summary>
/// <remarks>
/// A plain <c>RequireClaim</c> cannot do this: scopes may arrive in one space-delimited claim, so
/// comparing its value to "mail:read" fails for a token holding "mail:read mail:send".
/// </remarks>
public sealed class ScopeAuthorizationHandler : AuthorizationHandler<ScopeRequirement> {
    private static readonly string[] ScopeClaimTypes = ["scope", "scp", "oi_scp"];

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ScopeRequirement requirement) {
        var granted = ScopeClaimTypes
            .SelectMany(context.User.FindAll)
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        if (granted.Contains(requirement.Scope, StringComparer.Ordinal)) {
            context.Succeed(requirement);
        }
        return Task.CompletedTask;
    }
}

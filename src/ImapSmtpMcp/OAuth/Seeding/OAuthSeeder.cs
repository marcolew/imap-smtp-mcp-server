using ImapSmtpMcp.Accounts;
using ImapSmtpMcp.Storage;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace ImapSmtpMcp.OAuth.Seeding;

/// <summary>
/// At startup: creates the database, the scopes and any pre-registered clients, applies a
/// configured account, and — while no account exists — logs where and with which token to create
/// one. Idempotent; an existing client is updated so a redirect URI added later takes effect.
/// </summary>
public sealed class OAuthSeeder : IHostedService {
    private readonly IServiceProvider _services;
    private readonly OAuthOptions _options;
    private readonly AccountOptions _accountOptions;
    private readonly McpOptions _mcpOptions;
    private readonly ILogger<OAuthSeeder> _logger;

    public OAuthSeeder(
        IServiceProvider services,
        IOptions<OAuthOptions> options,
        IOptions<AccountOptions> accountOptions,
        IOptions<McpOptions> mcpOptions,
        ILogger<OAuthSeeder> logger) {
        _services = services;
        _options = options.Value;
        _accountOptions = accountOptions.Value;
        _mcpOptions = mcpOptions.Value;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken) {
        await _services.GetRequiredService<AppDbInitializer>().InitializeAsync(cancellationToken);

        using var scope = _services.CreateScope();
        await SeedScopesAsync(scope.ServiceProvider, cancellationToken);
        await SeedClientsAsync(scope.ServiceProvider, cancellationToken);
        await SeedAccountAsync(scope.ServiceProvider, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task SeedAccountAsync(IServiceProvider services, CancellationToken cancellationToken) {
        var accounts = services.GetRequiredService<LocalAccountService>();
        if (_accountOptions.IsConfigured) {
            await accounts.ApplyConfiguredAsync(_accountOptions.UserName!, _accountOptions.Password!, cancellationToken);
            return;
        }
        if (await accounts.ExistsAsync(cancellationToken)) {
            return;
        }
        var token = services.GetRequiredService<SetupToken>();
        // Warning level, so it shows with the default log filters. The token is only printed when
        // it was generated; a configured one is already known to the operator.
        _logger.LogWarning(
            "No account exists yet. Create it at {SetupUrl} with the setup token {SetupToken}.",
            _mcpOptions.Link("Setup"), token.IsGenerated ? token.Value : "(as configured in Account:SetupToken)");
    }

    private static async Task SeedScopesAsync(IServiceProvider services, CancellationToken cancellationToken) {
        var manager = services.GetRequiredService<IOpenIddictScopeManager>();

        await UpsertAsync(OAuthConfiguration.ReadScope, "Read mail",
            "List folders, search and read messages, and download attachments.");
        await UpsertAsync(OAuthConfiguration.WriteScope, "Organise mail and write drafts",
            "Mark messages, move them between folders or to the trash, create folders and save drafts. Never sends.");
        await UpsertAsync(OAuthConfiguration.SendScope, "Send mail",
            "Send new messages, replies and forwards from this mailbox.");

        async Task UpsertAsync(string name, string displayName, string description) {
            var descriptor = new OpenIddictScopeDescriptor { Name = name, DisplayName = displayName, Description = description };
            var existing = await manager.FindByNameAsync(name, cancellationToken);
            if (existing is null) {
                await manager.CreateAsync(descriptor, cancellationToken);
            }
            else {
                await manager.UpdateAsync(existing, descriptor, cancellationToken);
            }
        }
    }

    private async Task SeedClientsAsync(IServiceProvider services, CancellationToken cancellationToken) {
        var manager = services.GetRequiredService<IOpenIddictApplicationManager>();

        foreach (var client in _options.SeededClients.Where(c => !string.IsNullOrWhiteSpace(c.ClientId))) {
            var descriptor = new OpenIddictApplicationDescriptor {
                ClientId = client.ClientId,
                DisplayName = string.IsNullOrWhiteSpace(client.DisplayName) ? client.ClientId : client.DisplayName,
                ClientType = ClientTypes.Public,
                // Native, so OpenIddict relaxes the port when matching loopback redirect URIs.
                ApplicationType = ApplicationTypes.Native,
                // Always show the consent screen: the user should see who asks for what.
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
            ]);
            foreach (var scope in client.Scopes) {
                descriptor.Permissions.Add(Permissions.Prefixes.Scope + scope);
            }
            foreach (var resource in OAuthConfiguration.AcceptedResources(_mcpOptions)) {
                descriptor.Permissions.Add(Permissions.Prefixes.Resource + resource);
            }
            descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);

            foreach (var uri in client.RedirectUris) {
                if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) {
                    descriptor.RedirectUris.Add(parsed);
                }
                else {
                    _logger.LogWarning("Ignoring redirect URI '{Uri}' for client {ClientId}: not an absolute URI.", uri, client.ClientId);
                }
            }

            var existing = await manager.FindByClientIdAsync(client.ClientId, cancellationToken);
            if (existing is null) {
                await manager.CreateAsync(descriptor, cancellationToken);
                _logger.LogInformation("Registered OAuth client {ClientId}.", client.ClientId);
            }
            else {
                await manager.UpdateAsync(existing, descriptor, cancellationToken);
            }
        }
    }
}

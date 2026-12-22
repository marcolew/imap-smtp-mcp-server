using ImapSmtpMcp.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.Accounts;

public sealed record SignInResult(bool Succeeded, LocalAccount? Account, string? Error) {
    public static SignInResult Failed(string error) => new(false, null, error);
}

/// <summary>Creating, checking and resetting the single local account.</summary>
public sealed class LocalAccountService {
    private readonly IDbContextFactory<AppDbContext> _contexts;
    private readonly IPasswordHasher<LocalAccount> _hasher;
    private readonly SignInThrottle _throttle;
    private readonly AccountOptions _options;
    private readonly ILogger<LocalAccountService> _logger;

    public LocalAccountService(
        IDbContextFactory<AppDbContext> contexts,
        IPasswordHasher<LocalAccount> hasher,
        SignInThrottle throttle,
        IOptions<AccountOptions> options,
        ILogger<LocalAccountService> logger) {
        _contexts = contexts;
        _hasher = hasher;
        _throttle = throttle;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<LocalAccount?> GetAsync(CancellationToken cancellationToken = default) {
        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
        return await context.Accounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> ExistsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync(cancellationToken) is not null;

    /// <summary>The account a token subject names, or null when the password has changed since.</summary>
    public async Task<LocalAccount?> FindBySubjectAsync(string subject, CancellationToken cancellationToken = default) {
        if (!Guid.TryParse(subject, out var stamp)) {
            return null;
        }
        var account = await GetAsync(cancellationToken);
        return account?.SecurityStamp == stamp ? account : null;
    }

    /// <summary>A reason the password is not acceptable, or null.</summary>
    public string? ValidatePassword(string? password) {
        if (string.IsNullOrEmpty(password) || password.Length < _options.MinPasswordLength) {
            return $"The password must have at least {_options.MinPasswordLength} characters.";
        }
        return null;
    }

    /// <summary>Creates the account. Fails if one exists: there is only ever one.</summary>
    public async Task<string?> CreateAsync(string userName, string password, CancellationToken cancellationToken = default) {
        userName = userName.Trim();
        if (userName.Length is 0 or > 100) {
            return "Enter a user name (at most 100 characters).";
        }
        if (ValidatePassword(password) is { } problem) {
            return problem;
        }

        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
        if (await context.Accounts.AnyAsync(cancellationToken)) {
            return "The account has already been created.";
        }
        var account = new LocalAccount { UserName = userName };
        account.PasswordHash = _hasher.HashPassword(account, password);
        context.Accounts.Add(account);
        await context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Created the local account {UserName}.", userName);
        return null;
    }

    /// <summary>
    /// Makes the account match configuration: creates it, or updates the user name and password
    /// when they differ. A changed password renews the security stamp, signing every client out.
    /// </summary>
    public async Task ApplyConfiguredAsync(string userName, string password, CancellationToken cancellationToken = default) {
        if (ValidatePassword(password) is { } problem) {
            throw new InvalidOperationException($"Account:Password is not acceptable. {problem}");
        }
        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
        var account = await context.Accounts.SingleOrDefaultAsync(cancellationToken);
        if (account is null) {
            account = new LocalAccount { UserName = userName.Trim() };
            account.PasswordHash = _hasher.HashPassword(account, password);
            context.Accounts.Add(account);
            _logger.LogInformation("Created the local account {UserName} from configuration.", account.UserName);
        }
        else {
            var verified = _hasher.VerifyHashedPassword(account, account.PasswordHash, password);
            if (verified == PasswordVerificationResult.Failed) {
                account.PasswordHash = _hasher.HashPassword(account, password);
                account.SecurityStamp = Guid.NewGuid();
                account.PasswordChangedUtc = DateTime.UtcNow;
                _logger.LogInformation("The configured password changed; every client has to sign in again.");
            }
            else if (verified == PasswordVerificationResult.SuccessRehashNeeded) {
                account.PasswordHash = _hasher.HashPassword(account, password);
            }
            account.UserName = userName.Trim();
        }
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<SignInResult> ValidateCredentialsAsync(
        string? userName, string? password, string clientKey, CancellationToken cancellationToken = default) {

        if (_throttle.IsLockedOut(clientKey)) {
            return SignInResult.Failed("Too many failed sign-ins. Try again later.");
        }

        var account = await GetAsync(cancellationToken);
        // Hash even without an account, so the response time does not tell whether one exists.
        var probe = account ?? new LocalAccount { PasswordHash = _hasher.HashPassword(new LocalAccount(), Guid.NewGuid().ToString()) };
        var result = _hasher.VerifyHashedPassword(probe, probe.PasswordHash, password ?? "");

        var ok = account is not null
            && result != PasswordVerificationResult.Failed
            && string.Equals(account.UserName, userName?.Trim(), StringComparison.OrdinalIgnoreCase);

        if (!ok) {
            _throttle.RecordFailure(clientKey);
            _logger.LogWarning("Failed sign-in from {Client}.", clientKey);
            return SignInResult.Failed("The user name or password is wrong.");
        }

        _throttle.Reset(clientKey);
        if (result == PasswordVerificationResult.SuccessRehashNeeded) {
            await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
            var tracked = await context.Accounts.SingleAsync(cancellationToken);
            tracked.PasswordHash = _hasher.HashPassword(tracked, password!);
            await context.SaveChangesAsync(cancellationToken);
        }
        return new SignInResult(true, account, null);
    }

    /// <summary>
    /// Deletes the account and every token and authorization, so the setup page is offered again.
    /// Registered clients stay; they simply have to be authorized anew.
    /// </summary>
    public async Task ResetAsync(CancellationToken cancellationToken = default) {
        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
        await context.Accounts.ExecuteDeleteAsync(cancellationToken);
        await context.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken>().ExecuteDeleteAsync(cancellationToken);
        await context.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization>().ExecuteDeleteAsync(cancellationToken);
    }
}

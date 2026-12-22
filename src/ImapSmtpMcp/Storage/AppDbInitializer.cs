using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.Storage;

/// <summary>Creates the data directory and the SQLite database on first start.</summary>
/// <remarks>
/// <c>EnsureCreated</c> rather than migrations: the database belongs to this host alone, and its
/// tables change only when OpenIddict does. An upgrade that changes them says so in the release
/// notes; deleting the file starts over (every client then has to sign in again).
/// </remarks>
public sealed class AppDbInitializer {
    private readonly IDbContextFactory<AppDbContext> _contexts;
    private readonly ILogger<AppDbInitializer> _logger;

    private readonly StorageOptions _storage;

    public AppDbInitializer(IDbContextFactory<AppDbContext> contexts, IOptions<StorageOptions> storage, ILogger<AppDbInitializer> logger) {
        _contexts = contexts;
        _storage = storage.Value;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default) {
        Directory.CreateDirectory(_storage.FullDataDirectory);
        await using var context = await _contexts.CreateDbContextAsync(cancellationToken);
        if (await context.Database.EnsureCreatedAsync(cancellationToken)) {
            _logger.LogInformation("Created the database.");
        }
    }
}

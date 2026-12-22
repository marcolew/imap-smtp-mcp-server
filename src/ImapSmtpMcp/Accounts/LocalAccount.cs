namespace ImapSmtpMcp.Accounts;

/// <summary>The one person who may connect MCP clients to the mailbox.</summary>
public sealed class LocalAccount {
    /// <summary>Always <see cref="SingletonId"/>: there is exactly one account or none.</summary>
    public int Id { get; set; } = SingletonId;

    public const int SingletonId = 1;

    public string UserName { get; set; } = "";

    /// <summary>ASP.NET Core Identity's PBKDF2 format (versioned, salted).</summary>
    public string PasswordHash { get; set; } = "";

    /// <summary>
    /// The token subject. Renewed on every password change, which makes the refresh tokens issued
    /// before it worthless: the token endpoint no longer finds their subject.
    /// </summary>
    public Guid SecurityStamp { get; set; } = Guid.NewGuid();

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime PasswordChangedUtc { get; set; } = DateTime.UtcNow;
}

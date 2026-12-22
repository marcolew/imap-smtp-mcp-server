namespace ImapSmtpMcp.Accounts;

/// <summary>The single local account that may authorize MCP clients, bound from "Account".</summary>
public sealed class AccountOptions {
    public const string SectionName = "Account";

    /// <summary>
    /// Optional. With <see cref="UserName"/> and <see cref="Password"/> set, the account is
    /// created (or its password updated) at startup from configuration, and the setup page is
    /// never offered. Leave both empty to create the account once through the setup page.
    /// </summary>
    public string? UserName { get; set; }

    public string? Password { get; set; }

    /// <summary>
    /// The one-time token the setup page asks for. Empty: a random one is generated at startup
    /// and written to the log, which only an operator can read.
    /// </summary>
    public string? SetupToken { get; set; }

    /// <summary>Failed sign-ins (per client IP) before sign-in is refused for <see cref="LockoutMinutes"/>.</summary>
    public int MaxFailedSignIns { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;

    public int MinPasswordLength { get; set; } = 12;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(UserName) && !string.IsNullOrEmpty(Password);
}

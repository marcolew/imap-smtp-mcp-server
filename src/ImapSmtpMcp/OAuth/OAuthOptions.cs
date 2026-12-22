namespace ImapSmtpMcp.OAuth;

/// <summary>Authorization-server configuration, bound from the "OAuth" section.</summary>
public sealed class OAuthOptions {
    public const string SectionName = "OAuth";

    /// <summary>Short by design: an access token is cheap to refresh and expensive to leak.</summary>
    public int AccessTokenLifetimeMinutes { get; set; } = 15;

    public int AuthorizationCodeLifetimeMinutes { get; set; } = 5;

    public int RefreshTokenLifetimeDays { get; set; } = 14;

    public CertificateOptions Certificates { get; set; } = new();

    public List<SeededClient> SeededClients { get; set; } = [];

    public DynamicClientRegistrationOptions DynamicClientRegistration { get; set; } = new();

    public sealed class DynamicClientRegistrationOptions {
        /// <summary>
        /// RFC 7591 registration, which is how most MCP clients connect without a
        /// client id copied in by hand. Registering grants nothing by itself: a token still needs
        /// the account's password, an explicit consent click, an allowlisted redirect and PKCE.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Requires an initial access token on each registration.</summary>
        public bool RequireInitialAccessToken { get; set; }

        public string? InitialAccessToken { get; set; }

        /// <summary>
        /// Hosts a registered redirect URI may point at; a leading dot allows subdomains. This is
        /// the real gate: a client may register freely, but its authorization code only ever goes
        /// to a host on this list.
        /// </summary>
        public string AllowedRedirectUriHosts { get; set; } = "localhost,127.0.0.1,[::1],claude.ai,claude.com";

        public int RequestsPerHourPerIp { get; set; } = 20;

        public IEnumerable<string> ParsedAllowedHosts =>
            AllowedRedirectUriHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public sealed class CertificateOptions {
        /// <summary>
        /// PKCS#12 files with the token signing and encryption keys. Optional: when not set, a
        /// self-signed pair is generated on first start and kept in the data directory, so tokens
        /// survive restarts.
        /// </summary>
        public string? SigningPfxPath { get; set; }
        public string? SigningPfxPassword { get; set; }
        public string? EncryptionPfxPath { get; set; }
        public string? EncryptionPfxPassword { get; set; }
    }

    public sealed class SeededClient {
        public string ClientId { get; set; } = "";
        public string DisplayName { get; set; } = "";

        /// <summary>
        /// Loopback redirect URIs are stored without a port on purpose: native clients pick an
        /// ephemeral callback port per run, and OpenIddict only relaxes the port comparison when
        /// the stored URI has none and the client is registered as native.
        /// </summary>
        public List<string> RedirectUris { get; set; } = [];

        public List<string> Scopes { get; set; } = [];
    }
}

namespace ImapSmtpMcp;

/// <summary>Host configuration, bound from the "Mcp" configuration section.</summary>
public sealed class McpOptions {
    public const string SectionName = "Mcp";

    /// <summary>
    /// The externally reachable URL of the MCP endpoint, path included, e.g.
    /// <c>https://mail-mcp.example.com/mcp</c>. It is at once the OAuth issuer, the resource
    /// identifier clients request tokens for, and the base of every page this host serves; its
    /// path is the path base the host serves under (empty when it owns the root).
    /// </summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:5080/mcp";

    /// <summary>Upper bound on rows any single search may return.</summary>
    public int MaxRowsPerQuery { get; set; } = 100;

    /// <summary>Default and upper bound of characters of a message body returned in one call.</summary>
    public int DefaultBodyChars { get; set; } = 20_000;
    public int MaxBodyChars { get; set; } = 200_000;

    /// <summary>Largest message mail_get_message and the reply and forward tools download.</summary>
    public int MaxMessageBytes { get; set; } = 50 * 1024 * 1024;

    /// <summary>Largest attachment mail_get_attachment returns inline.</summary>
    public int MaxInlineAttachmentBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Development only: serve the MCP endpoint without authentication. Refused outside the
    /// Development environment — it would hand the whole mailbox to anyone who can reach the port.
    /// </summary>
    public bool DevAllowAnonymous { get; set; }

    /// <summary>The OAuth resource identifier and issuer: the public URL without a trailing slash.</summary>
    public string ResourceIdentifier => PublicBaseUrl.TrimEnd('/');

    /// <summary>The path the host is served under, e.g. <c>/mcp</c>; empty when it owns the root.</summary>
    public string PathBase => new Uri(ResourceIdentifier, UriKind.Absolute).AbsolutePath.TrimEnd('/');

    /// <summary>
    /// The RFC 9728 metadata URL for <see cref="ResourceIdentifier"/>: the well-known segment is
    /// inserted between the host and the path, so it lives outside <see cref="PathBase"/>.
    /// </summary>
    public string ResourceMetadataUrl {
        get {
            var uri = new Uri(ResourceIdentifier, UriKind.Absolute);
            return $"{uri.GetLeftPart(UriPartial.Authority)}/.well-known/oauth-protected-resource{PathBase}";
        }
    }

    /// <summary>An absolute URL on this host, e.g. <c>Link("connect/register")</c>.</summary>
    public string Link(string relativePath) => $"{ResourceIdentifier}/{relativePath.TrimStart('/')}";
}

namespace ImapSmtpMcp.OAuth.Endpoints;

/// <summary>
/// Decides which redirect URIs may be registered, and normalizes them for storage.
/// </summary>
public static class RedirectUriPolicy {
    /// <summary>
    /// Normalizes a redirect URI for storage. Loopback URIs are stored
    /// <b>without a port</b>.
    /// </summary>
    /// <remarks>
    /// RFC 8252 requires an authorization server to accept any port on a loopback
    /// redirect, because a native client takes whatever port the operating system
    /// gives it at launch. OpenIddict implements that relaxation only when the
    /// stored URI has no port and the client is registered as native, so storing
    /// the port a client happened to use today would break it tomorrow.
    /// </remarks>
    public static Uri Normalize(Uri uri) {
        if (!uri.IsLoopback || uri.IsDefaultPort) {
            return uri;
        }
        return new UriBuilder(uri) { Port = -1 }.Uri;
    }

    /// <summary>
    /// Validates a redirect URI against the allowlist, returning null when it is
    /// acceptable or a reason when it is not.
    /// </summary>
    public static string? Reject(Uri uri, IEnumerable<string> allowedHosts) {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) {
            return $"'{uri}' must use http or https.";
        }

        // Plain HTTP is only safe when it cannot leave the machine.
        if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback) {
            return $"'{uri}' must use https unless it is a loopback address.";
        }

        if (uri.Fragment.Length > 0) {
            return $"'{uri}' must not contain a fragment.";
        }

        var host = uri.Host;
        var permitted = allowedHosts.Any(allowed =>
            string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase)
            // A leading dot allows subdomains of a trusted domain.
            || (allowed.StartsWith('.') && host.EndsWith(allowed, StringComparison.OrdinalIgnoreCase)));

        return permitted ? null : $"Redirect URIs pointing at '{host}' are not accepted by this server.";
    }
}

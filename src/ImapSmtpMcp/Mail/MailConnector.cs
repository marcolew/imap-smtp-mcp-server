using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.Mail;

/// <summary>Opens authenticated IMAP and SMTP connections to the configured mailbox.</summary>
/// <remarks>
/// One connection per tool call. MCP calls arrive minutes apart, and a held IMAP connection
/// would have to survive server idle timeouts, reconnects and concurrent calls; a fresh one costs
/// a TLS handshake and a login, which is negligible next to an agent's turn.
/// </remarks>
public sealed class MailConnector {
    private readonly MailOptions _options;

    public MailConnector(IOptions<MailOptions> options) {
        _options = options.Value;
    }

    public MailOptions Options => _options;

    public async Task<MailSession> OpenAsync(CancellationToken cancellationToken) {
        EnsureConfigured(_options.Imap, "Imap");
        var client = new ImapClient { Timeout = _options.Imap.TimeoutSeconds * 1000 };
        try {
            Configure(client, _options.Imap);
            await client.ConnectAsync(_options.Imap.Host, _options.Imap.Port, _options.Imap.Security, cancellationToken);
            await client.AuthenticateAsync(_options.ImapUserName, _options.Imap.Password ?? "", cancellationToken);
            return new MailSession(client, _options);
        }
        catch {
            client.Dispose();
            throw;
        }
    }

    public async Task<SmtpClient> OpenSmtpAsync(CancellationToken cancellationToken) {
        EnsureConfigured(_options.Smtp, "Smtp");
        var client = new SmtpClient { Timeout = _options.Smtp.TimeoutSeconds * 1000 };
        try {
            Configure(client, _options.Smtp);
            await client.ConnectAsync(_options.Smtp.Host, _options.Smtp.Port, _options.Smtp.Security, cancellationToken);
            if (client.Capabilities.Contains(SmtpCapability.Authentication)) {
                await client.AuthenticateAsync(_options.SmtpUserName, _options.SmtpPassword ?? "", cancellationToken);
            }
            return client;
        }
        catch {
            client.Dispose();
            throw;
        }
    }

    private static void Configure(IMailService client, MailOptions.ServerOptions server) {
        if (server.AcceptInvalidCertificates) {
            client.ServerCertificateValidationCallback = (_, _, _, _) => true;
        }
        // Never fall back to a mechanism that sends the password unprotected over plain text.
        if (server.Security == SecureSocketOptions.None) {
            client.AuthenticationMechanisms.Remove("PLAIN");
            client.AuthenticationMechanisms.Remove("LOGIN");
        }
    }

    private static void EnsureConfigured(MailOptions.ServerOptions server, string section) {
        if (string.IsNullOrWhiteSpace(server.Host)) {
            throw new MailToolException(
                $"The mail server is not configured (Mail:{section}:Host is empty). Tell the user to configure the server; retrying will not help.");
        }
    }
}

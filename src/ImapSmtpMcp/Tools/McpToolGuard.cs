using System.Net.Sockets;
using ImapSmtpMcp.Mail;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using ModelContextProtocol;

namespace ImapSmtpMcp.Tools;

/// <summary>Translates mail failures into messages a model can act on.</summary>
/// <remarks>
/// Only <see cref="McpException.Message"/> reaches the client; every other exception becomes a
/// generic error. So whatever the caller can understand is rethrown as an
/// <see cref="McpException"/>, and anything unexpected bubbles, redacted, to the server log.
/// "Do not retry" is spelled out where retrying cannot help: a model otherwise retries until it
/// runs out of turns.
/// </remarks>
internal static class McpToolGuard {
    public static async Task<T> RunAsync<T>(Func<Task<T>> body) {
        try {
            return await body();
        }
        catch (Exception ex) when (Translate(ex) is { } translated) {
            throw translated;
        }
    }

    internal static McpException? Translate(Exception exception) => exception switch {
        McpException => null,
        MailToolException ex => new McpException(ex.Message),
        AuthenticationException =>
            new McpException("The mail server refused the configured login. Tell the user to check the mail account settings; do not retry."),
        SslHandshakeException =>
            new McpException("No secure connection to the mail server could be made (TLS/certificate problem). Tell the user; do not retry."),
        SmtpCommandException ex => new McpException(ex.ErrorCode switch {
            SmtpErrorCode.RecipientNotAccepted =>
                $"The mail server did not accept the recipient {ex.Mailbox?.Address}: {ex.Message} Nothing was sent.",
            SmtpErrorCode.SenderNotAccepted =>
                $"The mail server did not accept the sender {ex.Mailbox?.Address}: {ex.Message} Nothing was sent; tell the user.",
            _ => $"The mail server refused the message: {ex.Message} (SMTP {(int)ex.StatusCode}).",
        }),
        SmtpProtocolException ex => new McpException($"The SMTP conversation failed: {ex.Message} It is unknown whether the message was sent; check the Sent folder before retrying."),
        FolderNotFoundException ex => new McpException($"The folder '{ex.FolderName}' does not exist. Call mail_list_folders."),
        MessageNotFoundException => new McpException("The message no longer exists in that folder (moved or deleted). Search again."),
        ImapCommandException ex => new McpException($"The mail server refused the request: {ex.ResponseText}"),
        FolderNotOpenException => null,
        SocketException or ServiceNotConnectedException or TimeoutException =>
            new McpException("The mail server could not be reached. It may be temporarily unavailable; try again later."),
        IOException { InnerException: SocketException } =>
            new McpException("The connection to the mail server was interrupted. Try again later."),
        _ => null,
    };
}

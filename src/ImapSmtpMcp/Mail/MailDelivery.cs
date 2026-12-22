using MailKit;
using MimeKit;

namespace ImapSmtpMcp.Mail;

/// <summary>Sends a composed message over SMTP and files a copy in the Sent folder.</summary>
public sealed class MailDelivery {
    private readonly MailConnector _connector;
    private readonly ILogger<MailDelivery> _logger;

    public MailDelivery(MailConnector connector, ILogger<MailDelivery> logger) {
        _connector = connector;
        _logger = logger;
    }

    public sealed record Result(string MessageId, IReadOnlyList<string> Recipients, string? SentCopyId, string? SentCopyNote);

    public async Task<Result> SendAsync(MimeMessage message, MailSession session, CancellationToken cancellationToken) {
        var options = _connector.Options;
        RecipientPolicy.Enforce(message, options.Send);

        using (var smtp = await _connector.OpenSmtpAsync(cancellationToken)) {
            await smtp.SendAsync(message, cancellationToken);
            await smtp.DisconnectAsync(quit: true, cancellationToken);
        }

        var recipients = message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes)
            .Select(m => m.Address).ToList();
        _logger.LogInformation("Sent message {MessageId} to {Count} recipient(s).", message.MessageId, recipients.Count);

        string? sentId = null;
        string? note = null;
        if (options.Send.SaveToSent) {
            // The message is out; a failure to file the copy must not read as a failed send, or
            // the caller would send it again.
            try {
                var sent = await session.GetSpecialFolderAsync(SpecialFolder.Sent, cancellationToken);
                if (sent is null) {
                    note = "Sent, but no Sent folder was found to keep a copy in (configure Mail:Folders:Sent).";
                }
                else {
                    var uid = await sent.AppendAsync(new AppendRequest(message, MessageFlags.Seen), cancellationToken);
                    if (uid is { } u) {
                        var validity = u.Validity;
                        if (validity == 0) {
                            await sent.StatusAsync(StatusItems.UidValidity, cancellationToken);
                            validity = sent.UidValidity;
                        }
                        sentId = validity != 0 ? new MessageRef(sent.FullName, validity, u.Id).ToString() : null;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) {
                _logger.LogWarning(ex, "Sent message {MessageId}, but could not file the copy in the Sent folder.", message.MessageId);
                note = "Sent, but the copy could not be stored in the Sent folder.";
            }
        }
        return new Result(message.MessageId ?? "", recipients, sentId, note);
    }
}

using MimeKit;

namespace ImapSmtpMcp.Mail;

/// <summary>The configured limits on whom a message may go to, checked before anything is sent.</summary>
public static class RecipientPolicy {
    public static void Enforce(MimeMessage message, MailOptions.SendOptions options) {
        var recipients = message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes).ToList();
        if (recipients.Count == 0) {
            throw new MailToolException("The message has no recipient. Pass at least one address in 'to'.");
        }
        if (recipients.Count > options.MaxRecipients) {
            throw new MailToolException(
                $"The message has {recipients.Count} recipients; this server allows at most {options.MaxRecipients}. Do not retry by splitting the list without asking the user.");
        }
        if (options.AllowedRecipientDomains.Length == 0) {
            return;
        }
        var refused = recipients.Where(r => !IsAllowed(r.Domain, options.AllowedRecipientDomains)).Select(r => r.Address).ToList();
        if (refused.Count > 0) {
            throw new MailToolException(
                $"This server may not send to {string.Join(", ", refused)}: only to {string.Join(", ", options.AllowedRecipientDomains)}. Do not retry; tell the user.");
        }
    }

    internal static bool IsAllowed(string domain, IEnumerable<string> allowed) =>
        allowed.Any(entry => {
            var e = entry.Trim();
            return e.StartsWith('.')
                ? domain.EndsWith(e, StringComparison.OrdinalIgnoreCase) || domain.Equals(e[1..], StringComparison.OrdinalIgnoreCase)
                : domain.Equals(e, StringComparison.OrdinalIgnoreCase);
        });
}

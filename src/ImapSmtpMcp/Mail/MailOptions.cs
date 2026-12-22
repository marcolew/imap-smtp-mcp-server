using MailKit.Security;

namespace ImapSmtpMcp.Mail;

/// <summary>The mailbox this server gives agents access to, bound from the "Mail" section.</summary>
public sealed class MailOptions {
    public const string SectionName = "Mail";

    /// <summary>The address mail is sent from, e.g. <c>office@example.com</c>.</summary>
    public string Address { get; set; } = "";

    /// <summary>The display name mail is sent from, e.g. <c>Example Ltd. Office</c>.</summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Further addresses that belong to this mailbox (aliases). They are left out of the
    /// recipients of a reply-all, like <see cref="Address"/>.
    /// </summary>
    public string[] Aliases { get; set; } = [];

    public ServerOptions Imap { get; set; } = new() { Port = 993, Security = SecureSocketOptions.SslOnConnect };

    public ServerOptions Smtp { get; set; } = new() { Port = 587, Security = SecureSocketOptions.StartTls };

    public FolderOptions Folders { get; set; } = new();

    public SendOptions Send { get; set; } = new();

    public sealed class ServerOptions {
        public string Host { get; set; } = "";
        public int Port { get; set; }

        /// <summary>SslOnConnect (993/465), StartTls (143/587), Auto, or None (never in production).</summary>
        public SecureSocketOptions Security { get; set; } = SecureSocketOptions.Auto;

        /// <summary>The login name; defaults to <see cref="MailOptions.Address"/>.</summary>
        public string? UserName { get; set; }

        public string? Password { get; set; }

        /// <summary>
        /// Accept a certificate that does not validate. Only for a server you run yourself with a
        /// self-signed certificate; it removes protection against a man in the middle.
        /// </summary>
        public bool AcceptInvalidCertificates { get; set; }

        public int TimeoutSeconds { get; set; } = 60;
    }

    /// <summary>
    /// Folder names. Left empty, each is found through the server's SPECIAL-USE attributes and,
    /// failing that, the usual names (Sent, Gesendet, Sent Items, ...).
    /// </summary>
    public sealed class FolderOptions {
        public string? Sent { get; set; }
        public string? Drafts { get; set; }
        public string? Trash { get; set; }
        public string? Junk { get; set; }
        public string? Archive { get; set; }
    }

    public sealed class SendOptions {
        /// <summary>
        /// Store a copy of every sent message in the Sent folder. Turn off for servers that do it
        /// themselves (Gmail, Microsoft 365 via SMTP AUTH), or each message is there twice.
        /// </summary>
        public bool SaveToSent { get; set; } = true;

        /// <summary>Most recipients (To, Cc and Bcc together) one message may have.</summary>
        public int MaxRecipients { get; set; } = 20;

        /// <summary>
        /// When set, mail may only go to these domains (e.g. <c>example.com</c>, or
        /// <c>.example.com</c> for subdomains too). Empty: any domain.
        /// </summary>
        public string[] AllowedRecipientDomains { get; set; } = [];

        /// <summary>Largest total of attachments of one outgoing message.</summary>
        public int MaxAttachmentBytes { get; set; } = 20 * 1024 * 1024;

        /// <summary>Appended to the plain-text body of every new message, reply and forward.</summary>
        public string? Signature { get; set; }

        /// <summary>
        /// The line above a quoted original. Placeholders: <c>{date}</c> and <c>{from}</c>.
        /// German example: <c>Am {date} schrieb {from}:</c>
        /// </summary>
        public string QuoteHeader { get; set; } = "On {date}, {from} wrote:";

        /// <summary>The prefix of a reply subject. German servers often use "AW:"; both are recognised.</summary>
        public string ReplyPrefix { get; set; } = "Re:";

        public string ForwardPrefix { get; set; } = "Fwd:";
    }

    public string ImapUserName => string.IsNullOrWhiteSpace(Imap.UserName) ? Address : Imap.UserName!;
    public string SmtpUserName => string.IsNullOrWhiteSpace(Smtp.UserName) ? ImapUserName : Smtp.UserName!;
    /// <summary>The SMTP password falls back to the IMAP one: most providers use one login for both.</summary>
    public string? SmtpPassword => string.IsNullOrEmpty(Smtp.Password) ? Imap.Password : Smtp.Password;

    public IEnumerable<string> OwnAddresses => new[] { Address }.Concat(Aliases)
        .Where(a => !string.IsNullOrWhiteSpace(a));
}

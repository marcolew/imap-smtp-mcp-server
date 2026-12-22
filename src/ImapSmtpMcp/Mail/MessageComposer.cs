using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text;
using MimeKit;
using MimeKit.Utils;

namespace ImapSmtpMcp.Mail;

/// <summary>A file to attach, as a tool receives it.</summary>
public sealed class AttachmentInput {
    [Description("File name with extension, e.g. 'Angebot-2026-17.pdf'.")]
    public string FileName { get; set; } = "";

    [Description("The file content, base64-encoded (a data: URL prefix is accepted).")]
    public string ContentBase64 { get; set; } = "";

    [Description("MIME type, e.g. 'application/pdf'. Derived from the file name when omitted.")]
    public string? ContentType { get; set; }
}

/// <summary>Builds outgoing messages: new ones, replies and forwards, with correct threading headers.</summary>
public sealed class MessageComposer {
    private static readonly string[] ReplyPrefixes = ["re:", "aw:", "antw:", "sv:", "vs:", "réf:"];
    private static readonly string[] ForwardPrefixes = ["fwd:", "fw:", "wg:", "tr:", "fwd :"];

    private readonly MailOptions _options;

    public MessageComposer(MailOptions options) {
        _options = options;
    }

    public MimeMessage New(
        IEnumerable<string>? to, IEnumerable<string>? cc, IEnumerable<string>? bcc,
        string? subject, string? body, string? bodyHtml, IEnumerable<AttachmentInput>? attachments) {

        var message = Start();
        AddAddresses(message.To, to, "to");
        AddAddresses(message.Cc, cc, "cc");
        AddAddresses(message.Bcc, bcc, "bcc");
        message.Subject = subject?.Trim() ?? "";

        var builder = Body(body, bodyHtml, quoteText: null, quoteHtml: null);
        AddAttachments(builder, attachments);
        message.Body = builder.ToMessageBody();
        return message;
    }

    public MimeMessage Reply(
        MimeMessage original, bool replyAll, string? body, string? bodyHtml, bool includeQuote,
        IEnumerable<string>? extraCc, IEnumerable<AttachmentInput>? attachments) {

        var message = Start();
        var own = _options.OwnAddresses.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A reply to a message this mailbox sent goes to its recipients again, not to ourselves.
        var sentByUs = original.From.Mailboxes.Any(m => own.Contains(m.Address));
        var primary = sentByUs
            ? original.To.Mailboxes
            : (original.ReplyTo.Mailboxes.Any() ? original.ReplyTo.Mailboxes : original.From.Mailboxes);
        AddDistinct(message.To, primary, own, message);

        if (replyAll) {
            var others = sentByUs ? original.Cc.Mailboxes : original.To.Mailboxes.Concat(original.Cc.Mailboxes);
            AddDistinct(message.Cc, others, own, message);
        }
        AddAddresses(message.Cc, extraCc, "cc");
        if (!message.To.Mailboxes.Any()) {
            throw new MailToolException("The original message names no sender to reply to.");
        }

        message.Subject = Prefixed(original.Subject, _options.Send.ReplyPrefix, ReplyPrefixes);
        SetThreading(message, original);

        var (quoteText, quoteHtml) = includeQuote ? Quote(original) : (null, null);
        var builder = Body(body, bodyHtml, quoteText, quoteHtml);
        AddAttachments(builder, attachments);
        message.Body = builder.ToMessageBody();
        return message;
    }

    public MimeMessage Forward(
        MimeMessage original, IEnumerable<string>? to, IEnumerable<string>? cc, string? body,
        bool includeAttachments, IEnumerable<AttachmentInput>? attachments) {

        var message = Start();
        AddAddresses(message.To, to, "to");
        AddAddresses(message.Cc, cc, "cc");
        message.Subject = Prefixed(original.Subject, _options.Send.ForwardPrefix, ForwardPrefixes);
        // Keep the conversation together in the forwarder's own client as well.
        if (!string.IsNullOrEmpty(original.MessageId)) {
            message.References.Add(original.MessageId);
        }

        var header = new StringBuilder()
            .Append("---------- Forwarded message ----------\n")
            .Append("From: ").Append(string.Join(", ", original.From.Mailboxes.Select(MessageViews.Format))).Append('\n')
            .Append("Date: ").Append(original.Date.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)).Append('\n')
            .Append("Subject: ").Append(original.Subject).Append('\n')
            .Append("To: ").Append(string.Join(", ", original.To.Mailboxes.Select(MessageViews.Format))).Append('\n');
        var cc0 = original.Cc.Mailboxes.ToList();
        if (cc0.Count > 0) {
            header.Append("Cc: ").Append(string.Join(", ", cc0.Select(MessageViews.Format))).Append('\n');
        }
        var (originalText, _) = MessageViews.Body(original);
        var forwarded = header.Append('\n').Append(originalText).ToString();

        var builder = new BodyBuilder {
            TextBody = Join(WithSignature(body), forwarded),
        };
        if (includeAttachments) {
            foreach (var entity in MessageViews.Attachments(original)) {
                builder.Attachments.Add(entity);
            }
        }
        AddAttachments(builder, attachments);
        message.Body = builder.ToMessageBody();
        return message;
    }

    /// <summary>Prepares a stored draft for sending: fresh date and Message-ID, sender as configured.</summary>
    public MimeMessage FromDraft(MimeMessage draft) {
        draft.From.Clear();
        draft.From.Add(Sender());
        draft.Date = DateTimeOffset.Now;
        draft.MessageId = MimeUtils.GenerateMessageId(Domain());
        draft.Headers.Remove("X-Unsent");
        return draft;
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private MimeMessage Start() {
        var message = new MimeMessage();
        message.From.Add(Sender());
        message.Date = DateTimeOffset.Now;
        message.MessageId = MimeUtils.GenerateMessageId(Domain());
        return message;
    }

    private MailboxAddress Sender() {
        if (string.IsNullOrWhiteSpace(_options.Address)) {
            throw new MailToolException("The sender address is not configured (Mail:Address). Tell the user; retrying will not help.");
        }
        return new MailboxAddress(_options.DisplayName ?? "", _options.Address);
    }

    private string Domain() {
        var at = _options.Address.LastIndexOf('@');
        return at >= 0 && at < _options.Address.Length - 1 ? _options.Address[(at + 1)..] : "localhost";
    }

    private static void SetThreading(MimeMessage message, MimeMessage original) {
        if (string.IsNullOrEmpty(original.MessageId)) {
            return;
        }
        message.InReplyTo = original.MessageId;
        foreach (var id in original.References) {
            message.References.Add(id);
        }
        message.References.Add(original.MessageId);
    }

    private (string Text, string? Html) Quote(MimeMessage original) {
        var from = original.From.Mailboxes.Select(MessageViews.Format).FirstOrDefault() ?? "unknown sender";
        var date = original.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var header = _options.Send.QuoteHeader.Replace("{date}", date).Replace("{from}", from);
        var (text, _) = MessageViews.Body(original);
        var quoted = string.Join('\n', text.Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line));
        var html = string.IsNullOrWhiteSpace(original.HtmlBody)
            ? null
            : $"<p>{WebUtility.HtmlEncode(header)}</p><blockquote style=\"margin:0 0 0 .8ex;border-left:1px solid #ccc;padding-left:1ex\">{original.HtmlBody}</blockquote>";
        return ($"{header}\n{quoted}", html);
    }

    private BodyBuilder Body(string? body, string? bodyHtml, string? quoteText, string? quoteHtml) {
        if (string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(bodyHtml)) {
            throw new MailToolException("The message has no text: pass 'body' (plain text), and optionally 'bodyHtml'.");
        }
        var text = string.IsNullOrWhiteSpace(body) ? HtmlText.ToText(bodyHtml) : body!;
        var builder = new BodyBuilder { TextBody = Join(WithSignature(text), quoteText) };
        if (!string.IsNullOrWhiteSpace(bodyHtml)) {
            var signature = string.IsNullOrWhiteSpace(_options.Send.Signature)
                ? ""
                : "<p>" + WebUtility.HtmlEncode(_options.Send.Signature.Trim()).Replace("\n", "<br>") + "</p>";
            builder.HtmlBody = bodyHtml + signature + (quoteHtml ?? (quoteText is null ? "" :
                "<pre>" + WebUtility.HtmlEncode(quoteText) + "</pre>"));
        }
        return builder;
    }

    private string WithSignature(string? text) {
        text = (text ?? "").TrimEnd();
        return string.IsNullOrWhiteSpace(_options.Send.Signature)
            ? text
            : $"{text}\n\n-- \n{_options.Send.Signature.Trim()}";
    }

    private static string Join(string text, string? appendix) =>
        string.IsNullOrEmpty(appendix) ? text + "\n" : $"{text}\n\n{appendix}\n";

    internal static string Prefixed(string? subject, string prefix, string[] knownPrefixes) {
        subject = (subject ?? "").Trim();
        return knownPrefixes.Any(p => subject.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            || subject.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? subject
            : $"{prefix} {subject}".TrimEnd();
    }

    private static void AddAddresses(InternetAddressList list, IEnumerable<string>? values, string field) {
        if (values is null) {
            return;
        }
        foreach (var value in values.Where(v => !string.IsNullOrWhiteSpace(v))) {
            if (!InternetAddressList.TryParse(value, out var parsed) || !parsed.Mailboxes.Any()) {
                throw new MailToolException($"'{value}' in '{field}' is not an email address.");
            }
            foreach (var mailbox in parsed.Mailboxes) {
                if (!mailbox.Address.Contains('@')) {
                    throw new MailToolException($"'{mailbox.Address}' in '{field}' is not a complete email address.");
                }
                list.Add(mailbox);
            }
        }
    }

    private static void AddDistinct(InternetAddressList list, IEnumerable<MailboxAddress> candidates,
        HashSet<string> own, MimeMessage message) {
        var present = message.To.Mailboxes.Concat(message.Cc.Mailboxes)
            .Select(m => m.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mailbox in candidates) {
            if (own.Contains(mailbox.Address) || !present.Add(mailbox.Address)) {
                continue;
            }
            list.Add(new MailboxAddress(mailbox.Name, mailbox.Address));
        }
    }

    private void AddAttachments(BodyBuilder builder, IEnumerable<AttachmentInput>? attachments) {
        if (attachments is null) {
            return;
        }
        long total = 0;
        foreach (var attachment in attachments) {
            if (string.IsNullOrWhiteSpace(attachment.FileName)) {
                throw new MailToolException("Every attachment needs a fileName.");
            }
            var bytes = DecodeBase64(attachment.ContentBase64, attachment.FileName);
            total += bytes.Length;
            if (total > _options.Send.MaxAttachmentBytes) {
                throw new MailToolException(
                    $"The attachments exceed {_options.Send.MaxAttachmentBytes / (1024 * 1024)} MB together. Send fewer or smaller files.");
            }
            if (!string.IsNullOrWhiteSpace(attachment.ContentType) && ContentType.TryParse(attachment.ContentType, out var type)) {
                builder.Attachments.Add(Path.GetFileName(attachment.FileName), bytes, type);
            }
            else {
                builder.Attachments.Add(Path.GetFileName(attachment.FileName), bytes);
            }
        }
    }

    internal static byte[] DecodeBase64(string? content, string fileName) {
        if (string.IsNullOrWhiteSpace(content)) {
            throw new MailToolException($"The attachment '{fileName}' has no content.");
        }
        var value = content.Trim();
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && value.IndexOf(',') is var comma and > 0) {
            value = value[(comma + 1)..];
        }
        try {
            return Convert.FromBase64String(value);
        }
        catch (FormatException) {
            throw new MailToolException($"The content of attachment '{fileName}' is not valid base64.");
        }
    }
}

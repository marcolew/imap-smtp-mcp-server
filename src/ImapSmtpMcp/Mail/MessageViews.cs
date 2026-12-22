using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MailKit;
using MimeKit;

namespace ImapSmtpMcp.Mail;

/// <summary>A message as a search row: what is worth scanning, no body.</summary>
public sealed record MessageRow(
    string Id,
    string? Date,
    string? From,
    IReadOnlyList<string> To,
    IReadOnlyList<string>? Cc,
    string? Subject,
    bool Seen,
    bool Flagged,
    bool Answered,
    bool? Draft,
    bool HasAttachments,
    long? SizeBytes,
    string? Preview);

/// <summary>An attachment of a message, addressed by its index.</summary>
public sealed record AttachmentSummary(int Index, string FileName, string ContentType, long? SizeBytes, bool Inline);

/// <summary>Projections of MailKit objects for tool results, and the JSON they are written as.</summary>
public static class MessageViews {
    private static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Names and subjects are full of umlauts; \u00fc escapes only make them harder to read.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Json);

    /// <summary>What a summary fetch asks the server for.</summary>
    public static MessageSummaryItems SummaryItems(bool withPreview) =>
        MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags
        | MessageSummaryItems.InternalDate | MessageSummaryItems.Size | MessageSummaryItems.BodyStructure
        | (withPreview ? MessageSummaryItems.PreviewText : MessageSummaryItems.None);

    public static MessageRow Summarize(IMailFolder folder, IMessageSummary summary) {
        var envelope = summary.Envelope;
        var flags = summary.Flags ?? MessageFlags.None;
        var cc = envelope?.Cc.Mailboxes.Select(Format).ToList();
        return new MessageRow(
            Id: MessageRef.Create(folder, summary.UniqueId).ToString(),
            Date: FormatDate(envelope?.Date ?? summary.InternalDate),
            From: envelope?.From.Mailboxes.Select(Format).FirstOrDefault(),
            To: envelope?.To.Mailboxes.Select(Format).ToList() ?? [],
            Cc: cc is { Count: > 0 } ? cc : null,
            Subject: envelope?.Subject,
            Seen: flags.HasFlag(MessageFlags.Seen),
            Flagged: flags.HasFlag(MessageFlags.Flagged),
            Answered: flags.HasFlag(MessageFlags.Answered),
            Draft: flags.HasFlag(MessageFlags.Draft) ? true : null,
            HasAttachments: summary.Body is not null && summary.Attachments.Any(),
            SizeBytes: summary.Size,
            Preview: string.IsNullOrWhiteSpace(summary.PreviewText) ? null : summary.PreviewText.Trim());
    }

    /// <summary>
    /// The parts of a message a reader would call attachments, in a stable order: everything
    /// marked as an attachment, attached messages, and named non-text parts (inline images).
    /// </summary>
    public static List<MimeEntity> Attachments(MimeMessage message) =>
        message.BodyParts.Where(part => part switch {
            MessagePart => true,
            MimePart { IsAttachment: true } => true,
            MimePart mime when mime is not TextPart && !string.IsNullOrEmpty(mime.FileName) => true,
            _ => false,
        }).ToList();

    public static AttachmentSummary DescribeAttachment(MimeEntity entity, int index) => entity switch {
        MessagePart message => new AttachmentSummary(index,
            (message.Message?.Subject is { Length: > 0 } subject ? subject : "message") + ".eml",
            "message/rfc822", null, false),
        MimePart part => new AttachmentSummary(index,
            string.IsNullOrEmpty(part.FileName) ? $"attachment-{index}" : part.FileName,
            part.ContentType.MimeType,
            EstimateSize(part),
            !part.IsAttachment),
        _ => new AttachmentSummary(index, $"attachment-{index}", entity.ContentType.MimeType, null, false),
    };

    public static string Format(MailboxAddress address) =>
        string.IsNullOrWhiteSpace(address.Name) ? address.Address : $"{address.Name} <{address.Address}>";

    public static string? FormatDate(DateTimeOffset? date) =>
        date?.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>The plain-text body: the text part, or the HTML part converted to text.</summary>
    public static (string Text, string Format) Body(MimeMessage message) {
        if (!string.IsNullOrWhiteSpace(message.TextBody)) {
            return (message.TextBody.Replace("\r\n", "\n"), "text");
        }
        if (!string.IsNullOrWhiteSpace(message.HtmlBody)) {
            return (HtmlText.ToText(message.HtmlBody), "html-converted-to-text");
        }
        return ("", "empty");
    }

    private static long? EstimateSize(MimePart part) {
        if (part.Content?.Stream is not { CanSeek: true } stream) {
            return null;
        }
        // Base64 inflates by 4/3; the decoded size is what the user cares about.
        return part.Content.Encoding == ContentEncoding.Base64 ? stream.Length * 3 / 4 : stream.Length;
    }
}

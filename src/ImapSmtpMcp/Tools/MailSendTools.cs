using System.ComponentModel;
using ImapSmtpMcp.Mail;
using ImapSmtpMcp.OAuth;
using MailKit;
using MailKit.Net.Imap;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using MimeKit;
using ModelContextProtocol.Server;

namespace ImapSmtpMcp.Tools;

/// <summary>Sending mail: new messages, replies, forwards and stored drafts.</summary>
/// <remarks>
/// Every tool here is marked open-world and not idempotent: a sent message reaches someone
/// outside and cannot be called back, and sending twice sends two messages.
/// </remarks>
[McpServerToolType]
[Authorize(Policy = OAuthConfiguration.SendScope)]
public sealed class MailSendTools {
    private const string Caution =
        " Sending cannot be undone: unless the user asked for this exact message to be sent, show it to them first or save a draft instead.";

    private readonly MailConnector _connector;
    private readonly MailDelivery _delivery;
    private readonly McpOptions _options;

    public MailSendTools(MailConnector connector, MailDelivery delivery, IOptions<McpOptions> options) {
        _connector = connector;
        _delivery = delivery;
        _options = options.Value;
    }

    [McpServerTool(Name = "mail_send", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Sends a new message from this mailbox and keeps a copy in the Sent folder." + Caution)]
    public Task<string> Send(
        [Description("Recipients, e.g. ['Erika Muster <erika@example.com>'].")] string[] to,
        [Description("Subject.")] string subject,
        [Description("The message as plain text.")] string body,
        [Description("Cc recipients.")] string[]? cc = null,
        [Description("Bcc recipients.")] string[]? bcc = null,
        [Description("Optional HTML version of the message.")] string? bodyHtml = null,
        [Description("Files to attach.")] AttachmentInput[]? attachments = null,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        var message = new MessageComposer(_connector.Options).New(to, cc, bcc, subject, body, bodyHtml, attachments);
        await using var session = await _connector.OpenAsync(cancellationToken);
        return Describe(await _delivery.SendAsync(message, session, cancellationToken), message);
    });

    [McpServerTool(Name = "mail_reply", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Replies to a message: to its sender (or Reply-To), with replyAll also to the other recipients; threaded correctly, with the original quoted below. The original is marked as answered." + Caution)]
    public Task<string> Reply(
        [Description("Id of the message to answer.")] string id,
        [Description("The reply as plain text (without the quote; it is added).")] string body,
        [Description("Reply to all recipients, not only the sender (default false).")] bool replyAll = false,
        [Description("Quote the original below the reply (default true).")] bool includeQuote = true,
        [Description("Additional Cc recipients.")] string[]? cc = null,
        [Description("Optional HTML version of the reply.")] string? bodyHtml = null,
        [Description("Files to attach.")] AttachmentInput[]? attachments = null,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        var reference = MessageRef.Parse(id);
        await using var session = await _connector.OpenAsync(cancellationToken);
        var folder = await session.OpenForAsync(reference, FolderAccess.ReadWrite, cancellationToken);
        var original = await MailReadTools.DownloadAsync(folder, reference.UniqueId, _options.MaxMessageBytes, cancellationToken);

        var message = new MessageComposer(_connector.Options).Reply(original, replyAll, body, bodyHtml, includeQuote, cc, attachments);
        var result = await _delivery.SendAsync(message, session, cancellationToken);

        await TryMarkAsync(session, reference, MessageFlags.Answered, null, cancellationToken);
        return Describe(result, message);
    });

    [McpServerTool(Name = "mail_forward", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Forwards a message to new recipients, with an optional note above it and, by default, its attachments." + Caution)]
    public Task<string> Forward(
        [Description("Id of the message to forward.")] string id,
        [Description("Recipients.")] string[] to,
        [Description("A note above the forwarded message (plain text).")] string? body = null,
        [Description("Cc recipients.")] string[]? cc = null,
        [Description("Forward the original's attachments too (default true).")] bool includeAttachments = true,
        [Description("Additional files to attach.")] AttachmentInput[]? attachments = null,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        var reference = MessageRef.Parse(id);
        await using var session = await _connector.OpenAsync(cancellationToken);
        var folder = await session.OpenForAsync(reference, FolderAccess.ReadWrite, cancellationToken);
        var original = await MailReadTools.DownloadAsync(folder, reference.UniqueId, _options.MaxMessageBytes, cancellationToken);

        var message = new MessageComposer(_connector.Options).Forward(original, to, cc, body, includeAttachments, attachments);
        var result = await _delivery.SendAsync(message, session, cancellationToken);

        await TryMarkAsync(session, reference, MessageFlags.None, "$Forwarded", cancellationToken);
        return Describe(result, message);
    });

    [McpServerTool(Name = "mail_send_draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Sends a stored draft as it is (e.g. one made with mail_create_draft and approved by the user), then removes it from the Drafts folder." + Caution)]
    public Task<string> SendDraft(
        [Description("Id of the draft, as mail_create_draft or mail_search in the drafts folder returned it.")] string id,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        var reference = MessageRef.Parse(id);
        await using var session = await _connector.OpenAsync(cancellationToken);
        var folder = await session.OpenForAsync(reference, FolderAccess.ReadWrite, cancellationToken);

        var flags = (await folder.FetchAsync([reference.UniqueId], new FetchRequest(MessageSummaryItems.Flags), cancellationToken))
            .FirstOrDefault()?.Flags ?? throw new MessageNotFoundException("gone");
        var drafts = await session.GetSpecialFolderAsync(SpecialFolder.Drafts, cancellationToken);
        if (!flags.HasFlag(MessageFlags.Draft) && drafts?.FullName != folder.FullName) {
            throw new MailToolException("That message is not a draft. Use mail_forward or mail_send instead.");
        }

        var draft = await MailReadTools.DownloadAsync(folder, reference.UniqueId, _options.MaxMessageBytes, cancellationToken);
        var message = new MessageComposer(_connector.Options).FromDraft(draft);
        var result = await _delivery.SendAsync(message, session, cancellationToken);

        // The draft has served its purpose. Removed with UID EXPUNGE, which touches only this one
        // message; a server without UIDPLUS keeps it, marked as deleted, rather than risk
        // expunging other messages someone else marked.
        string draftNote;
        try {
            if (!folder.IsOpen || folder.Access != FolderAccess.ReadWrite) {
                await folder.OpenAsync(FolderAccess.ReadWrite, cancellationToken);
            }
            await folder.StoreAsync([reference.UniqueId], new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, cancellationToken);
            if (session.Client.Capabilities.Contains(ImapCapability.UidPlus)) {
                await folder.ExpungeAsync([reference.UniqueId], cancellationToken);
                draftNote = "The draft was removed.";
            }
            else {
                draftNote = "The draft was marked as deleted.";
            }
        }
        catch (Exception ex) when (ex is ImapCommandException or MailToolException) {
            draftNote = "The draft could not be removed; it is still in the Drafts folder.";
        }
        return Describe(result, message, draftNote);
    });

    // ── helpers ───────────────────────────────────────────────────────────────

    private static async Task TryMarkAsync(MailSession session, MessageRef reference, MessageFlags flags, string? keyword,
        CancellationToken cancellationToken) {
        // Best effort, after the message is out: a failure here must not read as a failed send.
        try {
            var folder = await session.OpenForAsync(reference, FolderAccess.ReadWrite, cancellationToken);
            var request = new StoreFlagsRequest(StoreAction.Add, flags) { Silent = true };
            if (keyword is not null && folder.AcceptedKeywords.Count > 0 | folder.PermanentFlags.HasFlag(MessageFlags.UserDefined)) {
                request.Keywords.Add(keyword);
            }
            if (flags != MessageFlags.None || request.Keywords.Count > 0) {
                await folder.StoreAsync([reference.UniqueId], request, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is ImapCommandException or MailToolException or MessageNotFoundException) {
        }
    }

    private static string Describe(MailDelivery.Result result, MimeMessage message, string? extra = null) =>
        MessageViews.Serialize(new {
            sent = true,
            messageId = result.MessageId,
            to = message.To.Mailboxes.Select(MessageViews.Format),
            cc = message.Cc.Mailboxes.Any() ? message.Cc.Mailboxes.Select(MessageViews.Format) : null,
            bcc = message.Bcc.Mailboxes.Any() ? message.Bcc.Mailboxes.Select(MessageViews.Format) : null,
            subject = message.Subject,
            attachments = message.Attachments.Any() ? message.Attachments.Count() : (int?)null,
            sentCopyId = result.SentCopyId,
            note = string.Join(' ', new[] { result.SentCopyNote, extra }.Where(n => !string.IsNullOrEmpty(n))) is { Length: > 0 } n ? n : null,
        });
}

using System.ComponentModel;
using ImapSmtpMcp.Mail;
using ImapSmtpMcp.OAuth;
using MailKit;
using MailKit.Net.Imap;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace ImapSmtpMcp.Tools;

/// <summary>
/// Changing the mailbox without sending anything: flags, moving, the trash, folders and drafts.
/// Nothing here deletes a message permanently; the trash is as far as it goes.
/// </summary>
[McpServerToolType]
[Authorize(Policy = OAuthConfiguration.WriteScope)]
public sealed class MailOrganizeTools {
    private readonly MailConnector _connector;
    private readonly McpOptions _options;

    public MailOrganizeTools(MailConnector connector, IOptions<McpOptions> options) {
        _connector = connector;
        _options = options.Value;
    }

    [McpServerTool(Name = "mail_set_flags", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Marks messages as read or unread, flagged (starred) or not, answered or not. Pass only the flags to change; omitted ones stay as they are.")]
    public Task<string> SetFlags(
        [Description("Message ids (up to 200).")] string[] ids,
        [Description("true: mark as read; false: mark as unread.")] bool? seen = null,
        [Description("true: flag (star); false: remove the flag.")] bool? flagged = null,
        [Description("true: mark as answered; false: as not answered.")] bool? answered = null,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        if (seen is null && flagged is null && answered is null) {
            throw new MailToolException("Pass at least one of seen, flagged or answered.");
        }
        var add = Flags(seen == true, flagged == true, answered == true);
        var remove = Flags(seen == false, flagged == false, answered == false);

        await using var session = await _connector.OpenAsync(cancellationToken);
        var changed = 0;
        foreach (var group in MessageBatches.Group(ids)) {
            var folder = await MessageBatches.OpenAsync(session, group, cancellationToken);
            var uids = MessageBatches.Uids(group);
            if (add != MessageFlags.None) {
                await folder.StoreAsync(uids, new StoreFlagsRequest(StoreAction.Add, add) { Silent = true }, cancellationToken);
            }
            if (remove != MessageFlags.None) {
                await folder.StoreAsync(uids, new StoreFlagsRequest(StoreAction.Remove, remove) { Silent = true }, cancellationToken);
            }
            changed += uids.Count;
        }
        return MessageViews.Serialize(new { changed, seen, flagged, answered });
    });

    [McpServerTool(Name = "mail_move", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Moves messages to another folder (name or role: inbox, archive, junk, ...). Returns the messages' new ids where the server reports them; the old ids are no longer valid.")]
    public Task<string> Move(
        [Description("Message ids (up to 200).")] string[] ids,
        [Description("Target folder name or role.")] string targetFolder,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        await using var session = await _connector.OpenAsync(cancellationToken);
        var target = await session.GetFolderAsync(targetFolder, cancellationToken);
        var result = await MoveAsync(session, ids, target, cancellationToken);
        return MessageViews.Serialize(new { targetFolder = target.FullName, moved = result.Count, newIds = result.Where(r => r is not null) });
    });

    [McpServerTool(Name = "mail_trash", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Moves messages to the trash folder, from where the user can restore them. Messages are never deleted permanently by this server.")]
    public Task<string> Trash(
        [Description("Message ids (up to 200).")] string[] ids,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        await using var session = await _connector.OpenAsync(cancellationToken);
        var trash = await session.GetSpecialFolderAsync(SpecialFolder.Trash, cancellationToken)
            ?? throw new MailToolException("This mailbox has no trash folder that could be found (configure Mail:Folders:Trash). Nothing was moved.");
        if (ids?.Select(MessageRef.Parse).Any(r => r.Folder.Equals(trash.FullName, StringComparison.OrdinalIgnoreCase)) == true) {
            throw new MailToolException("Some of the messages are already in the trash. This server does not delete permanently; the user can empty the trash.");
        }
        var result = await MoveAsync(session, ids, trash, cancellationToken);
        return MessageViews.Serialize(new { trashFolder = trash.FullName, moved = result.Count, newIds = result.Where(r => r is not null) });
    });

    [McpServerTool(Name = "mail_create_folder", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Creates a folder, at the top level or inside 'parent'.")]
    public Task<string> CreateFolder(
        [Description("Name of the new folder (one level, no separator).")] string name,
        [Description("Parent folder name or role; omit for the top level.")] string? parent = null,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        if (string.IsNullOrWhiteSpace(name)) {
            throw new MailToolException("Pass the folder name.");
        }
        await using var session = await _connector.OpenAsync(cancellationToken);
        var container = string.IsNullOrWhiteSpace(parent)
            ? session.Client.GetFolder(session.Client.PersonalNamespaces[0])
            : await session.GetFolderAsync(parent, cancellationToken);
        if (name.Contains(container.DirectorySeparator)) {
            throw new MailToolException($"The name may not contain '{container.DirectorySeparator}'; create nested folders one level at a time with 'parent'.");
        }
        var created = await container.CreateAsync(name.Trim(), isMessageFolder: true, cancellationToken)
            ?? throw new MailToolException("The server did not create the folder.");
        try {
            await created.SubscribeAsync(cancellationToken);
        }
        catch (ImapCommandException) {
            // Not every server supports subscriptions; the folder exists either way.
        }
        return MessageViews.Serialize(new { created = created.FullName });
    });

    [McpServerTool(Name = "mail_create_draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Saves a new message as a draft in the Drafts folder, without sending it. The user can review and send it from their mail client, or it can be sent with mail_send_draft.")]
    public Task<string> CreateDraft(
        [Description("Recipients, e.g. ['Erika Muster <erika@example.com>'].")] string[]? to = null,
        [Description("Cc recipients.")] string[]? cc = null,
        [Description("Bcc recipients.")] string[]? bcc = null,
        [Description("Subject.")] string? subject = null,
        [Description("The message as plain text.")] string? body = null,
        [Description("Optional HTML version of the message.")] string? bodyHtml = null,
        [Description("Files to attach.")] AttachmentInput[]? attachments = null,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        var message = new MessageComposer(_connector.Options).New(to, cc, bcc, subject, body, bodyHtml, attachments);
        await using var session = await _connector.OpenAsync(cancellationToken);
        return await SaveDraftAsync(session, message, cancellationToken);
    });

    [McpServerTool(Name = "mail_create_reply_draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Saves a reply to a message as a draft, addressed and threaded correctly (Re: subject, In-Reply-To, References), with the original quoted below. Nothing is sent.")]
    public Task<string> CreateReplyDraft(
        [Description("Id of the message to answer.")] string id,
        [Description("The reply as plain text (without the quote; it is added).")] string? body = null,
        [Description("Optional HTML version of the reply.")] string? bodyHtml = null,
        [Description("Reply to all recipients, not only the sender (default false).")] bool replyAll = false,
        [Description("Quote the original below the reply (default true).")] bool includeQuote = true,
        [Description("Files to attach.")] AttachmentInput[]? attachments = null,
        CancellationToken cancellationToken = default) => McpToolGuard.RunAsync(async () => {
        var reference = MessageRef.Parse(id);
        await using var session = await _connector.OpenAsync(cancellationToken);
        var folder = await session.OpenForAsync(reference, FolderAccess.ReadOnly, cancellationToken);
        var original = await MailReadTools.DownloadAsync(folder, reference.UniqueId, _options.MaxMessageBytes, cancellationToken);
        var message = new MessageComposer(_connector.Options).Reply(original, replyAll, body, bodyHtml, includeQuote, null, attachments);
        return await SaveDraftAsync(session, message, cancellationToken);
    });

    // ── helpers ───────────────────────────────────────────────────────────────

    private static MessageFlags Flags(bool seen, bool flagged, bool answered) =>
        (seen ? MessageFlags.Seen : MessageFlags.None)
        | (flagged ? MessageFlags.Flagged : MessageFlags.None)
        | (answered ? MessageFlags.Answered : MessageFlags.None);

    private static async Task<List<string?>> MoveAsync(MailSession session, string[]? ids, IMailFolder target, CancellationToken cancellationToken) {
        var result = new List<string?>();
        foreach (var group in MessageBatches.Group(ids)) {
            if (group.Key.Folder.Equals(target.FullName, StringComparison.OrdinalIgnoreCase)) {
                throw new MailToolException($"Some of the messages are already in '{target.FullName}'.");
            }
            var folder = await MessageBatches.OpenAsync(session, group, cancellationToken);
            var uids = MessageBatches.Uids(group);
            var map = await folder.MoveToAsync(uids, target, cancellationToken);
            foreach (var uid in uids) {
                result.Add(map.Destination.Count > 0 && map.Source.IndexOf(uid) is var i and >= 0 && i < map.Destination.Count
                    ? new MessageRef(target.FullName, map.Destination[i].Validity, map.Destination[i].Id).ToString()
                    : null);
            }
        }
        return result;
    }

    private static async Task<string> SaveDraftAsync(MailSession session, MimeKit.MimeMessage message, CancellationToken cancellationToken) {
        var drafts = await session.GetSpecialFolderAsync(SpecialFolder.Drafts, cancellationToken)
            ?? throw new MailToolException("This mailbox has no Drafts folder that could be found (configure Mail:Folders:Drafts).");
        var uid = await drafts.AppendAsync(new AppendRequest(message, MessageFlags.Draft | MessageFlags.Seen), cancellationToken);
        string? draftId = null;
        if (uid is { } u) {
            var validity = u.Validity;
            if (validity == 0) {
                await drafts.StatusAsync(StatusItems.UidValidity, cancellationToken);
                validity = drafts.UidValidity;
            }
            draftId = validity != 0 ? new MessageRef(drafts.FullName, validity, u.Id).ToString() : null;
        }
        return MessageViews.Serialize(new {
            draftId,
            folder = drafts.FullName,
            to = message.To.Mailboxes.Select(MessageViews.Format),
            cc = message.Cc.Mailboxes.Any() ? message.Cc.Mailboxes.Select(MessageViews.Format) : null,
            subject = message.Subject,
            note = draftId is null ? "Saved; the server did not report the draft's id (find it with mail_search in the drafts folder)." : null,
        });
    }
}

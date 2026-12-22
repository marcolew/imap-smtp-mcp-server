using ImapSmtpMcp.Mail;
using MailKit;

namespace ImapSmtpMcp.Tools;

/// <summary>Message ids grouped by folder, for the tools that act on several at once.</summary>
internal static class MessageBatches {
    public const int MaxIds = 200;

    public static List<IGrouping<(string Folder, uint UidValidity), MessageRef>> Group(string[]? ids) {
        if (ids is null || ids.Length == 0) {
            throw new MailToolException("Pass at least one message id in 'ids'.");
        }
        if (ids.Length > MaxIds) {
            throw new MailToolException($"At most {MaxIds} messages per call.");
        }
        return ids.Select(MessageRef.Parse).Distinct().GroupBy(r => (r.Folder, r.UidValidity)).ToList();
    }

    public static async Task<IMailFolder> OpenAsync(MailSession session, IGrouping<(string Folder, uint UidValidity), MessageRef> group,
        CancellationToken cancellationToken) =>
        await session.OpenForAsync(group.First(), FolderAccess.ReadWrite, cancellationToken);

    public static IList<UniqueId> Uids(IGrouping<(string Folder, uint UidValidity), MessageRef> group) =>
        group.Select(r => r.UniqueId).ToList();
}

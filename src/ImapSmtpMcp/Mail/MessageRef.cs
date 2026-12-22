using System.Globalization;
using MailKit;

namespace ImapSmtpMcp.Mail;

/// <summary>
/// Names one message: its folder, the folder's UIDVALIDITY and the message's UID, written as
/// <c>uidValidity:uid:folder</c>, e.g. <c>1712345678:4711:INBOX</c>.
/// </summary>
/// <remarks>
/// A UID alone is not enough: it is only unique within a folder, and only as long as the folder's
/// UIDVALIDITY stays the same. Carrying UIDVALIDITY lets the server refuse a stale id instead of
/// silently acting on a different message. The folder comes last because folder names may contain
/// colons; the two numbers never do.
/// </remarks>
public readonly record struct MessageRef(string Folder, uint UidValidity, uint Uid) {
    public UniqueId UniqueId => new(UidValidity, Uid);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{UidValidity}:{Uid}:{Folder}");

    public static MessageRef Create(IMailFolder folder, UniqueId uid) =>
        new(folder.FullName, folder.UidValidity, uid.Id);

    public static bool TryParse(string? value, out MessageRef result) {
        result = default;
        if (string.IsNullOrWhiteSpace(value)) {
            return false;
        }
        var parts = value.Trim().Split(':', 3);
        if (parts.Length != 3
            || !uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var validity)
            || !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var uid)
            || uid == 0
            || parts[2].Length == 0) {
            return false;
        }
        result = new MessageRef(parts[2], validity, uid);
        return true;
    }

    public static MessageRef Parse(string? value) =>
        TryParse(value, out var result)
            ? result
            : throw new MailToolException(
                $"'{value}' is not a message id. Use the 'id' of a result of mail_search, e.g. '1712345678:4711:INBOX'.");
}

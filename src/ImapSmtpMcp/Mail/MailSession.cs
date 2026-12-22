using MailKit;
using MailKit.Net.Imap;

namespace ImapSmtpMcp.Mail;

/// <summary>One authenticated IMAP connection, with folder lookup by name or role.</summary>
public sealed class MailSession : IAsyncDisposable {
    /// <summary>Folder names in common use, per role, tried when the server announces no SPECIAL-USE.</summary>
    private static readonly Dictionary<SpecialFolder, string[]> WellKnownNames = new() {
        [SpecialFolder.Sent] = ["Sent", "Sent Items", "Sent Messages", "Sent Mail", "Gesendet", "Gesendete Objekte", "Gesendete Elemente", "Gesendete Nachrichten"],
        [SpecialFolder.Drafts] = ["Drafts", "Draft", "Entwürfe", "Entwurf"],
        [SpecialFolder.Trash] = ["Trash", "Deleted Items", "Deleted Messages", "Bin", "Papierkorb", "Gelöschte Elemente", "Gelöschte Objekte"],
        [SpecialFolder.Junk] = ["Junk", "Spam", "Junk E-Mail", "Junk-E-Mail", "Junk Email", "Bulk Mail"],
        [SpecialFolder.Archive] = ["Archive", "Archiv", "All Mail"],
    };

    private readonly MailOptions _options;
    private IList<IMailFolder>? _allFolders;

    public MailSession(ImapClient client, MailOptions options) {
        Client = client;
        _options = options;
    }

    public ImapClient Client { get; }

    public async Task<IList<IMailFolder>> GetAllFoldersAsync(CancellationToken cancellationToken) {
        if (_allFolders is null) {
            var folders = new List<IMailFolder>();
            foreach (var ns in Client.PersonalNamespaces) {
                folders.AddRange(await Client.GetFoldersAsync(ns, StatusItems.None, subscribedOnly: false, cancellationToken));
            }
            if (!folders.Any(f => f.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase))) {
                folders.Insert(0, Client.Inbox);
            }
            _allFolders = folders;
        }
        return _allFolders;
    }

    /// <summary>
    /// A folder by full name, or by role: inbox, sent, drafts, trash, junk (or spam), archive.
    /// </summary>
    public async Task<IMailFolder> GetFolderAsync(string? nameOrRole, CancellationToken cancellationToken) {
        var name = string.IsNullOrWhiteSpace(nameOrRole) ? "INBOX" : nameOrRole.Trim();
        if (name.Equals("inbox", StringComparison.OrdinalIgnoreCase)) {
            return Client.Inbox;
        }
        if (RoleOf(name) is { } role) {
            return await GetSpecialFolderAsync(role, cancellationToken)
                ?? throw new MailToolException(
                    $"This mailbox has no {name} folder that could be found. Call mail_list_folders and pass the folder's full name.");
        }

        var folders = await GetAllFoldersAsync(cancellationToken);
        var match = folders.FirstOrDefault(f => f.FullName.Equals(name, StringComparison.Ordinal))
            ?? folders.FirstOrDefault(f => f.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new MailToolException(
            $"There is no folder '{name}'. Call mail_list_folders for the folder names, or use a role: inbox, sent, drafts, trash, junk, archive.");
    }

    /// <summary>The folder for a role: configured name, then SPECIAL-USE, then a usual name. Null if none.</summary>
    public async Task<IMailFolder?> GetSpecialFolderAsync(SpecialFolder role, CancellationToken cancellationToken) {
        var configured = role switch {
            SpecialFolder.Sent => _options.Folders.Sent,
            SpecialFolder.Drafts => _options.Folders.Drafts,
            SpecialFolder.Trash => _options.Folders.Trash,
            SpecialFolder.Junk => _options.Folders.Junk,
            SpecialFolder.Archive => _options.Folders.Archive,
            _ => null,
        };
        var folders = await GetAllFoldersAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(configured)) {
            return folders.FirstOrDefault(f => f.FullName.Equals(configured, StringComparison.OrdinalIgnoreCase))
                ?? throw new MailToolException($"The configured {role} folder '{configured}' does not exist on the server. Tell the user to correct Mail:Folders:{role}.");
        }

        var attribute = AttributeOf(role);
        var bySpecialUse = folders.FirstOrDefault(f => f.Attributes.HasFlag(attribute));
        if (bySpecialUse is not null) {
            return bySpecialUse;
        }

        foreach (var candidate in WellKnownNames[role]) {
            var byName = folders.FirstOrDefault(f => f.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (byName is not null) {
                return byName;
            }
        }
        return null;
    }

    /// <summary>The role of a folder, for listings: inbox, sent, drafts, trash, junk, archive or null.</summary>
    public string? RoleName(IMailFolder folder, IReadOnlyDictionary<SpecialFolder, IMailFolder?> special) {
        if (folder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) {
            return "inbox";
        }
        foreach (var (role, match) in special) {
            if (match is not null && match.FullName == folder.FullName) {
                return role.ToString().ToLowerInvariant();
            }
        }
        return null;
    }

    public async Task<IReadOnlyDictionary<SpecialFolder, IMailFolder?>> GetSpecialFoldersAsync(CancellationToken cancellationToken) {
        var result = new Dictionary<SpecialFolder, IMailFolder?>();
        foreach (var role in WellKnownNames.Keys) {
            try {
                result[role] = await GetSpecialFolderAsync(role, cancellationToken);
            }
            catch (MailToolException) {
                result[role] = null;
            }
        }
        return result;
    }

    /// <summary>Opens a folder and checks that a message id still refers to the same folder generation.</summary>
    public async Task<IMailFolder> OpenForAsync(MessageRef reference, FolderAccess access, CancellationToken cancellationToken) {
        var folder = await GetFolderAsync(reference.Folder, cancellationToken);
        await folder.OpenAsync(access, cancellationToken);
        if (folder.UidValidity != reference.UidValidity) {
            throw new MailToolException(
                $"The message id {reference} is out of date: the folder '{folder.FullName}' was rebuilt on the server. Search again for a current id.");
        }
        return folder;
    }

    private static SpecialFolder? RoleOf(string name) => name.ToLowerInvariant() switch {
        "sent" => SpecialFolder.Sent,
        "drafts" => SpecialFolder.Drafts,
        "trash" => SpecialFolder.Trash,
        "junk" or "spam" => SpecialFolder.Junk,
        "archive" => SpecialFolder.Archive,
        _ => null,
    };

    private static FolderAttributes AttributeOf(SpecialFolder role) => role switch {
        SpecialFolder.Sent => FolderAttributes.Sent,
        SpecialFolder.Drafts => FolderAttributes.Drafts,
        SpecialFolder.Trash => FolderAttributes.Trash,
        SpecialFolder.Junk => FolderAttributes.Junk,
        SpecialFolder.Archive => FolderAttributes.Archive,
        _ => FolderAttributes.None,
    };

    public async ValueTask DisposeAsync() {
        try {
            if (Client.IsConnected) {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Client.DisconnectAsync(quit: true, timeout.Token);
            }
        }
        catch (Exception) {
            // The work is done; a failed LOGOUT changes nothing.
        }
        finally {
            Client.Dispose();
        }
    }
}

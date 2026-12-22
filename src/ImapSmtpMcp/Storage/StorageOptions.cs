namespace ImapSmtpMcp.Storage;

/// <summary>Where this host keeps its state, bound from the "Storage" section.</summary>
public sealed class StorageOptions {
    public const string SectionName = "Storage";

    /// <summary>
    /// Directory for the SQLite database and the generated token certificates. Mount it as a
    /// volume in a container: losing it signs every client out and removes the local account.
    /// </summary>
    public string DataDirectory { get; set; } = "data";

    public string DatabasePath => Path.Combine(FullDataDirectory, "imap-smtp-mcp.db");

    public string FullDataDirectory => Path.GetFullPath(DataDirectory);
}

namespace ImapSmtpMcp.Mail;

/// <summary>
/// A failure the caller can understand and act on. Its message reaches the MCP client verbatim;
/// every other exception is redacted to a generic error and only logged.
/// </summary>
public sealed class MailToolException(string message) : Exception(message);

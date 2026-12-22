using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace ImapSmtpMcp.Accounts;

/// <summary>
/// The secret the setup page asks for before it creates the account. Without it, whoever reached
/// a freshly started server first could claim the mailbox.
/// </summary>
public sealed class SetupToken {
    public SetupToken(IOptions<AccountOptions> options) {
        Value = string.IsNullOrWhiteSpace(options.Value.SetupToken)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()
            : options.Value.SetupToken!.Trim();
        IsGenerated = string.IsNullOrWhiteSpace(options.Value.SetupToken);
    }

    public string Value { get; }

    public bool IsGenerated { get; }

    public bool Matches(string? presented) =>
        presented is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(presented.Trim()), Encoding.UTF8.GetBytes(Value));
}

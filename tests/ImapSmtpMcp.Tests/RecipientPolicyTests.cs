using ImapSmtpMcp.Mail;
using MimeKit;

namespace ImapSmtpMcp.Tests;

public class RecipientPolicyTests {
    private static MimeMessage To(params string[] addresses) {
        var message = new MimeMessage();
        foreach (var address in addresses) {
            message.To.Add(MailboxAddress.Parse(address));
        }
        return message;
    }

    [Fact]
    public void A_message_needs_a_recipient() =>
        Assert.Throws<MailToolException>(() => RecipientPolicy.Enforce(To(), new MailOptions.SendOptions()));

    [Fact]
    public void The_recipient_limit_counts_to_cc_and_bcc() {
        var message = To("a@x.de", "b@x.de");
        message.Bcc.Add(MailboxAddress.Parse("c@x.de"));
        Assert.Throws<MailToolException>(() => RecipientPolicy.Enforce(message, new MailOptions.SendOptions { MaxRecipients = 2 }));
    }

    [Fact]
    public void The_domain_allowlist_is_enforced() {
        var options = new MailOptions.SendOptions { AllowedRecipientDomains = ["example.com", ".partner.net"] };
        RecipientPolicy.Enforce(To("a@example.com", "b@eu.partner.net", "c@partner.net"), options);
        var refused = Assert.Throws<MailToolException>(() => RecipientPolicy.Enforce(To("a@example.com", "eve@evil.com"), options));
        Assert.Contains("eve@evil.com", refused.Message);
        Assert.DoesNotContain("a@example.com,", refused.Message);
    }

    [Theory]
    [InlineData("example.com", "example.com", true)]
    [InlineData("EXAMPLE.com", "example.com", true)]
    [InlineData("sub.example.com", "example.com", false)]
    [InlineData("sub.example.com", ".example.com", true)]
    [InlineData("badexample.com", ".example.com", false)]
    public void Domains_match_exactly_or_by_leading_dot(string domain, string allowed, bool expected) =>
        Assert.Equal(expected, RecipientPolicy.IsAllowed(domain, [allowed]));
}

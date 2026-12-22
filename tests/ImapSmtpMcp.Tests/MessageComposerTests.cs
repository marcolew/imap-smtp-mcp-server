using System.Text;
using ImapSmtpMcp.Mail;
using MimeKit;

namespace ImapSmtpMcp.Tests;

public class MessageComposerTests {
    private static MailOptions Options(Action<MailOptions>? configure = null) {
        var options = new MailOptions {
            Address = "office@example.com",
            DisplayName = "Example Office",
            Aliases = ["info@example.com"],
        };
        configure?.Invoke(options);
        return options;
    }

    private static MimeMessage Original(Action<MimeMessage>? configure = null) {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Bob", "bob@customer.org"));
        message.To.Add(new MailboxAddress("Office", "office@example.com"));
        message.To.Add(new MailboxAddress("Carol", "carol@customer.org"));
        message.Cc.Add(new MailboxAddress("Info", "INFO@example.com"));
        message.Cc.Add(new MailboxAddress("Dave", "dave@partner.net"));
        message.Subject = "Anfrage P-200";
        message.MessageId = "orig@customer.org";
        message.References.Add("root@customer.org");
        message.Date = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(1));
        message.Body = new TextPart("plain") { Text = "Bitte Angebot.\nDanke" };
        configure?.Invoke(message);
        return message;
    }

    [Fact]
    public void A_reply_goes_to_the_sender_and_is_threaded() {
        var reply = new MessageComposer(Options()).Reply(Original(), replyAll: false, "Gerne.", null, includeQuote: true, null, null);

        Assert.Equal(["bob@customer.org"], reply.To.Mailboxes.Select(m => m.Address));
        Assert.Empty(reply.Cc);
        Assert.Equal("Re: Anfrage P-200", reply.Subject);
        Assert.Equal("orig@customer.org", reply.InReplyTo);
        Assert.Equal(["root@customer.org", "orig@customer.org"], reply.References);
        Assert.Equal("office@example.com", reply.From.Mailboxes.Single().Address);
        Assert.Contains("Gerne.", reply.TextBody);
        Assert.Contains("On 2026-12-01 09:30, Bob <bob@customer.org> wrote:", reply.TextBody);
        Assert.Contains("> Bitte Angebot.", reply.TextBody);
    }

    [Fact]
    public void Reply_all_leaves_out_the_mailbox_and_its_aliases() {
        var reply = new MessageComposer(Options()).Reply(Original(), replyAll: true, "Gerne.", null, includeQuote: false, null, null);

        Assert.Equal(["bob@customer.org"], reply.To.Mailboxes.Select(m => m.Address));
        Assert.Equal(["carol@customer.org", "dave@partner.net"], reply.Cc.Mailboxes.Select(m => m.Address));
        Assert.DoesNotContain("wrote:", reply.TextBody);
    }

    [Fact]
    public void Reply_to_header_wins_over_from() {
        var original = Original(m => m.ReplyTo.Add(new MailboxAddress("Support", "support@customer.org")));
        var reply = new MessageComposer(Options()).Reply(original, false, "x", null, false, null, null);
        Assert.Equal(["support@customer.org"], reply.To.Mailboxes.Select(m => m.Address));
    }

    [Fact]
    public void Replying_to_an_own_sent_message_writes_to_its_recipients_again() {
        var sent = Original(m => {
            m.From.Clear();
            m.From.Add(new MailboxAddress("Office", "office@example.com"));
            m.To.Clear();
            m.To.Add(new MailboxAddress("Bob", "bob@customer.org"));
        });
        var reply = new MessageComposer(Options()).Reply(sent, false, "Nachfrage", null, false, null, null);
        Assert.Equal(["bob@customer.org"], reply.To.Mailboxes.Select(m => m.Address));
    }

    [Theory]
    [InlineData("AW: Anfrage", "AW: Anfrage")]
    [InlineData("re: Anfrage", "re: Anfrage")]
    [InlineData("Anfrage", "Re: Anfrage")]
    [InlineData("", "Re:")]
    public void Reply_subjects_are_prefixed_once(string subject, string expected) {
        Assert.Equal(expected, MessageComposer.Prefixed(subject, "Re:", ["re:", "aw:"]));
    }

    [Fact]
    public void A_forward_carries_the_original_and_its_attachments() {
        var original = Original(m => {
            var builder = new BodyBuilder { TextBody = "Anbei die Rechnung." };
            builder.Attachments.Add("rechnung.pdf", Encoding.ASCII.GetBytes("%PDF-1.4"), new ContentType("application", "pdf"));
            m.Body = builder.ToMessageBody();
        });
        var forward = new MessageComposer(Options()).Forward(original, ["buchhaltung@example.com"], null, "Bitte buchen.", true, null);

        Assert.Equal("Fwd: Anfrage P-200", forward.Subject);
        Assert.StartsWith("Bitte buchen.", forward.TextBody);
        Assert.Contains("---------- Forwarded message ----------", forward.TextBody);
        Assert.Contains("Anbei die Rechnung.", forward.TextBody);
        Assert.Equal(["rechnung.pdf"], forward.Attachments.OfType<MimePart>().Select(p => p.FileName));
    }

    [Fact]
    public void The_signature_is_appended_to_new_messages() {
        var message = new MessageComposer(Options(o => o.Send.Signature = "Example Ltd.\nPhone 123"))
            .New(["a@b.de"], null, null, "Hallo", "Text", null, null);
        Assert.Equal("Text\n\n-- \nExample Ltd.\nPhone 123\n", message.TextBody!.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Html_without_text_gets_a_text_part_derived_from_it() {
        var message = new MessageComposer(Options()).New(["a@b.de"], null, null, "Hallo", null, "<p>Guten <b>Tag</b></p>", null);
        Assert.Equal("Guten Tag", message.TextBody!.Trim());
        Assert.Contains("<b>Tag</b>", message.HtmlBody);
    }

    [Fact]
    public void Attachments_are_decoded_from_base64_and_data_urls() {
        var message = new MessageComposer(Options()).New(["a@b.de"], null, null, "Hallo", "Text", null, [
            new AttachmentInput { FileName = "a.txt", ContentBase64 = Convert.ToBase64String("Hallo"u8.ToArray()) },
            new AttachmentInput { FileName = "../../b.csv", ContentBase64 = "data:text/csv;base64," + Convert.ToBase64String("x;y"u8.ToArray()), ContentType = "text/csv" },
        ]);
        var parts = message.Attachments.OfType<MimePart>().ToList();
        Assert.Equal(["a.txt", "b.csv"], parts.Select(p => p.FileName));
        Assert.Equal("text/csv", parts[1].ContentType.MimeType);
    }

    [Fact]
    public void Oversized_attachments_are_refused() {
        var composer = new MessageComposer(Options(o => o.Send.MaxAttachmentBytes = 10));
        Assert.Throws<MailToolException>(() => composer.New(["a@b.de"], null, null, "x", "y", null,
            [new AttachmentInput { FileName = "big.bin", ContentBase64 = Convert.ToBase64String(new byte[11]) }]));
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("nobody")]
    public void Invalid_addresses_are_refused(string address) {
        Assert.Throws<MailToolException>(() => new MessageComposer(Options()).New([address], null, null, "x", "y", null, null));
    }

    [Fact]
    public void A_message_without_text_is_refused() {
        Assert.Throws<MailToolException>(() => new MessageComposer(Options()).New(["a@b.de"], null, null, "x", " ", null, null));
    }

    [Fact]
    public void Without_a_configured_address_nothing_is_composed() {
        Assert.Throws<MailToolException>(() => new MessageComposer(new MailOptions()).New(["a@b.de"], null, null, "x", "y", null, null));
    }

    [Fact]
    public void Message_ids_use_the_mailbox_domain() {
        var message = new MessageComposer(Options()).New(["a@b.de"], null, null, "x", "y", null, null);
        Assert.EndsWith("@example.com", message.MessageId);
    }
}

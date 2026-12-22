using ImapSmtpMcp.Mail;

namespace ImapSmtpMcp.Tests;

public class MessageRefTests {
    [Fact]
    public void Round_trips_through_its_string_form() {
        var reference = new MessageRef("INBOX", 1712345678, 4711);
        Assert.Equal("1712345678:4711:INBOX", reference.ToString());
        Assert.Equal(reference, MessageRef.Parse(reference.ToString()));
    }

    [Fact]
    public void Keeps_colons_in_folder_names() {
        var parsed = MessageRef.Parse("5:9:Projekte:2026:Angebote");
        Assert.Equal("Projekte:2026:Angebote", parsed.Folder);
        Assert.Equal(5u, parsed.UidValidity);
        Assert.Equal(9u, parsed.Uid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("INBOX")]
    [InlineData("1:2")]
    [InlineData("a:2:INBOX")]
    [InlineData("1:0:INBOX")]
    [InlineData("1:2:")]
    [InlineData("-1:2:INBOX")]
    public void Rejects_anything_else(string? value) {
        Assert.False(MessageRef.TryParse(value, out _));
        Assert.Throws<MailToolException>(() => MessageRef.Parse(value));
    }
}

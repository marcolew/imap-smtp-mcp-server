using ImapSmtpMcp.Mail;

namespace ImapSmtpMcp.Tests;

public class HtmlTextTests {
    [Fact]
    public void Turns_blocks_and_breaks_into_lines_and_decodes_entities() {
        var text = HtmlText.ToText("<p>Sehr geehrte Damen &amp; Herren,</p><p>Zeile&nbsp;1<br>Zeile 2</p>");
        Assert.Equal("Sehr geehrte Damen & Herren,\nZeile 1\nZeile 2", text);
    }

    [Fact]
    public void Drops_script_style_and_head() {
        var text = HtmlText.ToText("<html><head><title>T</title><style>p{color:red}</style></head><body><script>alert(1)</script><p>Inhalt</p></body></html>");
        Assert.Equal("Inhalt", text);
    }

    [Fact]
    public void Keeps_link_targets_that_differ_from_the_text() {
        var text = HtmlText.ToText("<p>Rechnung <a href=\"https://example.org/inv/1\">online ansehen</a></p>");
        Assert.Equal("Rechnung online ansehen (https://example.org/inv/1)", text);
    }

    [Fact]
    public void Does_not_repeat_a_link_whose_text_is_the_target() {
        Assert.Equal("https://example.org", HtmlText.ToText("<a href=\"https://example.org/\">https://example.org</a>"));
    }

    [Fact]
    public void Lists_get_dashes_and_blank_lines_are_squeezed() {
        var text = HtmlText.ToText("<ul><li>Eins</li><li>Zwei</li></ul><div></div><div></div><p>Ende</p>");
        Assert.Equal("- Eins\n- Zwei\nEnde", text);
    }

    [Fact]
    public void Empty_input_gives_empty_text() {
        Assert.Equal("", HtmlText.ToText(null));
        Assert.Equal("", HtmlText.ToText("   "));
    }
}

using ImapSmtpMcp.Mail;

namespace ImapSmtpMcp.Tests;

public class SearchFilterTests {
    [Fact]
    public void Dates_must_be_iso() {
        var error = Assert.Throws<MailToolException>(() => new SearchFilter(Since: "21.12.2026").ToQuery());
        Assert.Contains("'since'", error.Message);
    }

    [Fact]
    public void Every_filter_combines_into_one_query() {
        var query = new SearchFilter("Angebot", "bob", "carol", "P-200", "2026-01-01", "2026-12-31", true, true, true).ToQuery();
        Assert.NotNull(query);
    }
}

using System.Globalization;
using MailKit.Search;

namespace ImapSmtpMcp.Mail;

/// <summary>The search criteria mail_search accepts, and their IMAP SEARCH form.</summary>
public sealed record SearchFilter(
    string? Text = null,
    string? From = null,
    string? To = null,
    string? Subject = null,
    string? Since = null,
    string? Until = null,
    bool UnreadOnly = false,
    bool FlaggedOnly = false,
    bool UnansweredOnly = false) {

    public SearchQuery ToQuery() {
        SearchQuery query = SearchQuery.All;
        if (!string.IsNullOrWhiteSpace(Text)) {
            query = query.And(SearchQuery.MessageContains(Text.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(From)) {
            query = query.And(SearchQuery.FromContains(From.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(To)) {
            // "To" in the everyday sense: the address may be in To or Cc.
            query = query.And(SearchQuery.ToContains(To.Trim()).Or(SearchQuery.CcContains(To.Trim())));
        }
        if (!string.IsNullOrWhiteSpace(Subject)) {
            query = query.And(SearchQuery.SubjectContains(Subject.Trim()));
        }
        if (ParseDate(Since, nameof(Since)) is { } since) {
            query = query.And(SearchQuery.DeliveredAfter(since));       // SINCE: on or after
        }
        if (ParseDate(Until, nameof(Until)) is { } until) {
            query = query.And(SearchQuery.DeliveredBefore(until.AddDays(1)));   // BEFORE: strictly before
        }
        if (UnreadOnly) {
            query = query.And(SearchQuery.NotSeen);
        }
        if (FlaggedOnly) {
            query = query.And(SearchQuery.Flagged);
        }
        if (UnansweredOnly) {
            query = query.And(SearchQuery.NotAnswered);
        }
        return query;
    }

    internal static DateTime? ParseDate(string? value, string name) {
        if (string.IsNullOrWhiteSpace(value)) {
            return null;
        }
        return DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new MailToolException($"'{value}' in '{char.ToLowerInvariant(name[0])}{name[1..]}' is not a date; use yyyy-MM-dd.");
    }
}

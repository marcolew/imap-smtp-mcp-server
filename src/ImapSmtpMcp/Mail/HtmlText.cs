using System.Text;
using System.Text.RegularExpressions;
using MimeKit.Text;

namespace ImapSmtpMcp.Mail;

/// <summary>Turns an HTML mail body into readable plain text for a model.</summary>
/// <remarks>
/// Built on MimeKit's HTML tokenizer rather than regular expressions: it decodes entities and
/// copes with the malformed markup mail clients produce. Block elements become line breaks, list
/// items get a dash, links keep their target when it differs from the text, and script, style and
/// head content is dropped entirely.
/// </remarks>
public static partial class HtmlText {
    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase) {
        "p", "div", "section", "article", "header", "footer", "table", "tr", "ul", "ol",
        "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "hr", "address", "center",
    };

    private static readonly HashSet<string> SkippedTags = new(StringComparer.OrdinalIgnoreCase) {
        "script", "style", "head", "title", "noscript", "template",
    };

    public static string ToText(string? html) {
        if (string.IsNullOrWhiteSpace(html)) {
            return "";
        }

        var output = new StringBuilder(html.Length / 2);
        var tokenizer = new HtmlTokenizer(new StringReader(html));
        var skipDepth = 0;
        string? pendingHref = null;
        var linkTextStart = 0;

        while (tokenizer.ReadNextToken(out var token)) {
            switch (token) {
                case HtmlTagToken tag:
                    var name = tag.Name;
                    if (SkippedTags.Contains(name)) {
                        if (tag.IsEmptyElement) {
                            break;
                        }
                        skipDepth += tag.IsEndTag ? -1 : 1;
                        skipDepth = Math.Max(0, skipDepth);
                        break;
                    }
                    if (skipDepth > 0) {
                        break;
                    }
                    if (name.Equals("br", StringComparison.OrdinalIgnoreCase)) {
                        output.Append('\n');
                    }
                    else if (name.Equals("li", StringComparison.OrdinalIgnoreCase) && !tag.IsEndTag) {
                        NewLine(output);
                        output.Append("- ");
                    }
                    else if (name.Equals("td", StringComparison.OrdinalIgnoreCase) || name.Equals("th", StringComparison.OrdinalIgnoreCase)) {
                        if (tag.IsEndTag) {
                            output.Append('\t');
                        }
                    }
                    else if (name.Equals("a", StringComparison.OrdinalIgnoreCase)) {
                        if (!tag.IsEndTag) {
                            pendingHref = tag.Attributes.FirstOrDefault(a => a.Id == HtmlAttributeId.Href)?.Value;
                            linkTextStart = output.Length;
                        }
                        else if (pendingHref is not null) {
                            var text = output.ToString(linkTextStart, output.Length - linkTextStart).Trim();
                            if (IsWorthShowing(pendingHref, text)) {
                                output.Append(" (").Append(pendingHref).Append(')');
                            }
                            pendingHref = null;
                        }
                    }
                    else if (name.Equals("img", StringComparison.OrdinalIgnoreCase)) {
                        var alt = tag.Attributes.FirstOrDefault(a => a.Id == HtmlAttributeId.Alt)?.Value;
                        if (!string.IsNullOrWhiteSpace(alt)) {
                            output.Append('[').Append(alt.Trim()).Append(']');
                        }
                    }
                    else if (BlockTags.Contains(name)) {
                        NewLine(output);
                        if (!tag.IsEndTag && name.Equals("blockquote", StringComparison.OrdinalIgnoreCase)) {
                            output.Append("> ");
                        }
                    }
                    break;

                case HtmlDataToken data when skipDepth == 0:
                    output.Append(CollapseWhitespace().Replace(data.Data, " "));
                    break;
            }
        }

        return Tidy(output.ToString());
    }

    private static bool IsWorthShowing(string href, string text) =>
        href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(href.TrimEnd('/'), text.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        && !href.Contains(text, StringComparison.OrdinalIgnoreCase);

    private static void NewLine(StringBuilder output) {
        if (output.Length > 0 && output[^1] != '\n') {
            output.Append('\n');
        }
    }

    /// <summary>Trims each line and squeezes runs of blank lines to one.</summary>
    private static string Tidy(string text) {
        var lines = text.Replace('\u00A0', ' ').Split('\n').Select(line => line.Trim(' ', '\t'));
        var result = new StringBuilder();
        var blank = 0;
        foreach (var line in lines) {
            if (line.Length == 0) {
                if (++blank > 1 || result.Length == 0) {
                    continue;
                }
            }
            else {
                blank = 0;
            }
            result.Append(line).Append('\n');
        }
        return result.ToString().Trim();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWhitespace();
}

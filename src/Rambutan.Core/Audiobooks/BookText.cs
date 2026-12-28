using System.Net;
using System.Text;

namespace Rambutan.Core.Audiobooks;

public static class BookText
{
    private const int MaxLength = 20_000;

    /// <summary>
    /// A description as text to show: the servers pass on what the book's metadata
    /// holds, often HTML. Paragraphs and list items keep their lines, no markup is
    /// left, and nothing in it is ever loaded or run.
    /// </summary>
    public static string Plain(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "";
        var text = new StringBuilder(Math.Min(html.Length, MaxLength));
        var isMarkup = html.Contains("</", StringComparison.Ordinal) || html.Contains("<p", StringComparison.OrdinalIgnoreCase)
            || html.Contains("<br", StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i < html.Length && text.Length < MaxLength; i++)
        {
            var c = html[i];
            if (c == '<' && i + 1 < html.Length && (char.IsAsciiLetter(html[i + 1]) || html[i + 1] is '/' or '!'))
            {
                var end = html.IndexOf('>', i);
                if (end < 0)
                    break;
                var name = TagName(html.AsSpan(i + 1, end - i - 1));
                if (name is "script" or "style" && html[i + 1] != '/')
                {
                    var close = html.IndexOf("</" + name, end, StringComparison.OrdinalIgnoreCase);
                    if (close < 0)
                        break;
                    end = html.IndexOf('>', close);
                    if (end < 0)
                        break;
                }
                else if (name is "br" or "li" or "tr")
                {
                    text.Append('\n');
                    if (name == "li" && html[i + 1] != '/')
                        text.Append("• ");
                }
                else if (name is "p" or "div" or "ul" or "ol" or "h1" or "h2" or "h3" or "h4" or "blockquote")
                {
                    text.Append("\n\n");
                }
                i = end;
            }
            // In HTML a line break in the source is only a space.
            else if (isMarkup && c is '\r' or '\n')
            {
                text.Append(' ');
            }
            else
            {
                text.Append(c);
            }
        }
        return Tidy(WebUtility.HtmlDecode(text.ToString()));
    }

    private static string TagName(ReadOnlySpan<char> tag)
    {
        tag = tag.TrimStart('/');
        var length = 0;
        while (length < tag.Length && char.IsAsciiLetterOrDigit(tag[length]))
            length++;
        return tag[..length].ToString().ToLowerInvariant();
    }

    /// <summary>Lines without spaces at their ends, and at most one empty between two.</summary>
    private static string Tidy(string text)
    {
        var tidy = new StringBuilder(text.Length);
        var empty = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length == 0 || line == "•")
            {
                empty++;
                continue;
            }
            if (tidy.Length > 0)
                tidy.Append(empty > 0 ? "\n\n" : "\n");
            tidy.Append(line);
            empty = 0;
        }
        return tidy.ToString();
    }
}

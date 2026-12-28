using System.Net;
using System.Text;

namespace Rambutan.Core.Podcasts;

/// <summary>An address inside a text.</summary>
public readonly record struct NotesLink(int Start, int Length, string Url);

/// <summary>
/// Show notes as plain text. Each text is read once from start to end, with no
/// regular expression, since a feed can hold anything.
/// </summary>
public static class NotesText
{
    public const int MaxLength = 50_000;

    /// <summary>A feed's HTML as text: paragraphs and line breaks stay, list items get
    /// a bullet, a link keeps its address after its text, and tags, scripts and
    /// styles go. Text without tags keeps its own lines. Null when nothing is left.</summary>
    public static string? FromHtml(string? html, int maxLength = MaxLength)
    {
        if (string.IsNullOrWhiteSpace(html))
            return null;

        var writer = new Writer(keepLines: !HasBlocks(html), maxLength);
        var i = 0;
        string? href = null;
        var linkStart = 0;
        while (i < html.Length && !writer.IsFull)
        {
            var open = html.IndexOf('<', i);
            if (open < 0)
            {
                writer.Text(html.AsSpan(i));
                break;
            }
            // "a < b" isn't a tag.
            if (open + 1 >= html.Length || !(char.IsAsciiLetter(html[open + 1]) || html[open + 1] is '/' or '!' or '?'))
            {
                writer.Text(html.AsSpan(i, open + 1 - i));
                i = open + 1;
                continue;
            }
            writer.Text(html.AsSpan(i, open - i));
            if (html.AsSpan(open).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3;
                continue;
            }
            var close = html.IndexOf('>', open);
            if (close < 0)
                break;
            var tag = html.AsSpan(open + 1, close - open - 1);
            i = close + 1;
            var isEnd = tag.Length > 0 && tag[0] == '/';
            var name = NameOf(isEnd ? tag[1..] : tag);
            switch (name)
            {
                case "script" or "style" or "head" or "title" or "iframe" or "object" when !isEnd:
                    var hidden = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                    i = hidden < 0 ? html.Length : hidden;
                    break;
                case "br":
                    writer.Line();
                    break;
                case "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "ul" or "ol" or "blockquote" or "hr" or "table" or "pre":
                    writer.Paragraph();
                    break;
                case "div" or "tr" or "section" or "article" or "dt" or "dd":
                    writer.NewLine();
                    break;
                case "li":
                    writer.NewLine();
                    if (!isEnd)
                        writer.Bullet();
                    break;
                case "td" or "th":
                    writer.Text(" ");
                    break;
                case "a" when !isEnd:
                    href = WebAddress.Clean(WebUtility.HtmlDecode(Attribute(tag, "href")));
                    linkStart = writer.Length;
                    break;
                case "a":
                    if (href is not null)
                        writer.Address(href, linkStart);
                    href = null;
                    break;
            }
        }
        return writer.Finish();
    }

    /// <summary>A title or a name: one line, no tags.</summary>
    public static string? OneLine(string? html, int maxLength = 500)
    {
        if (FromHtml(html, maxLength) is not { } text)
            return null;
        return text.Contains('\n') ? string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) : text;
    }

    /// <summary>The http and https addresses in a text, in order, without the
    /// punctuation that follows them.</summary>
    public static IReadOnlyList<NotesLink> Links(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        var links = new List<NotesLink>();
        var from = 0;
        while (from < text.Length && text.IndexOf("http", from, StringComparison.OrdinalIgnoreCase) is >= 0 and var start)
        {
            from = start + 4;
            var rest = text.AsSpan(start);
            if (!rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                continue;
            var end = start;
            var openBrackets = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('<' or '>' or '"' or '“' or '”'))
            {
                if (text[end] == '(')
                    openBrackets++;
                // The bracket around "(https://…)" isn't the address's.
                else if (text[end] == ')' && --openBrackets < 0)
                    break;
                end++;
            }
            while (end > start && text[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or ']' or '’' or '…')
                end--;
            if (WebAddress.Clean(text[start..end]) is { } url)
                links.Add(new(start, end - start, url));
            from = Math.Max(from, end);
        }
        return links;
    }

    private static bool HasBlocks(string html)
    {
        for (var i = html.IndexOf('<'); i >= 0; i = html.IndexOf('<', i + 1))
        {
            var rest = html.AsSpan(i + 1, Math.Min(5, html.Length - i - 1));
            if (NameOf(rest) is "p" or "br" or "div" or "li" or "ul" or "ol" or "h1" or "h2" or "h3" or "h4" or "tr")
                return true;
        }
        return false;
    }

    private static string NameOf(ReadOnlySpan<char> tag)
    {
        var length = 0;
        while (length < tag.Length && length < 12 && char.IsAsciiLetterOrDigit(tag[length]))
            length++;
        return tag[..length].ToString().ToLowerInvariant();
    }

    private static string? Attribute(ReadOnlySpan<char> tag, string name)
    {
        var at = 0;
        do
        {
            var next = tag[(at + 1)..].IndexOf(name, StringComparison.OrdinalIgnoreCase);
            if (next < 0)
                return null;
            at += 1 + next;
        }
        while (!char.IsWhiteSpace(tag[at - 1]));
        var value = tag[(at + name.Length)..].TrimStart();
        if (value.Length < 2 || value[0] != '=')
            return null;
        value = value[1..].TrimStart();
        if (value.Length == 0)
            return null;
        if (value[0] is '"' or '\'')
        {
            var end = value[1..].IndexOf(value[0]);
            return end < 0 ? null : value.Slice(1, end).ToString();
        }
        var space = value.IndexOfAny(' ', '\t', '\n');
        return (space < 0 ? value : value[..space]).ToString();
    }

    private sealed class Writer(bool keepLines, int maxLength)
    {
        private readonly StringBuilder _text = new();
        private int _lines;
        private bool _space;

        /// <summary>Counted with room to spare: what is over is cut at the end.</summary>
        public bool IsFull => _text.Length > maxLength;

        public int Length => _text.Length;

        public void Text(ReadOnlySpan<char> run)
        {
            if (run.IsEmpty)
                return;
            // No more than can be kept, before the decoding copies it.
            if (run.Length > (long)maxLength * 8)
                run = run[..(maxLength * 8)];
            var text = run.Contains('&') ? WebUtility.HtmlDecode(run.ToString()) : run.ToString();
            foreach (var c in text)
            {
                if (IsFull)
                    return;
                if (c == '\n' && keepLines)
                    _lines++;
                else if (char.IsWhiteSpace(c))
                    _space = true;
                else if (!char.IsControl(c) && c is not ('\u200B' or '\uFEFF'))
                    Put(c);
            }
        }

        public void Line() => _lines++;

        public void NewLine() => _lines = Math.Max(_lines, 1);

        public void Paragraph() => _lines = Math.Max(_lines, 2);

        public void Bullet()
        {
            Put('•');
            _space = true;
        }

        public void Address(string url, int linkStart)
        {
            var shown = _text.ToString(Math.Min(linkStart, _text.Length), _text.Length - Math.Min(linkStart, _text.Length)).Trim();
            var bare = Bare(url);
            // Text that is the address already, whole or cut short.
            if (shown.Length > 0 && bare.StartsWith(Bare(shown).TrimEnd('…', '.'), StringComparison.OrdinalIgnoreCase) && Bare(shown).Contains('.'))
            {
                if (shown.Contains("://", StringComparison.Ordinal) && Bare(shown).Length == bare.Length)
                    return;
                _text.Remove(_text.Length - shown.Length, shown.Length);
                _text.Append(url);
                return;
            }
            // A linked picture has no text to put an address after.
            if (shown.Length > 0)
                _text.Append(" (").Append(url).Append(')');
        }

        private static string Bare(string url)
        {
            var scheme = url.IndexOf("://", StringComparison.Ordinal);
            var bare = scheme < 0 ? url : url[(scheme + 3)..];
            return bare.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? bare[4..].TrimEnd('/') : bare.TrimEnd('/');
        }

        private void Put(char c)
        {
            if (_text.Length > 0)
            {
                if (_lines > 0)
                    _text.Append('\n', Math.Min(_lines, 2));
                else if (_space)
                    _text.Append(' ');
            }
            _lines = 0;
            _space = false;
            _text.Append(c);
        }

        public string? Finish()
        {
            if (_text.Length > maxLength)
            {
                _text.Length = char.IsHighSurrogate(_text[maxLength - 2]) ? maxLength - 2 : maxLength - 1;
                _text.Append('…');
            }
            return _text.Length == 0 ? null : _text.ToString();
        }
    }
}

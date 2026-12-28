using System.Net;
using System.Text;
using System.Xml;
using Rambutan.Core.Text;

namespace Rambutan.Core.IO;

/// <summary>
/// Reads XML written by strangers (feeds, lists of feeds): safely, with no document
/// type, no entity but XML's own and nothing fetched; and leniently, since real ones
/// name the wrong encoding, hold HTML's entities, bare ampersands and characters XML
/// forbids, and leave their prefixes undeclared.
/// </summary>
/// <remarks>Names come with their prefix (<c>itunes:image</c>), as nothing resolves it.</remarks>
public static class LenientXml
{
    /// <param name="charset">What the server said the text is in, used only when the
    /// bytes don't show it.</param>
    public static XmlReader Open(byte[] bytes, string? charset = null)
    {
        var text = Clean(Decode(bytes, charset));
        var start = text.IndexOf('<');
        var reader = new XmlTextReader(new StringReader(start > 0 ? text[start..] : text))
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            Namespaces = false,
            WhitespaceHandling = WhitespaceHandling.Significant,
        };
        return reader;
    }

    /// <summary>The text of the element the reader is on, its child elements' too, and
    /// moves past its end.</summary>
    public static string ReadText(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return "";
        }
        var depth = reader.Depth;
        string? only = null;
        StringBuilder? several = null;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace))
                continue;
            if (only is null)
                only = reader.Value;
            else
                (several ??= new StringBuilder(only)).Append(reader.Value);
        }
        reader.Read();
        return several?.ToString() ?? only ?? "";
    }

    private static string Decode(byte[] bytes, string? charset)
    {
        var named = Named(DeclaredEncoding(bytes)) ?? Named(charset);
        // A 16-bit text has no zero-free bytes, and UTF-8's check passes ASCII ones.
        if (bytes.Length >= 4 && bytes[0] == '<' && bytes[1] == 0)
            return Encoding.Unicode.GetString(bytes);
        if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == '<')
            return Encoding.BigEndianUnicode.GetString(bytes);
        return named is null ? FileText.Decode(bytes) : FileText.Decode(bytes, named);
    }

    private static Encoding? Named(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            // Bytes that aren't UTF-8 and claim to be say nothing about what they are;
            // and Latin-1 is Windows-1252 in practice, as browsers read it.
            var encoding = Encoding.GetEncoding(name.Trim('"', '\'', ' '));
            return encoding.CodePage switch
            {
                65001 or 1200 or 1201 or 12000 or 12001 or 65000 or 20127 => null,
                28591 => Encoding.GetEncoding(1252),
                _ => encoding,
            };
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string? DeclaredEncoding(byte[] bytes)
    {
        var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 200));
        var end = head.IndexOf("?>", StringComparison.Ordinal);
        var at = head.IndexOf("encoding=", StringComparison.OrdinalIgnoreCase);
        if (at < 0 || end < at || at + 10 >= head.Length)
            return null;
        var value = head.AsSpan(at + 10);
        var close = value.IndexOfAny('"', '\'');
        return close < 0 ? null : value[..close].ToString();
    }

    /// <summary>Takes out what an XML reader stops at. The same string when there was nothing.</summary>
    private static string Clean(string text)
    {
        StringBuilder? clean = null;
        var copied = 0;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '<' && text.AsSpan(i).StartsWith("<![CDATA[", StringComparison.Ordinal))
            {
                // An ampersand is only itself in there.
                var end = text.IndexOf("]]>", i, StringComparison.Ordinal);
                var stop = end < 0 ? text.Length : end;
                for (; i < stop; i++)
                {
                    if (!IsAllowed(text, ref i))
                        Replace(i, 1, "");
                }
                continue;
            }
            if (c == '&')
            {
                var length = ReferenceLength(text, i);
                if (length == 0)
                {
                    Replace(i, 1, "&amp;");
                    i++;
                    continue;
                }
                var reference = text.AsSpan(i, length);
                if (reference is not ("&amp;" or "&lt;" or "&gt;" or "&quot;" or "&apos;"))
                {
                    var decoded = WebUtility.HtmlDecode(reference.ToString());
                    // Not one of HTML's either: it stays as it reads. Decoded markup is escaped again.
                    Replace(i, length, decoded.Length == length ? "&amp;" + decoded[1..]
                        : decoded switch { "<" => "&lt;", "&" => "&amp;", ">" => "&gt;", "\"" => "&quot;", _ => Allowed(decoded) });
                }
                i += length;
                continue;
            }
            if (!IsAllowed(text, ref i))
                Replace(i, 1, "");
            i++;
        }
        return clean is null ? text : clean.Append(text, copied, text.Length - copied).ToString();

        void Replace(int at, int length, string with)
        {
            clean ??= new StringBuilder(text.Length + 64);
            clean.Append(text, copied, at - copied).Append(with);
            copied = at + length;
        }
    }

    private static string Allowed(string decoded)
    {
        for (var i = 0; i < decoded.Length; i++)
        {
            if (!IsAllowed(decoded, ref i))
                return "";
        }
        return decoded;
    }

    // Moves onto the second half of a pair, which is one character.
    private static bool IsAllowed(string text, ref int i)
    {
        var c = text[i];
        if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
        {
            i++;
            return true;
        }
        return XmlConvert.IsXmlChar(c);
    }

    /// <summary>How long the reference at <paramref name="at"/> is, or 0 for a bare ampersand.</summary>
    private static int ReferenceLength(string text, int at)
    {
        for (var i = at + 1; i < text.Length && i - at <= 32; i++)
        {
            var c = text[i];
            if (c == ';')
                return i - at > 1 ? i - at + 1 : 0;
            if (!char.IsAsciiLetterOrDigit(c) && !(c == '#' && i == at + 1))
                return 0;
        }
        return 0;
    }
}

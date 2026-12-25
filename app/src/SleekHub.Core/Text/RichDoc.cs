using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SleekHub.Core.Text;

public enum DocKind { Paragraph, Heading, Bullet, Code }
public sealed record DocBlock(DocKind Kind, string Text);

/// <summary>
/// Turns the Markdown and HTML that project pages are written in into plain blocks of text. Pictures, embedded pages and links are
/// left out on purpose: they point at any server the author likes, and nothing should be fetched from there just by reading.
/// </summary>
public static partial class RichDoc
{
    private const int MaxChars = 60_000, MaxBlocks = 500;

    [GeneratedRegex(@"<!--.*?-->|<(script|style|iframe|svg)\b.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase, 1000)] private static partial Regex Hidden();
    [GeneratedRegex(@"<h[1-6]\b[^>]*>", RegexOptions.IgnoreCase, 1000)] private static partial Regex HeadTag();
    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase, 1000)] private static partial Regex ItemTag();
    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase, 1000)] private static partial Regex BreakTag();
    [GeneratedRegex(@"</?(p|div|center|ul|ol|table|tr|h[1-6]|details|summary|blockquote|section|pre|hr)\b[^>]*>", RegexOptions.IgnoreCase, 1000)] private static partial Regex BlockTag();
    [GeneratedRegex(@"</?[a-z][^<>]*>", RegexOptions.IgnoreCase, 1000)] private static partial Regex AnyTag();
    [GeneratedRegex(@"<(https?://[^<>\s]+)>", RegexOptions.IgnoreCase, 1000)] private static partial Regex BareLink();
    [GeneratedRegex(@"!\[[^\]]*\](\([^()]*(\([^()]*\)[^()]*)*\)|\[[^\]]*\])", RegexOptions.None, 1000)] private static partial Regex Picture();
    [GeneratedRegex(@"\[(?<t>[^\[\]]*)\](\([^()]*(\([^()]*\)[^()]*)*\)|\[[^\]]*\])", RegexOptions.None, 1000)] private static partial Regex Link();
    [GeneratedRegex(@"\*\*|__|~~|`|(?<![\w*])\*(?=\S)|(?<=\S)\*(?![\w*])|(?<!\w)_(?=\w)|(?<=[\w.!?,)])_(?!\w)", RegexOptions.None, 1000)] private static partial Regex Marks();
    [GeneratedRegex(@"^\s*(?:[-*+•]|\d{1,3}[.)])\s+(?<t>.*)$")] private static partial Regex Item();
    [GeneratedRegex(@"^\s{0,3}#{1,6}\s*(?<t>.*?)\s*#*$")] private static partial Regex Head();
    [GeneratedRegex(@"^\s*([-*_=]\s*){3,}$")] private static partial Regex Rule();
    [GeneratedRegex(@"^\s*\[[^\]]+\]:\s*\S+")] private static partial Regex Reference();
    [GeneratedRegex(@"[ \t\u00A0]+")] private static partial Regex Spaces();

    /// <param name="html">CurseForge sends HTML, where line ends mean nothing. Modrinth sends Markdown, often with HTML inside.</param>
    public static IReadOnlyList<DocBlock> Parse(string? source, bool html = false)
    {
        if (string.IsNullOrWhiteSpace(source)) return [];
        var s = (source.Length > MaxChars ? source[..MaxChars] : source).Replace("\r\n", "\n").Replace('\r', '\n');
        var list = new List<DocBlock>();
        try
        {
            if (html) { Text(list, s.Replace('\n', ' '), true); return list; }
            // What is inside ``` fences is kept exactly as written.
            var (plain, code) = (new StringBuilder(), (StringBuilder?)null);
            foreach (var line in s.Split('\n'))
            {
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    if (code is null) { Text(list, plain.ToString(), false); plain.Clear(); code = new StringBuilder(); }
                    else { Add(list, DocKind.Code, code.ToString().Trim('\n')); code = null; }
                }
                else (code ?? plain).Append(line).Append('\n');
            }
            if (code is not null) Add(list, DocKind.Code, code.ToString().Trim('\n'));
            Text(list, plain.ToString(), false);
        }
        catch (RegexMatchTimeoutException) { }
        return list;
    }

    private static void Add(List<DocBlock> to, DocKind kind, string text) { if (text.Length > 0 && to.Count < MaxBlocks) to.Add(new DocBlock(kind, text)); }

    private static void Text(List<DocBlock> to, string s, bool html)
    {
        s = BareLink().Replace(Hidden().Replace(s, ""), "$1");
        s = HeadTag().Replace(s, "\n\n# ");
        s = ItemTag().Replace(s, "\n- ");
        s = BreakTag().Replace(s, "\v");
        s = AnyTag().Replace(BlockTag().Replace(s, "\n\n"), "");
        s = Link().Replace(Link().Replace(Picture().Replace(s, ""), "${t}"), "${t}");

        var para = new List<string>();
        void Flush() { Add(to, DocKind.Paragraph, Clean(string.Join(' ', para), html)); para.Clear(); }
        foreach (var raw in s.Split('\n'))
        {
            var line = raw.Trim(' ', '\t');
            while (line.StartsWith('>')) line = line[1..].TrimStart();
            if (line.Length == 0 || Reference().IsMatch(line)) { Flush(); continue; }
            if (Rule().IsMatch(line))
            {
                // A line of dashes under a line of text makes that text a heading.
                if (para.Count == 1 && line[0] is '-' or '=' && para.Count == 1) { Add(to, DocKind.Heading, Clean(para[0], html)); para.Clear(); }
                else Flush();
                continue;
            }
            if (line.StartsWith('#') && Head().Match(line) is { Success: true } h) { Flush(); Add(to, DocKind.Heading, Clean(h.Groups["t"].Value, html)); continue; }
            if (Item().Match(line) is { Success: true } i) { Flush(); Add(to, DocKind.Bullet, Clean(i.Groups["t"].Value, html)); continue; }
            if (line.StartsWith('|'))
            {
                Flush();
                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                if (!cells.All(c => c.Length > 0 && c.All(x => x is '-' or ':'))) Add(to, DocKind.Paragraph, Clean(string.Join("  ·  ", cells.Where(c => c.Length > 0)), html));
                continue;
            }
            para.Add(line);
        }
        Flush();
    }

    private static string Clean(string s, bool html)
    {
        if (!html) s = Marks().Replace(s, "").Replace("\\", "");
        s = WebUtility.HtmlDecode(s);
        return string.Join('\n', s.Split('\v').Select(l => Spaces().Replace(l, " ").Trim())).Trim('\n', ' ');
    }
}

using System.Text;

namespace SleekHub.Core.Text;

/// <summary>A node in Valve's KeyValues text format (libraryfolders.vdf, appmanifest_*.acf, localconfig.vdf).</summary>
public sealed class VdfNode
{
    public string? Value { get; init; }
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public VdfNode? this[string key] => Children.GetValueOrDefault(key);
    public string? Str(string key) => this[key]?.Value;

    public VdfNode? Path(params string[] keys)
    {
        var n = this;
        foreach (var k in keys) { n = n[k]; if (n is null) return null; }
        return n;
    }
}

public static class Vdf
{
    private enum Tok { Text, Open, Close, End }

    /// <summary>Parses KeyValues text. Tolerates truncated input: whatever parsed before the damage is kept.</summary>
    public static VdfNode Parse(string text)
    {
        var pos = 0;
        var root = new VdfNode();
        ReadInto(root, text, ref pos, 0);
        return root;
    }

    private static void ReadInto(VdfNode node, string s, ref int pos, int depth)
    {
        if (depth > 64) return;
        while (true)
        {
            var (t, key) = Next(s, ref pos);
            if (t is Tok.End or Tok.Close) return;
            if (t == Tok.Open) continue;
            var (t2, val) = Next(s, ref pos);
            while (t2 == Tok.Text && val!.Length > 1 && val[0] == '[' && val[^1] == ']') (t2, val) = Next(s, ref pos);
            if (t2 == Tok.Open)
            {
                var child = new VdfNode();
                ReadInto(child, s, ref pos, depth + 1);
                node.Children[key!] = child;
            }
            else if (t2 == Tok.Text) node.Children[key!] = new VdfNode { Value = val };
            else return;
        }
    }

    private static (Tok, string?) Next(string s, ref int pos)
    {
        while (pos < s.Length)
        {
            var c = s[pos];
            if (char.IsWhiteSpace(c)) { pos++; continue; }
            if (c == '/' && pos + 1 < s.Length && s[pos + 1] == '/')
            {
                while (pos < s.Length && s[pos] != '\n') pos++;
                continue;
            }
            break;
        }
        if (pos >= s.Length) return (Tok.End, null);
        switch (s[pos])
        {
            case '{': pos++; return (Tok.Open, null);
            case '}': pos++; return (Tok.Close, null);
            case '"':
            {
                pos++;
                var sb = new StringBuilder();
                while (pos < s.Length && s[pos] != '"')
                {
                    if (s[pos] == '\\' && pos + 1 < s.Length)
                    {
                        pos++;
                        sb.Append(s[pos] switch { 'n' => '\n', 't' => '\t', var o => o });
                    }
                    else sb.Append(s[pos]);
                    pos++;
                }
                pos++;
                return (Tok.Text, sb.ToString());
            }
            default:
            {
                var start = pos;
                while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] is not ('{' or '}' or '"')) pos++;
                return (Tok.Text, s[start..pos]);
            }
        }
    }
}

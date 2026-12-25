using System.Globalization;
using System.Text;

namespace SleekHub.Core.Text;

/// <summary>
/// Reader for the INI flavour used by Prism Launcher / MultiMC (Qt's QSettings on newer versions, plain key=value on older ones).
/// Sections are flattened because every key we need lives in [General] or has no section at all.
/// </summary>
public static class Ini
{
    public static Dictionary<string, string> Parse(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line[^1] == ']') { section = line[1..^1]; continue; }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            if (section.Length > 0 && !section.Equals("General", StringComparison.OrdinalIgnoreCase)) key = section + "/" + key;
            d[key] = Unescape(line[(eq + 1)..].Trim());
        }
        return d;
    }

    private static string Unescape(string v)
    {
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') v = v[1..^1];
        if (!v.Contains('\\')) return v;
        var sb = new StringBuilder(v.Length);
        for (var i = 0; i < v.Length; i++)
        {
            if (v[i] != '\\' || i + 1 >= v.Length) { sb.Append(v[i]); continue; }
            var c = v[++i];
            switch (c)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': break;
                case 'x' when i + 1 < v.Length && Uri.IsHexDigit(v[i + 1]):
                {
                    var s = i + 1;
                    while (i + 1 < v.Length && i + 1 - s < 4 && Uri.IsHexDigit(v[i + 1])) i++;
                    sb.Append((char)int.Parse(v.AsSpan(s, i + 1 - s), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    break;
                }
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}

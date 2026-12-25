using System.Globalization;
using System.Numerics;
using System.Text;

namespace SleekHub.Core.CounterStrike;

/// <summary>A Counter-Strike 2 crosshair. Lengths are in pixels on a screen of <see cref="ScreenHeight"/>; the game scales them to other screens.</summary>
public sealed record Crosshair
{
    public const int Static = 4, Dynamic = 2, StaticSquare = 8, StaticQuadrant = 9;

    public int Style { get; init; } = Static;
    public bool FollowRecoil { get; init; }
    public bool Dot { get; init; }
    public bool TStyle { get; init; }
    /// <summary>0 is none, 1 goes all round, 2 only top and left.</summary>
    public int Outline { get; init; }
    public byte Red { get; init; } = 50;
    public byte Green { get; init; } = 250;
    public byte Blue { get; init; } = 50;
    public byte Alpha { get; init; } = 255;
    public byte OutlineRed { get; init; }
    public byte OutlineGreen { get; init; }
    public byte OutlineBlue { get; init; }
    public byte OutlineAlpha { get; init; } = 255;
    public int Gap { get; init; } = 3;
    public int Length { get; init; } = 6;
    public int Thickness { get; init; } = 2;
    public int SpreadLimit { get; init; } = 181;
    public int SplitDistance { get; init; } = 7;
    /// <summary>These three are kept in hundredths, as the code stores them.</summary>
    public int InnerSplitAlpha { get; init; } = 100;
    public int OuterSplitAlpha { get; init; } = 50;
    public int SplitRatio { get; init; } = 30;
    public int ScreenHeight { get; init; } = 1080;
    public int ScopeDotScale { get; init; } = 100;
    public bool ScopeDotUsesColor { get; init; }

    /// <summary>What the game's console takes. It is the same text the game's own settings are kept in.</summary>
    public string Commands()
    {
        static string H(int v) => (v / 100m).ToString("0.##", CultureInfo.InvariantCulture);
        static int B(bool b) => b ? 1 : 0;
        return string.Join("; ",
            $"cl_crosshairstyle {Style}", $"cl_crosshair_screen_height {ScreenHeight}", $"cl_crosshair_length {Length}", $"cl_crosshair_thickness {Thickness}", $"cl_crosshair_gap {Gap}",
            $"cl_crosshairdot {B(Dot)}", $"cl_crosshair_t {B(TStyle)}", $"cl_crosshair_recoil {B(FollowRecoil)}",
            $"cl_crosshaircolor_r {Red}", $"cl_crosshaircolor_g {Green}", $"cl_crosshaircolor_b {Blue}", $"cl_crosshaircolor_a {Alpha}",
            $"cl_crosshair_drawoutline {Outline}", $"cl_crosshairoutline_r {OutlineRed}", $"cl_crosshairoutline_g {OutlineGreen}", $"cl_crosshairoutline_b {OutlineBlue}", $"cl_crosshairoutline_a {OutlineAlpha}",
            $"cl_crosshair_dynamic_spread_limit {SpreadLimit}", $"cl_crosshair_dynamic_splitdist {SplitDistance}", $"cl_crosshair_dynamic_splitalpha_innermod {H(InnerSplitAlpha)}",
            $"cl_crosshair_dynamic_splitalpha_outermod {H(OuterSplitAlpha)}", $"cl_crosshair_dynamic_maxdist_splitratio {H(SplitRatio)}",
            $"cl_ironsight_dot_scale {H(ScopeDotScale)}", $"cl_ironsight_usecrosshaircolor {B(ScopeDotUsesColor)}");
    }
}

/// <param name="Old">The code is from before September 2026 and the game no longer takes it. It was turned into today's kind.</param>
/// <param name="Rough">The old kind measured in other units, so lengths are close but not exact.</param>
public sealed record ReadCrosshair(Crosshair Crosshair, bool Old, bool Rough);

/// <summary>
/// Reads every crosshair code Counter-Strike has used and writes the current one.
/// The layouts follow the description in the csgo-sharecode project (MIT), checked against its results.
/// </summary>
public static class CrosshairCode
{
    private const string Letters = "ABCDEFGHJKLMNOPQRSTUVWXYZabcdefhijkmnopqrstuvwxyz23456789";
    private const int NewChars = 44, NewBytes = 32, OldChars = 25, OldBytes = 18;

    /// <returns>Null when the text is not a crosshair code.</returns>
    public static ReadCrosshair? Read(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.StartsWith("CSGO", StringComparison.Ordinal))
        {
            var b = Bytes(s[4..].Replace("-", ""), OldChars, OldBytes);
            return b is null ? null : b[1] switch
            {
                1 => new(FromFirst(b), true, true),
                3 or 4 => new(FromPixels(b), true, false),
                _ => null,
            };
        }
        if (!s.StartsWith("CS", StringComparison.Ordinal)) return null;
        return Bytes(s[2..], NewChars, NewBytes) is { } n && n[1] == 1 && (n[2] | n[3] << 8) != 0 ? new(FromNew(n), false, false) : null;
    }

    private static byte[]? Bytes(string chars, int count, int length)
    {
        if (chars.Length != count) return null;
        BigInteger big = 0;
        for (var i = chars.Length - 1; i >= 0; i--)
        {
            var v = Letters.IndexOf(chars[i]);
            if (v < 0) return null;
            big = big * Letters.Length + v;
        }
        var raw = big.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (raw.Length > length) return null;
        var b = new byte[length];
        raw.CopyTo(b, length - raw.Length);
        return b[0] == (byte)b.Skip(1).Sum(x => x) ? b : null;
    }

    private static Crosshair FromNew(byte[] b)
    {
        var bits = (uint)(b[18] | b[19] << 8 | b[20] << 16 | b[21] << 24);
        return new Crosshair
        {
            ScreenHeight = Math.Max(b[2] | b[3] << 8, 240),
            Style = Math.Min(b[4] & 0x1f, 9), FollowRecoil = (b[4] & 0x20) != 0, Dot = (b[4] & 0x40) != 0, TStyle = (b[4] & 0x80) != 0,
            Red = b[5], Green = b[6], Blue = b[7], Alpha = b[8], OutlineRed = b[9], OutlineGreen = b[10], OutlineBlue = b[11], OutlineAlpha = b[12],
            Thickness = Math.Min(b[13] & 0x3f, 32), Outline = Math.Min(b[13] >> 6, 2),
            Gap = Math.Clamp((int)(short)(b[14] | b[15] << 8), -3840, 3840), Length = b[16], SpreadLimit = b[17],
            SplitDistance = (int)(bits & 0x7f), InnerSplitAlpha = (int)Math.Min(bits >> 7 & 0x7f, 100), OuterSplitAlpha = (int)Math.Min(bits >> 14 & 0x7f, 70) + 30,
            SplitRatio = (int)Math.Min(bits >> 21 & 0x7f, 100), ScopeDotUsesColor = (bits >> 28 & 1) == 1, ScopeDotScale = Math.Min(b[22] + 10, 200),
        };
    }

    /// <summary>The two kinds that were in use for a week in September 2026. They count in pixels already.</summary>
    private static Crosshair FromPixels(byte[] b)
    {
        var bits = (uint)(b[10] | b[11] << 8 | b[12] << 16 | b[13] << 24);
        return new Crosshair
        {
            Style = Math.Min(b[2] & 0xf, 9), FollowRecoil = (b[2] & 0x10) != 0, Dot = (b[2] & 0x40) != 0, TStyle = (b[2] & 0x80) != 0,
            Outline = b[1] == 3 ? (b[2] & 0x20) != 0 ? 1 : 0 : Math.Min(b[13] >> 4 & 3, 2),
            Red = b[3], Green = b[4], Blue = b[5], Alpha = b[6], Gap = b[7], Length = b[8], SpreadLimit = b[9],
            SplitDistance = (int)(bits & 0x7f), InnerSplitAlpha = (int)Math.Min((bits >> 7 & 0x1f) * 5, 100), OuterSplitAlpha = (int)Math.Min(((bits >> 12 & 0xf) + 6) * 5, 100),
            SplitRatio = (int)Math.Min(bits >> 16 & 0x7f, 100), Thickness = (int)(bits >> 23 & 0x1f),
            ScreenHeight = Math.Max(b[14] | b[15] << 8, 240),
        };
    }

    /// <summary>The CS:GO kind. It measured in 480ths of the screen height, so this gives what that was on a 1080 screen, rounded to pixels.</summary>
    private static Crosshair FromFirst(byte[] b)
    {
        const int h = 1080;
        static int Px(double v) => (int)Math.Round(v * h / 480, MidpointRounding.AwayFromZero);
        var (r, g, bl) = (b[10] & 7) switch { 0 => (250, 50, 50), 1 => (50, 250, 50), 2 => (250, 250, 50), 3 => (50, 50, 250), 4 => (50, 250, 250), _ => ((int)b[4], (int)b[5], (int)b[6]) };
        return new Crosshair
        {
            ScreenHeight = h, Style = Math.Min((b[13] & 0xf) >> 1, 9), FollowRecoil = (b[8] & 0x80) != 0, Dot = (b[13] & 0x10) != 0, TStyle = (b[13] & 0x80) != 0,
            Outline = (b[10] & 8) != 0 && b[3] > 0 ? 1 : 0, Red = (byte)r, Green = (byte)g, Blue = (byte)bl, Alpha = (b[13] & 0x40) != 0 ? b[7] : (byte)200,
            Length = Math.Clamp(Px(b[14] / 10.0), 0, 255), Thickness = Math.Clamp(Px(b[12] / 10.0), 1, 32),
            // The old gap started four units out from the middle.
            Gap = (int)Math.Round((sbyte)b[2] / 10.0 + 4 * h / 1200.0, MidpointRounding.AwayFromZero),
            SplitDistance = b[8] & 7, InnerSplitAlpha = Math.Min((b[10] >> 4) * 10, 100), OuterSplitAlpha = Math.Clamp((b[11] & 0xf) * 10, 30, 100), SplitRatio = Math.Min((b[11] >> 4) * 10, 100),
        };
    }

    public static string Write(Crosshair c)
    {
        var bits = (uint)Math.Clamp(c.SplitDistance, 0, 127) | (uint)Math.Clamp(c.InnerSplitAlpha, 0, 100) << 7 | (uint)(Math.Clamp(c.OuterSplitAlpha, 30, 100) - 30) << 14
            | (uint)Math.Clamp(c.SplitRatio, 0, 100) << 21 | (c.ScopeDotUsesColor ? 1u << 28 : 0);
        var (h, gap) = (Math.Clamp(c.ScreenHeight, 240, 65535), Math.Clamp(c.Gap, -3840, 3840));
        var b = new byte[NewBytes];
        b[1] = 1;
        (b[2], b[3]) = ((byte)h, (byte)(h >> 8));
        b[4] = (byte)(Math.Clamp(c.Style, 0, 9) | (c.FollowRecoil ? 0x20 : 0) | (c.Dot ? 0x40 : 0) | (c.TStyle ? 0x80 : 0));
        (b[5], b[6], b[7], b[8], b[9], b[10], b[11], b[12]) = (c.Red, c.Green, c.Blue, c.Alpha, c.OutlineRed, c.OutlineGreen, c.OutlineBlue, c.OutlineAlpha);
        b[13] = (byte)(Math.Clamp(c.Thickness, 0, 32) | Math.Clamp(c.Outline, 0, 2) << 6);
        (b[14], b[15]) = ((byte)gap, (byte)(gap >> 8));
        (b[16], b[17]) = ((byte)Math.Clamp(c.Length, 0, 255), (byte)Math.Clamp(c.SpreadLimit, 0, 255));
        (b[18], b[19], b[20], b[21]) = ((byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24));
        b[22] = (byte)(Math.Clamp(c.ScopeDotScale, 10, 200) - 10);
        b[0] = (byte)b.Sum(x => x);
        var big = new BigInteger(b, isUnsigned: true, isBigEndian: true);
        var s = new StringBuilder("CS", NewChars + 2);
        for (var i = 0; i < NewChars; i++) { big = BigInteger.DivRem(big, Letters.Length, out var r); s.Append(Letters[(int)r]); }
        return s.ToString();
    }
}

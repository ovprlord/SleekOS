using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SleekHub.App.ViewModels;

namespace SleekHub.App.Controls;

/// <summary>Draws the year as one picture to share. Always dark, whatever the app looks like.</summary>
public static class YearPicture
{
    private const int W = 1080, H = 1350;
    private static SolidColorBrush C(uint c) { var b = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)); b.Freeze(); return b; }

    public static void Save(string file, YearViewModel y, IReadOnlyList<ImageSource?> covers)
    {
        var v = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
        using (var dc = v.RenderOpen())
        {
            Brush white = C(0xF2F4F3), soft = C(0x9AA3A0), green = C(0x3ECF8E), card = C(0x181B1D);
            void Text(string s, double x, double yy, double size, Brush b, bool bold = false, double max = W - 160)
            {
                var t = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI, Inter"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, 1) { MaxTextWidth = max, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                dc.DrawText(t, new Point(x, yy));
            }
            dc.DrawRectangle(C(0x0E1011), null, new Rect(0, 0, W, H));
            dc.DrawRectangle(green, null, new Rect(80, 80, 56, 6));
            Text($"My {y.Year} in games", 80, 104, 64, white, true);
            Text($"{y.Total} played", 80, 190, 34, green, true);
            var top = y.Top.Take(5).ToList();
            for (var i = 0; i < top.Count; i++)
            {
                var r = i == 0 ? new Rect(80, 270, 300, 450) : new Rect(420, 270 + (i - 1) * 114, 72, 100);
                var g = new RectangleGeometry(r, 12, 12);
                dc.DrawRoundedRectangle(card, null, r, 12, 12);
                if (covers.ElementAtOrDefault(i) is { } c)
                {
                    // A cover fills the frame and is cut where it sticks out. A square icon stands in the middle.
                    var k = c.Width > c.Height * 0.9 && c.Width < c.Height * 1.1 ? Math.Min(r.Width / c.Width, r.Height / c.Height) * 0.66 : Math.Max(r.Width / c.Width, r.Height / c.Height);
                    dc.PushClip(g);
                    dc.DrawImage(c, new Rect(r.X + (r.Width - c.Width * k) / 2, r.Y + (r.Height - c.Height * k) / 2, c.Width * k, c.Height * k));
                    dc.Pop();
                }
                else
                {
                    var words = top[i].Title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var t = new FormattedText(string.Concat(words.Take(2).Select(w => char.ToUpper(w[0], CultureInfo.CurrentCulture))), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI, Inter"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), i == 0 ? 96 : 26, soft, 1);
                    dc.DrawText(t, new Point(r.X + (r.Width - t.Width) / 2, r.Y + (r.Height - t.Height) / 2));
                }
                if (i == 0) { Text("1  " + top[i].Title, 80, 740, 32, white, true, W - 160); Text(top[i].Time, 80, 786, 26, soft); }
                else { Text($"{i + 1}  {top[i].Title}", 516, r.Y + 14, 28, white, true, W - 596); Text(top[i].Time, 516, r.Y + 54, 24, soft); }
            }
            var facts = new[] { ("Longest session", y.Longest, y.LongestNote), ("Best month", y.Best, y.BestNote), ("Days played", y.Days, y.DaysNote) };
            for (var i = 0; i < 3; i++)
            {
                var x = 80 + i * 313;
                dc.DrawRoundedRectangle(card, null, new Rect(x, 870, 294, 170), 18, 18);
                Text(facts[i].Item1, x + 24, 892, 22, soft, false, 250);
                Text(facts[i].Item2, x + 24, 926, 42, white, true, 250);
                Text(facts[i].Item3, x + 24, 990, 20, soft, false, 250);
            }
            // Twelve months
            var most = Math.Max(1, y.Bars.Max(b => b.Minutes));
            for (var i = 0; i < y.Bars.Count; i++)
            {
                var h = y.Bars[i].Minutes / most * 130;
                var x = 80 + i * (920.0 / 12);
                if (h > 0) dc.DrawRoundedRectangle(green, null, new Rect(x, 1220 - Math.Max(6, h), 50, Math.Max(6, h)), 5, 5);
                Text(CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(i + 1), x, 1230, 19, soft, false, 72);
            }
            Text("SleekHub", 80, 1290, 20, soft);
        }
        var bmp = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var e = new PngBitmapEncoder();
        e.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(file);
        e.Save(f);
    }
}

using System.Runtime.InteropServices;
using SleekHub.Core;
using SleekHub.Core.Games;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace SleekHub.Platform;

public sealed record VideoInfo(TimeSpan Length, uint Width, uint Height, uint Bitrate, bool HasSound);

/// <summary>Cuts and shrinks recordings with the encoder that is part of Windows. The original is only read.</summary>
public static class VideoTool
{
    public static async Task<VideoInfo> InfoAsync(string file)
    {
        try
        {
            var f = await StorageFile.GetFileFromPathAsync(file);
            var p = await MediaEncodingProfile.CreateFromFileAsync(f);
            var v = await f.Properties.GetVideoPropertiesAsync();
            if (p.Video is null || v.Duration <= TimeSpan.Zero) throw new IOException("Windows cannot read this video.");
            var (w, h) = v.Orientation is Windows.Storage.FileProperties.VideoOrientation.Rotate90 or Windows.Storage.FileProperties.VideoOrientation.Rotate270 ? (p.Video.Height, p.Video.Width) : (p.Video.Width, p.Video.Height);
            return new VideoInfo(v.Duration, w, h, p.Video.Bitrate > 0 ? p.Video.Bitrate : v.Bitrate, p.Audio is not null);
        }
        catch (Exception e) when (e is COMException or FileNotFoundException or UnauthorizedAccessException) { throw new IOException("Windows cannot read this video. It may use a format that needs an extra codec from the Microsoft Store.", e); }
    }

    /// <param name="plan">Null keeps the size and quality.</param>
    public static async Task WriteAsync(string source, string dest, TimeSpan start, TimeSpan end, ClipPlan? plan, IProgress<double>? progress, CancellationToken ct)
    {
        var info = await InfoAsync(source);
        var part = dest + ".part.mp4";
        try
        {
            var from = await StorageFile.GetFileFromPathAsync(source);
            var to = await (await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(dest)!)).CreateFileAsync(Path.GetFileName(part), CreationCollisionOption.ReplaceExisting);
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            var h = plan?.Height is { } want && want < info.Height ? want : info.Height;
            // Encoders want even numbers.
            profile.Video.Height = h / 2 * 2;
            profile.Video.Width = (uint)Math.Round(info.Width * (double)h / info.Height / 2) * 2;
            profile.Video.Bitrate = plan?.VideoBitrate ?? Math.Clamp(info.Bitrate, 2_000_000, 80_000_000);
            var src = (await MediaEncodingProfile.CreateFromFileAsync(from)).Video.FrameRate;
            if (src.Denominator > 0 && src.Numerator > 0)
            {
                var fps = (double)src.Numerator / src.Denominator;
                // Twice the frames need nearly twice the data, so a small file is better off at 30.
                var half = plan is { VideoBitrate: < 2_500_000 } && fps > 40;
                profile.Video.FrameRate.Numerator = half ? 30u : src.Numerator;
                profile.Video.FrameRate.Denominator = half ? 1u : src.Denominator;
            }
            if (info.HasSound) profile.Audio.Bitrate = plan?.AudioBitrate ?? 192_000; else profile.Audio = null;
            var t = new MediaTranscoder { TrimStartTime = start, HardwareAccelerationEnabled = true, AlwaysReencode = plan is not null };
            if (end < info.Length) t.TrimStopTime = end;
            var ready = await t.PrepareFileTranscodeAsync(from, to, profile);
            if (!ready.CanTranscode) throw new IOException(ready.FailureReason == TranscodeFailureReason.CodecNotFound ? "Windows has no codec for this video. The Microsoft Store has free ones, such as HEVC Video Extensions." : "Windows cannot convert this video.");
            await ready.TranscodeAsync().AsTask(ct, new Progress<double>(p => progress?.Report(p)));
            File.Move(part, dest, false);
        }
        catch (COMException e) { throw new IOException("Windows could not convert this video. " + e.Message, e); }
        finally { try { File.Delete(part); } catch (Exception e) when (SafeIo.IsExpected(e)) { } }
    }
}

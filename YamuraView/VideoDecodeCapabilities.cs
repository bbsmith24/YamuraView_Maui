using YamuraView.Core;

namespace YamuraView;

public enum DecodeSupport
{
    /// <summary>A hardware decoder handles this size and frame rate.</summary>
    Yes,
    /// <summary>Only a software decoder claims it - likely too slow to play smoothly.</summary>
    Software,
    No,
    /// <summary>A decoder for the codec exists but the platform doesn't report size limits.</summary>
    Unknown,
}

/// <summary>One video decoder on this device. MaxWidth/MaxHeight are 0 when the platform
/// doesn't report them.</summary>
public sealed record DecoderInfo(string Name, VideoCodec Codec, bool Hardware, int MaxWidth, int MaxHeight);

/// <summary>A common action-camera recording mode to check.</summary>
public sealed record VideoMode(string Name, int Width, int Height, double FrameRate);

/// <summary>
/// What video this device can decode, for the Settings video playback check and the warning
/// when a video is opened. Android reports each decoder's size and frame-rate limits
/// (MediaCodecList), so it gives a real yes/no per mode. Windows only says which codecs have a
/// decoder installed (HEVC needs the Store's HEVC Video Extensions), and Apple only whether a
/// codec is hardware-decoded, so there the per-mode answer is Unknown when a decoder exists.
/// </summary>
public static partial class VideoDecodeCapabilities
{
    public static readonly IReadOnlyList<VideoMode> CommonModes = new[]
    {
        new VideoMode("5.3K 60", 5312, 2988, 59.94),
        new VideoMode("5.3K 30", 5312, 2988, 29.97),
        new VideoMode("4K 60", 3840, 2160, 59.94),
        new VideoMode("4K 30", 3840, 2160, 29.97),
        new VideoMode("2.7K 60", 2704, 1520, 59.94),
        new VideoMode("1080p 240", 1920, 1080, 239.76),
        new VideoMode("1080p 120", 1920, 1080, 119.88),
        new VideoMode("1080p 60", 1920, 1080, 59.94),
        new VideoMode("1080p 30", 1920, 1080, 29.97),
    };

    /// <summary>True where Check gives a real answer for each size (Android).</summary>
    public static bool SizesKnown => PlatformSizesKnown;

    public static IReadOnlyList<DecoderInfo> Decoders()
    {
        try
        {
            return PlatformDecoders();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Video decoder query failed: {ex.Message}");
            return Array.Empty<DecoderInfo>();
        }
    }

    /// <summary>Whether this device can decode video of this codec, size and frame rate.</summary>
    public static DecodeSupport Check(VideoCodec codec, int width, int height, double frameRate)
    {
        if (codec == VideoCodec.Other || width <= 0 || height <= 0)
        {
            return DecodeSupport.Unknown;
        }
        try
        {
            return PlatformCheck(codec, width, height, frameRate);
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Video decode check failed: {ex.Message}");
            return DecodeSupport.Unknown;
        }
    }

    public static DecodeSupport Check(VideoFormatInfo format) =>
        Check(format.Codec, format.Width, format.Height, format.FrameRate);

    /// <summary>Platform-specific notes for the check page (what the answer is based on).</summary>
    public static string PlatformNote => PlatformNoteText;

    /// <summary>The largest mode in CommonModes this device plays with a hardware decoder, for
    /// a one-line summary ("up to 4K 30 HEVC"); null when none or sizes aren't known.</summary>
    public static string? BestMode(VideoCodec codec)
    {
        if (!SizesKnown)
        {
            return null;
        }
        // CommonModes is ordered largest first within each resolution
        VideoMode? best = CommonModes.FirstOrDefault(m => Check(codec, m.Width, m.Height, m.FrameRate) == DecodeSupport.Yes);
        return best?.Name;
    }
}

#if ANDROID
public static partial class VideoDecodeCapabilities
{
    private const bool PlatformSizesKnown = true;
    private const string PlatformNoteText =
        "Android reports each video decoder's size and frame-rate limits; this table checks them " +
        "for common action-camera modes. Software decoders can usually only manage small sizes " +
        "smoothly.";

    private static readonly Dictionary<VideoCodec, string> Mimes = new()
    {
        [VideoCodec.H264] = Android.Media.MediaFormat.MimetypeVideoAvc!,
        [VideoCodec.Hevc] = Android.Media.MediaFormat.MimetypeVideoHevc!,
    };

    private static List<(DecoderInfo Info, Android.Media.MediaCodecInfo.VideoCapabilities Caps)>? decoders;

    private static List<(DecoderInfo Info, Android.Media.MediaCodecInfo.VideoCapabilities Caps)> AndroidDecoders()
    {
        if (decoders != null)
        {
            return decoders;
        }
        List<(DecoderInfo, Android.Media.MediaCodecInfo.VideoCapabilities)> found = new();
        Android.Media.MediaCodecList list = new(Android.Media.MediaCodecListKind.RegularCodecs);
        foreach (Android.Media.MediaCodecInfo info in list.GetCodecInfos() ?? Array.Empty<Android.Media.MediaCodecInfo>())
        {
            if (info.IsEncoder || (OperatingSystem.IsAndroidVersionAtLeast(29) && info.IsAlias))
            {
                continue;
            }
            foreach (string type in info.GetSupportedTypes() ?? Array.Empty<string>())
            {
                VideoCodec? codec = null;
                foreach (KeyValuePair<VideoCodec, string> mime in Mimes)
                {
                    if (string.Equals(mime.Value, type, StringComparison.OrdinalIgnoreCase))
                    {
                        codec = mime.Key;
                    }
                }
                if (codec == null)
                {
                    continue;
                }
                Android.Media.MediaCodecInfo.VideoCapabilities? caps = info.GetCapabilitiesForType(type)?.VideoCapabilities;
                if (caps == null)
                {
                    continue;
                }
                string name = info.Name ?? "?";
                bool hardware = OperatingSystem.IsAndroidVersionAtLeast(29)
                    ? info.IsHardwareAccelerated
                    : !(name.StartsWith("OMX.google.", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("c2.android.", StringComparison.OrdinalIgnoreCase));
                found.Add((new DecoderInfo(name, codec.Value, hardware, Upper(caps.SupportedWidths), Upper(caps.SupportedHeights)), caps));
            }
        }
        decoders = found;
        return found;
    }

    private static int Upper(Android.Util.Range? range) =>
        range?.Upper is Java.Lang.Integer value ? value.IntValue() : 0;

    private static IReadOnlyList<DecoderInfo> PlatformDecoders() => AndroidDecoders().Select(d => d.Info).ToList();

    private static DecodeSupport PlatformCheck(VideoCodec codec, int width, int height, double frameRate)
    {
        DecodeSupport result = DecodeSupport.No;
        foreach ((DecoderInfo info, Android.Media.MediaCodecInfo.VideoCapabilities caps) in AndroidDecoders().Where(d => d.Info.Codec == codec))
        {
            // a portrait clip is the same work turned sideways
            bool fits = frameRate > 0
                ? caps.AreSizeAndRateSupported(width, height, frameRate) || caps.AreSizeAndRateSupported(height, width, frameRate)
                : caps.IsSizeSupported(width, height) || caps.IsSizeSupported(height, width);
            if (!fits)
            {
                continue;
            }
            if (info.Hardware)
            {
                return DecodeSupport.Yes;
            }
            result = DecodeSupport.Software;
        }
        return result;
    }
}
#elif WINDOWS
public static partial class VideoDecodeCapabilities
{
    private const bool PlatformSizesKnown = false;
    private const string PlatformNoteText =
        "Windows reports which video decoders are installed but not their size limits. HEVC (H.265) " +
        "needs the HEVC Video Extensions from the Microsoft Store; most PCs that have it play 4K " +
        "and 5.3K.";

    private static IReadOnlyList<DecoderInfo>? decoders;

    private static IReadOnlyList<DecoderInfo> PlatformDecoders()
    {
        if (decoders != null)
        {
            return decoders;
        }
        List<DecoderInfo> found = new();
        Windows.Media.Core.CodecQuery query = new();
        foreach ((VideoCodec codec, string subtype) in new[]
        {
            (VideoCodec.H264, Windows.Media.Core.CodecSubtypes.VideoFormatH264),
            (VideoCodec.Hevc, Windows.Media.Core.CodecSubtypes.VideoFormatHevc),
        })
        {
            IReadOnlyList<Windows.Media.Core.CodecInfo> infos = query
                .FindAllAsync(Windows.Media.Core.CodecKind.Video, Windows.Media.Core.CodecCategory.Decoder, subtype)
                .AsTask().GetAwaiter().GetResult();
            foreach (Windows.Media.Core.CodecInfo info in infos)
            {
                // Windows doesn't say whether a decoder is hardware or software
                found.Add(new DecoderInfo(info.DisplayName, codec, true, 0, 0));
            }
        }
        decoders = found;
        return found;
    }

    private static DecodeSupport PlatformCheck(VideoCodec codec, int width, int height, double frameRate) =>
        PlatformDecoders().Any(d => d.Codec == codec) ? DecodeSupport.Unknown : DecodeSupport.No;
}
#elif IOS || MACCATALYST
public static partial class VideoDecodeCapabilities
{
    private const bool PlatformSizesKnown = false;
    private const string PlatformNoteText =
        "Apple devices report whether a codec is decoded in hardware but not size limits. Recent " +
        "iPads, iPhones and Macs play 4K and 5.3K HEVC.";

    private static IReadOnlyList<DecoderInfo> PlatformDecoders() => new[]
    {
        new DecoderInfo("H.264", VideoCodec.H264, VideoToolbox.VTDecompressionSession.IsHardwareDecodeSupported(CoreMedia.CMVideoCodecType.H264), 0, 0),
        new DecoderInfo("HEVC", VideoCodec.Hevc, VideoToolbox.VTDecompressionSession.IsHardwareDecodeSupported(CoreMedia.CMVideoCodecType.Hevc), 0, 0),
    };

    private static DecodeSupport PlatformCheck(VideoCodec codec, int width, int height, double frameRate) =>
        DecodeSupport.Unknown;
}
#else
public static partial class VideoDecodeCapabilities
{
    private const bool PlatformSizesKnown = false;
    private const string PlatformNoteText = "This platform doesn't report its video decoders.";

    private static IReadOnlyList<DecoderInfo> PlatformDecoders() => Array.Empty<DecoderInfo>();

    private static DecodeSupport PlatformCheck(VideoCodec codec, int width, int height, double frameRate) =>
        DecodeSupport.Unknown;
}
#endif

using System.Text;

namespace YamuraView.Core
{
    public enum VideoCodec
    {
        Other,
        H264,
        Hevc,
    }

    /// <summary>A video file's picture format: codec, frame size and frame rate.</summary>
    public sealed record VideoFormatInfo(VideoCodec Codec, string FourCC, int Width, int Height, double FrameRate)
    {
        public string CodecName => Codec switch
        {
            VideoCodec.H264 => "H.264",
            VideoCodec.Hevc => "HEVC (H.265)",
            _ => FourCC,
        };

        /// <summary>"5312x2988 HEVC (H.265) 29.97 fps"</summary>
        public string Describe() =>
            $"{Width}x{Height} {CodecName}" + (FrameRate > 0 ? $" {FrameRate:0.##} fps" : "");
    }

    /// <summary>Reads the video track's format from an MP4/MOV (GoPro .MP4 and .LRV included)
    /// without decoding anything: the sample entry gives the codec and frame size, and the
    /// track's sample count over its duration gives the frame rate.</summary>
    public static class Mp4VideoFormat
    {
        public static VideoFormatInfo? Read(string path)
        {
            try
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Read(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException)
            {
                return null;
            }
        }

        public static VideoFormatInfo? Read(Stream stream)
        {
            GoProGpmf.Box? moov = GoProGpmf.FindChild(stream, 0, stream.Length, "moov");
            if (moov == null)
            {
                return null;
            }
            foreach (GoProGpmf.Box trak in GoProGpmf.Children(stream, moov.Value.DataStart, moov.Value.End).Where(b => b.Type == "trak"))
            {
                GoProGpmf.Box? mdia = GoProGpmf.FindChild(stream, trak.DataStart, trak.End, "mdia");
                if (mdia == null)
                {
                    continue;
                }
                GoProGpmf.Box? hdlr = GoProGpmf.FindChild(stream, mdia.Value.DataStart, mdia.Value.End, "hdlr");
                GoProGpmf.Box? mdhd = GoProGpmf.FindChild(stream, mdia.Value.DataStart, mdia.Value.End, "mdhd");
                GoProGpmf.Box? minf = GoProGpmf.FindChild(stream, mdia.Value.DataStart, mdia.Value.End, "minf");
                GoProGpmf.Box? stbl = minf == null ? null : GoProGpmf.FindChild(stream, minf.Value.DataStart, minf.Value.End, "stbl");
                if (hdlr == null || stbl == null || !IsVideoHandler(GoProGpmf.ReadBoxData(stream, hdlr.Value)))
                {
                    continue;
                }
                byte[]? stsd = GoProGpmf.Table(stream, stbl.Value, "stsd");
                // version/flags (4), entry count (4), then the first visual sample entry:
                // size (4), format (4), reserved (6), data ref index (2), pre-defined/reserved (16),
                // width (2), height (2)
                if (stsd == null || stsd.Length < 44)
                {
                    continue;
                }
                string fourCC = Encoding.ASCII.GetString(stsd, 12, 4);
                int width = (stsd[40] << 8) | stsd[41];
                int height = (stsd[42] << 8) | stsd[43];
                uint timescale = mdhd == null ? 0 : GoProGpmf.ReadTimescale(stream, mdhd.Value);
                double fps = FrameRate(GoProGpmf.Table(stream, stbl.Value, "stts"), timescale);
                return new VideoFormatInfo(CodecFor(fourCC), fourCC, width, height, fps);
            }
            return null;
        }

        // hdlr: version/flags (4), pre-defined (4), handler type (4)
        private static bool IsVideoHandler(byte[] hdlr) =>
            hdlr.Length >= 12 && Encoding.ASCII.GetString(hdlr, 8, 4) == "vide";

        private static VideoCodec CodecFor(string fourCC) => fourCC switch
        {
            "avc1" or "avc3" => VideoCodec.H264,
            "hvc1" or "hev1" => VideoCodec.Hevc,
            _ => VideoCodec.Other,
        };

        /// <summary>Frames per second: total samples over total duration from the time-to-sample
        /// table (0 when it's missing).</summary>
        private static double FrameRate(byte[]? stts, uint timescale)
        {
            if (stts == null || timescale == 0)
            {
                return 0;
            }
            int entries = (int)GoProGpmf.BE32(stts, 4);
            long samples = 0;
            long ticks = 0;
            for (int e = 0; e < entries; e++)
            {
                uint count = GoProGpmf.BE32(stts, 8 + e * 8);
                uint delta = GoProGpmf.BE32(stts, 12 + e * 8);
                samples += count;
                ticks += (long)count * delta;
            }
            return ticks == 0 ? 0 : samples * (double)timescale / ticks;
        }
    }
}

namespace YamuraView.Core
{
    /// <summary>One channel's statistics for File Info.</summary>
    public sealed record ChannelInfo(
        string Name,
        string RawId,
        int Samples,
        float FirstTime,
        float LastTime,
        float Min,
        float Max)
    {
        /// <summary>Has samples and its value changes - a constant channel (an unconnected
        /// input, a switch never used) is not live.</summary>
        public bool IsLive => Samples > 1 && Max > Min;

        /// <summary>Average samples per second over the channel's own time span; 0 when it
        /// has fewer than two samples.</summary>
        public float RateHz => Samples > 1 && LastTime > FirstTime ? (Samples - 1) / (LastTime - FirstTime) : 0;
    }

    /// <summary>One run's statistics for File Info: the file, its length, and its channels.</summary>
    public sealed class RunFileInfo
    {
        public string RunName { get; init; } = "";
        public string FilePath { get; init; } = "";
        public long FileSizeBytes { get; init; } = -1;
        public float StartTime { get; init; }
        public float EndTime { get; init; }
        public float Duration => EndTime > StartTime ? EndTime - StartTime : 0;
        /// <summary>Seconds between the earliest and latest channel start. A few seconds is
        /// normal (nodes start sending at different times); much more than the run's length
        /// means the nodes' clocks disagree and their channels won't line up in time.</summary>
        public float StartSpread { get; init; }
        public bool ClocksDisagree => StartSpread > Math.Max(5.0F, Duration);
        public IReadOnlyList<ChannelInfo> Channels { get; init; } = Array.Empty<ChannelInfo>();
        public int LiveChannels => Channels.Count(c => c.IsLive);
        public long TotalSamples => Channels.Sum(c => (long)c.Samples);

        // the timestamp channel is internal - every record has one, so it's not listed
        const string TimeChannel = "Time";
        // channels YamuraView works out after loading (Distance, DeltaTime, TotalG) aren't in the file
        const string CalculatedSource = "Calculated";

        public static RunFileInfo From(RunData run)
        {
            List<ChannelInfo> channels = new();
            foreach (KeyValuePair<string, DataChannel> entry in run.channels)
            {
                if (entry.Key == TimeChannel || entry.Value.ChannelSource == CalculatedSource)
                {
                    continue;
                }
                SortedList<float, float> points = entry.Value.DataPoints;
                float min = float.NaN, max = float.NaN;
                if (points.Count > 0)
                {
                    min = float.MaxValue;
                    max = float.MinValue;
                    foreach (float value in points.Values)
                    {
                        if (float.IsNaN(value))
                        {
                            continue;
                        }
                        min = Math.Min(min, value);
                        max = Math.Max(max, value);
                    }
                    if (min > max)
                    {
                        min = max = float.NaN;
                    }
                }
                channels.Add(new ChannelInfo(
                    entry.Key,
                    run.RawChannelIds.TryGetValue(entry.Key, out string? raw) ? raw : "",
                    points.Count,
                    points.Count > 0 ? points.Keys[0] : 0,
                    points.Count > 0 ? points.Keys[points.Count - 1] : 0,
                    min,
                    max));
            }
            channels.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            // Run length: the longest single channel's first-to-last span. Each node stamps its
            // records with its own clock, so first-to-last across all channels would include any
            // offset between node clocks; that offset is reported separately.
            List<ChannelInfo> withData = channels.Where(c => c.Samples > 1).ToList();
            ChannelInfo? longest = withData.OrderByDescending(c => c.LastTime - c.FirstTime).FirstOrDefault();
            float spread = withData.Count > 0 ? withData.Max(c => c.FirstTime) - withData.Min(c => c.FirstTime) : 0;
            return new RunFileInfo
            {
                RunName = run.runName,
                FilePath = run.fileName,
                FileSizeBytes = run.FileSizeBytes,
                StartTime = longest?.FirstTime ?? 0,
                EndTime = longest?.LastTime ?? 0,
                StartSpread = spread,
                Channels = channels,
            };
        }

        /// <summary>"18.0 KB", "16.4 MB"; "unknown" for -1.</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes < 0)
            {
                return "unknown";
            }
            if (bytes < 1024)
            {
                return $"{bytes} bytes";
            }
            string[] units = { "KB", "MB", "GB" };
            double size = bytes;
            int unit = -1;
            do
            {
                size /= 1024;
                unit++;
            }
            while (size >= 1024 && unit < units.Length - 1);
            return $"{size:0.0} {units[unit]}";
        }

        /// <summary>"1:23.4" for seconds, "1:02:03" past an hour.</summary>
        public static string FormatDuration(float seconds)
        {
            TimeSpan span = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes}:{span.Seconds:00}.{span.Milliseconds / 100}";
        }
    }
}

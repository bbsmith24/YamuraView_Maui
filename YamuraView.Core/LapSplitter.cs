namespace YamuraView.Core
{
    /// <summary>
    /// Lap overlay: cuts a run into one run per complete lap of a circuit track map, so laps can
    /// be compared against each other on the charts like separate runs. Each lap run holds the
    /// source run's channels between its start-line crossing and the next one, plus
    /// <see cref="PadSeconds"/> either side. The padding keeps a GPS fix beyond each crossing, so
    /// the lap run itself still crosses the start line at both ends: re-aligning it, its lap/sector
    /// timing and its Delta-T window all come out the same as for the source run. Timestamps
    /// stay raw. The lap run's offsets put its start-line crossing at aligned time and distance
    /// zero, the same anchor <see cref="TrackMapAlignment"/> uses, so every lap starts at 0.
    /// </summary>
    public static class LapSplitter
    {
        /// <summary>Data kept either side of a lap's start and end crossings, seconds.</summary>
        public const float PadSeconds = 1.0f;

        /// <summary>The calculated channel keyed by distance (value = time), not by time.</summary>
        private const string DistanceKeyedChannel = "xDistance";

        /// <summary>
        /// One run per complete lap of <paramref name="run"/> against the circuit
        /// <paramref name="map"/>, in lap order. Empty when the map isn't a circuit or the run has
        /// no complete lap. The calculated Delta-T channel isn't copied: it's recomputed for the
        /// lap runs against whatever base run is chosen.
        /// </summary>
        public static List<RunData> Split(RunData run, TrackMap map)
        {
            List<RunData> laps = new();
            if (!map.SameStartFinish || map.StartLine == null)
            {
                return laps;
            }
            foreach (LapTiming lap in TrackMapGeometry.BuildTiming(run, map).Laps)
            {
                if (lap.EndTime.HasValue)
                {
                    laps.Add(ExtractLap(run, lap, lap.EndTime.Value));
                }
            }
            return laps;
        }

        /// <summary>Lap run name: the source run, lap number and lap time, "sdLog031 L3 (1:42.317)".</summary>
        public static string LapRunName(RunData source, LapTiming lap) =>
            $"{source.runName} L{lap.LapNumber}" + (lap.LapTime.HasValue ? $" ({FormatLapTime(lap.LapTime.Value)})" : "");

        public static string FormatLapTime(float seconds)
        {
            int minutes = (int)(seconds / 60f);
            float rem = seconds - minutes * 60f;
            return minutes > 0 ? $"{minutes}:{rem:00.000}" : $"{rem:0.000}";
        }

        private static RunData ExtractLap(RunData source, LapTiming lap, float endTime)
        {
            RunData lapRun = new(LapRunName(source, lap))
            {
                fileName = source.fileName,
                FileSizeBytes = source.FileSizeBytes,
                dateStr = source.dateStr,
                timeStr = source.timeStr,
                GpsUtcOffsetSeconds = source.GpsUtcOffsetSeconds,
                LapSourceRunName = source.runName,
                LapNumber = lap.LapNumber,
                LapTime = lap.LapTime,
            };
            foreach ((string name, string rawId) in source.RawChannelIds)
            {
                lapRun.RawChannelIds[name] = rawId;
            }

            float t0 = lap.StartTime - PadSeconds;
            float t1 = endTime + PadSeconds;
            float? d0 = TrackMapAlignment.DistanceAtTime(source, t0);
            float? d1 = TrackMapAlignment.DistanceAtTime(source, t1);

            foreach ((string name, DataChannel channel) in source.channels)
            {
                if (name == DeltaTime.ChannelName)
                {
                    continue;
                }
                lapRun.AddChannel(name, channel.ChannelDescription, channel.ChannelSource, lapRun.runName, channel.ChannelScale);
                if (name == DistanceKeyedChannel)
                {
                    if (d0.HasValue && d1.HasValue)
                    {
                        CopyRange(channel, lapRun.channels[name], d0.Value, d1.Value);
                    }
                }
                else
                {
                    CopyRange(channel, lapRun.channels[name], t0, t1);
                }
            }

            lapRun.TimeOffset = TrackMapAlignment.AnchorTime - lap.StartTime;
            float? startDistance = TrackMapAlignment.DistanceAtTime(source, lap.StartTime);
            if (startDistance.HasValue)
            {
                lapRun.DistanceOffset = TrackMapAlignment.AnchorDistance - startDistance.Value;
            }
            return lapRun;
        }

        /// <summary>Copies the points of <paramref name="from"/> with keys in [lo, hi] into
        /// <paramref name="to"/>.</summary>
        private static void CopyRange(DataChannel from, DataChannel to, float lo, float hi)
        {
            IList<float> keys = from.DataPoints.Keys;
            IList<float> values = from.DataPoints.Values;
            // first index with key >= lo
            int first = 0, last = keys.Count;
            while (first < last)
            {
                int mid = (first + last) / 2;
                if (keys[mid] < lo)
                {
                    first = mid + 1;
                }
                else
                {
                    last = mid;
                }
            }
            for (int i = first; i < keys.Count && keys[i] <= hi; i++)
            {
                to.AddPoint(keys[i], values[i]);
            }
        }
    }
}

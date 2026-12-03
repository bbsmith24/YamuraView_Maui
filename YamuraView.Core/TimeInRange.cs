namespace YamuraView.Core
{
    /// <summary>
    /// Time a channel spends in each of a set of equal-width value ranges (bars) - e.g. time at each
    /// throttle position. Each sample's value is held until the next sample, so sample i adds
    /// t[i+1] - t[i] to the bar its value falls in. Gaps much longer than the usual sample interval
    /// (logging paused, a dropout) count for nothing, and values outside [min, max] count for no bar.
    /// </summary>
    public static class TimeInRange
    {
        /// <summary>A gap longer than this many usual sample intervals counts for nothing.</summary>
        public const float GapFactor = 5f;

        /// <summary>The bar a value falls in, or -1 outside [min, max]. The top bar includes max.</summary>
        public static int BarFor(float value, float min, float max, int bars)
        {
            if (bars <= 0 || float.IsNaN(value) || value < min || value > max || max <= min)
            {
                return -1;
            }
            int bar = (int)((value - min) / (max - min) * bars);
            return Math.Min(bar, bars - 1);
        }

        /// <summary>The usual (median) interval between samples, or 0 with fewer than two.</summary>
        public static float TypicalInterval(IList<float> times)
        {
            if (times.Count < 2)
            {
                return 0;
            }
            // a sample of up to 1000 intervals across the run is plenty for the median
            int step = Math.Max(1, (times.Count - 1) / 1000);
            List<float> intervals = new();
            for (int i = 0; i + 1 < times.Count; i += step)
            {
                float dt = times[i + 1] - times[i];
                if (dt > 0)
                {
                    intervals.Add(dt);
                }
            }
            if (intervals.Count == 0)
            {
                return 0;
            }
            intervals.Sort();
            return intervals[intervals.Count / 2];
        }

        /// <summary>
        /// Seconds in each bar. <paramref name="times"/> ascending, index-aligned with
        /// <paramref name="values"/>. With a window, only time inside [windowMin, windowMax] counts.
        /// </summary>
        public static double[] Compute(IList<float> times, IList<float> values, float min, float max, int bars,
            float? windowMin = null, float? windowMax = null)
        {
            double[] result = new double[Math.Max(bars, 0)];
            if (bars <= 0 || max <= min || times.Count < 2)
            {
                return result;
            }
            float maxGap = TypicalInterval(times) * GapFactor;
            float lo = windowMin ?? float.MinValue;
            float hi = windowMax ?? float.MaxValue;
            for (int i = 0; i + 1 < times.Count; i++)
            {
                float start = times[i];
                float end = times[i + 1];
                if (end <= start || end - start > maxGap || end <= lo || start >= hi)
                {
                    continue;
                }
                int bar = BarFor(values[i], min, max, bars);
                if (bar < 0)
                {
                    continue;
                }
                result[bar] += Math.Min(end, hi) - Math.Max(start, lo);
            }
            return result;
        }
    }
}

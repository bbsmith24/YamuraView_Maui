using System.Globalization;
using YamuraView.Core;

namespace YamuraView;

/// <summary>How the bar chart's bar heights are shown.</summary>
public enum BarChartUnits
{
    /// <summary>Seconds in each range.</summary>
    Seconds,
    /// <summary>Percent of the run's counted time - compares runs of different lengths.</summary>
    Percent,
}

/// <summary>
/// Time-in-range bar chart for one channel (time at each throttle position, say): the channel's
/// range is split into <see cref="BarCount"/> equal bars, and each bar's height is the time the
/// channel spent in it (<see cref="TimeInRange"/>). Every shown run gets its own bar in each range,
/// side by side, in its run color. Follows the Strip Chart zoom window (only time inside it counts)
/// and outlines the bar each run's cursor value is in.
/// </summary>
public class BarChartDrawable : IDrawable
{
    public DataLogger DataLogger { get; set; } = null!;
    public string Channel { get; set; } = "";
    public int BarCount { get; set; } = 10;
    /// <summary>Range of the bars; null = fitted to the channel's data in the shown runs.</summary>
    public float? RangeMin { get; set; }
    public float? RangeMax { get; set; }
    public BarChartUnits Units { get; set; } = BarChartUnits.Seconds;
    /// <summary>Runs hidden from every chart (Files > Show / Hide Runs).</summary>
    public ISet<string>? HiddenRuns { get; set; }
    /// <summary>Display filters by channel name, shared with the other charts.</summary>
    public IReadOnlyDictionary<string, ChannelFilterSettings>? ChannelFilters { get; set; }
    /// <summary>Per-run raw-time window from a Strip Chart zoom (null = whole runs).</summary>
    public IReadOnlyDictionary<string, (float TMin, float TMax)>? TimeRangeFilter { get; set; }
    /// <summary>Per-run raw cursor time (null = no cursor).</summary>
    public IReadOnlyDictionary<string, float>? CursorTimes { get; set; }

    sealed class RunBars
    {
        public RunData Run = null!;
        public int RunIndex;
        public IList<float> Times = null!;
        public IList<float> Values = null!;
        public double[] Seconds = Array.Empty<double>();
        public double Total;
        // raw-time window counted: start to finish of the run, narrowed by the zoom window
        public float WindowMin = float.MinValue, WindowMax = float.MaxValue;
        // false when the run has no start-to-finish window (no track map, or it never crossed both)
        public bool StartToFinish;
    }

    // the bars cost a pass over every sample - redone only when an input changes, not on cursor repaints
    int? cachedKey;
    List<RunBars> cachedRuns = new();
    float cachedMin, cachedMax;

    int ComputeKey()
    {
        HashCode hash = new();
        hash.Add(Channel);
        hash.Add(BarCount);
        hash.Add(RangeMin);
        hash.Add(RangeMax);
        hash.Add(DataLogger.runData.Count);
        // the start/finish lines come from the active track map
        hash.Add(DataLogger.AlignmentTrackMap != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(DataLogger.AlignmentTrackMap) : 0);
        foreach (RunData run in DataLogger.runData)
        {
            hash.Add(run.runName);
            hash.Add(HiddenRuns?.Contains(run.runName) == true);
            if (run.channels.TryGetValue(Channel, out DataChannel? chan))
            {
                hash.Add(chan);
                hash.Add(chan.DataPoints.Count);
            }
        }
        if (ChannelFilters != null && ChannelFilters.TryGetValue(Channel, out ChannelFilterSettings? filter))
        {
            hash.Add(filter.Type);
            hash.Add(filter.WindowSize);
        }
        if (TimeRangeFilter != null)
        {
            foreach ((string runName, (float tMin, float tMax)) in TimeRangeFilter)
            {
                hash.Add(runName);
                hash.Add(tMin);
                hash.Add(tMax);
            }
        }
        return hash.ToHashCode();
    }

    void Rebuild()
    {
        cachedRuns = new();
        ChannelFilterSettings? filter = ChannelFilters != null && ChannelFilters.TryGetValue(Channel, out ChannelFilterSettings? f) ? f : null;
        float dataMin = float.MaxValue, dataMax = float.MinValue;
        for (int runIdx = 0; runIdx < DataLogger.runData.Count; runIdx++)
        {
            RunData run = DataLogger.runData[runIdx];
            if (HiddenRuns?.Contains(run.runName) == true ||
                !run.channels.TryGetValue(Channel, out DataChannel? chan) || chan.DataPoints.Count < 2)
            {
                continue;
            }
            RunBars bars = new()
            {
                Run = run,
                RunIndex = runIdx,
                Times = chan.DataPoints.Keys,
                Values = ChannelFilter.Apply(chan.DataPoints.Values, filter),
            };
            // only time between the run's start and finish crossings counts (all of it when the
            // run has none), narrowed further by a Strip Chart zoom
            if (DeltaTime.TimingWindow(run, DataLogger.AlignmentTrackMap) is (float start, float finish))
            {
                bars.WindowMin = start;
                bars.WindowMax = finish;
                bars.StartToFinish = true;
            }
            if (TimeRangeFilter != null && TimeRangeFilter.TryGetValue(run.runName, out (float TMin, float TMax) zoom))
            {
                bars.WindowMin = Math.Max(bars.WindowMin, zoom.TMin);
                bars.WindowMax = Math.Min(bars.WindowMax, zoom.TMax);
            }
            // the fitted range covers what's inside the window
            for (int i = 0; i < bars.Times.Count; i++)
            {
                if (bars.Times[i] < bars.WindowMin || bars.Times[i] > bars.WindowMax)
                {
                    continue;
                }
                float v = bars.Values[i];
                if (!float.IsNaN(v))
                {
                    dataMin = Math.Min(dataMin, v);
                    dataMax = Math.Max(dataMax, v);
                }
            }
            cachedRuns.Add(bars);
        }
        if (dataMin > dataMax)
        {
            dataMin = 0;
            dataMax = 1;
        }
        float min = RangeMin ?? dataMin;
        float max = RangeMax ?? dataMax;
        if (max <= min)
        {
            // a flat channel still gets a visible range
            max = min + 1;
        }
        cachedMin = min;
        cachedMax = max;
        foreach (RunBars bars in cachedRuns)
        {
            bars.Seconds = bars.WindowMax > bars.WindowMin
                ? TimeInRange.Compute(bars.Times, bars.Values, min, max, BarCount, bars.WindowMin, bars.WindowMax)
                : new double[BarCount];
            bars.Total = bars.Seconds.Sum();
        }
    }

    /// <summary>The bar the run's value at its cursor time is in, or -1.</summary>
    int CursorBar(RunBars bars)
    {
        if (CursorTimes == null || !CursorTimes.TryGetValue(bars.Run.runName, out float time))
        {
            return -1;
        }
        // the last sample at or before the cursor (values are held until the next sample)
        int lo = 0, hi = bars.Times.Count - 1;
        if (time < bars.Times[0])
        {
            return -1;
        }
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (bars.Times[mid] <= time)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return TimeInRange.BarFor(bars.Values[lo], cachedMin, cachedMax, BarCount);
    }

    static string FormatNumber(float value)
    {
        float abs = Math.Abs(value);
        string format = abs >= 100 || value == MathF.Round(value) ? "0" : abs >= 10 ? "0.#" : "0.##";
        return value.ToString(format, CultureInfo.CurrentCulture);
    }

    /// <summary>A round step giving about <paramref name="count"/> grid lines up to <paramref name="max"/>.</summary>
    static double NiceStep(double max, int count)
    {
        if (max <= 0)
        {
            return 1;
        }
        double raw = max / count;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double normalized = raw / magnitude;
        double nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return nice * magnitude;
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Colors.Black;
        canvas.FillRectangle(dirtyRect);
        if (string.IsNullOrEmpty(Channel))
        {
            DrawCenteredMessage(canvas, dirtyRect, "Pick a channel in Channels > Bar Chart");
            return;
        }
        if (BarCount < 1)
        {
            return;
        }

        int key = ComputeKey();
        if (key != cachedKey)
        {
            Rebuild();
            cachedKey = key;
        }
        List<RunBars> runs = cachedRuns.Where(r => r.Total > 0).ToList();
        if (runs.Count == 0)
        {
            DrawCenteredMessage(canvas, dirtyRect, $"No {Channel} data in the shown runs");
            return;
        }

        bool percent = Units == BarChartUnits.Percent;
        double Height(RunBars bars, int bar) => percent ? bars.Seconds[bar] / bars.Total * 100 : bars.Seconds[bar];
        double top = runs.Max(r => Enumerable.Range(0, BarCount).Max(b => Height(r, b)));
        double step = NiceStep(top, 4);
        double axisMax = Math.Max(step, Math.Ceiling(top / step) * step);

        const float leftMargin = 46, rightMargin = 8, topMargin = 22, bottomMargin = 18;
        float plotLeft = dirtyRect.Left + leftMargin;
        float plotRight = dirtyRect.Right - rightMargin;
        float plotTop = dirtyRect.Top + topMargin;
        float plotBottom = dirtyRect.Bottom - bottomMargin;
        float plotWidth = plotRight - plotLeft;
        float plotHeight = plotBottom - plotTop;
        if (plotWidth < 20 || plotHeight < 20)
        {
            return;
        }
        float ScaleY(double value) => plotBottom - (float)(value / axisMax) * plotHeight;

        // title
        canvas.FontColor = Colors.LightGray;
        canvas.FontSize = 12;
        string unitsText = percent ? "% of time" : "seconds";
        // runs without start/finish crossings (no track map, or not crossed) count all their time
        int wholeRuns = runs.Count(r => !r.StartToFinish);
        string scope = wholeRuns == 0 ? "start to finish"
            : wholeRuns == runs.Count ? "whole run - no start/finish"
            : $"{wholeRuns} run(s) whole - no start/finish";
        canvas.DrawString($"{Channel} - time in range ({unitsText}, {scope})", dirtyRect.Left + 4, dirtyRect.Top + 2, dirtyRect.Width - 8, 18,
            HorizontalAlignment.Left, VerticalAlignment.Center);

        // horizontal grid and Y labels
        canvas.FontSize = 10;
        for (double v = 0; v <= axisMax + step / 2; v += step)
        {
            float y = ScaleY(v);
            canvas.StrokeColor = v == 0 ? Colors.DimGray : Color.FromRgba(80, 80, 80, 255);
            canvas.StrokeSize = v == 0 ? 1 : 0.5f;
            canvas.DrawLine(plotLeft, y, plotRight, y);
            canvas.FontColor = Colors.Gray;
            string label = percent ? $"{v.ToString("0.#", CultureInfo.CurrentCulture)}%" : v.ToString("0.##", CultureInfo.CurrentCulture);
            canvas.DrawString(label, dirtyRect.Left, y - 7, leftMargin - 4, 14, HorizontalAlignment.Right, VerticalAlignment.Center);
        }

        // bars: one group per range, one bar per run in the group
        float groupWidth = plotWidth / BarCount;
        float groupGap = Math.Min(groupWidth * 0.2f, 12);
        float barWidth = (groupWidth - groupGap) / runs.Count;
        int[] cursorBars = runs.Select(CursorBar).ToArray();
        for (int bar = 0; bar < BarCount; bar++)
        {
            float groupLeft = plotLeft + bar * groupWidth + groupGap / 2;
            for (int r = 0; r < runs.Count; r++)
            {
                double value = Height(runs[r], bar);
                float x = groupLeft + r * barWidth;
                float y = ScaleY(value);
                canvas.FillColor = ChartColors.ForRunIndex(runs[r].RunIndex);
                if (value > 0)
                {
                    canvas.FillRectangle(x, y, Math.Max(barWidth - 1, 1), plotBottom - y);
                }
                if (cursorBars[r] == bar)
                {
                    canvas.StrokeColor = Colors.White;
                    canvas.StrokeSize = 2;
                    canvas.DrawRectangle(x, Math.Min(y, plotBottom - 2), Math.Max(barWidth - 1, 1), Math.Max(plotBottom - y, 2));
                }
            }
        }

        // X labels: the range edges, thinned to fit
        canvas.FontColor = Colors.Gray;
        canvas.FontSize = 10;
        float barValueWidth = (cachedMax - cachedMin) / BarCount;
        int labelEvery = Math.Max(1, (int)Math.Ceiling(40 / groupWidth));
        for (int edge = 0; edge <= BarCount; edge += labelEvery)
        {
            float x = plotLeft + edge * groupWidth;
            canvas.StrokeColor = Colors.DimGray;
            canvas.StrokeSize = 1;
            canvas.DrawLine(x, plotBottom, x, plotBottom + 3);
            canvas.DrawString(FormatNumber(cachedMin + edge * barValueWidth), x - 30, plotBottom + 3, 60, 12,
                HorizontalAlignment.Center, VerticalAlignment.Top);
        }

        // run legend when several runs share the chart
        if (runs.Count > 1)
        {
            float y = plotTop + 2;
            canvas.FontSize = 10;
            foreach (RunBars bars in runs)
            {
                canvas.FillColor = ChartColors.ForRunIndex(bars.RunIndex);
                canvas.FillRectangle(plotRight - 120, y + 2, 8, 8);
                canvas.FontColor = Colors.LightGray;
                canvas.DrawString(bars.Run.runName, plotRight - 108, y, 108, 12, HorizontalAlignment.Left, VerticalAlignment.Center);
                y += 13;
            }
        }
    }

    static void DrawCenteredMessage(ICanvas canvas, RectF dirtyRect, string message)
    {
        canvas.FontColor = Colors.Gray;
        canvas.FontSize = 14;
        canvas.DrawString(message, dirtyRect, HorizontalAlignment.Center, VerticalAlignment.Center);
    }
}

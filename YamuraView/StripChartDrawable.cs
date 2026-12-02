using YamuraView.Core;

namespace YamuraView;

/// <summary>
/// Plot of one or more channels across all loaded runs against a shared X-axis channel
/// (equivalent to the WinForms app's "Strip Chart" with its X-axis combo box). When
/// <see cref="XAxisChannel"/> is "Time" (the default), each run's TimeOffset (from
/// AlignTime) shifts its data so runs line up; for any other X-axis channel, points are
/// joined to each Y channel by matching timestamp, same as the XY charts. Which (run,
/// channel) combinations are plotted is driven by <see cref="SelectedSeries"/>, matching
/// the WinForms tri-state tree's per-run channel selection - set by the page hosting
/// this drawable.
/// </summary>
public class StripChartDrawable : IDrawable
{
    public const string TimeAxis = "Time";
    public const float DefaultPenWidth = 1.5f;

    public DataLogger DataLogger { get; set; } = null!;
    public string XAxisChannel { get; set; } = TimeAxis;
    public ISet<(string RunName, string ChannelName)> SelectedSeries { get; set; } = new HashSet<(string, string)>();

    /// <summary>
    /// Runs hidden from every chart (Files > Show / Hide Runs) - none of their channels are drawn,
    /// but their selections are kept, so showing the run again brings the same channels back.
    /// </summary>
    public ISet<string>? HiddenRuns { get; set; }

    private bool IsShown(RunData run, string channelName) =>
        SelectedSeries.Contains((run.runName, channelName)) && !(HiddenRuns?.Contains(run.runName) ?? false);

    /// <summary>X-axis value to draw the vertical cursor line at; null hides it.</summary>
    public float? CursorTime { get; set; }

    /// <summary>Pixel Y of the pointer that last placed the cursor; null when unknown. The
    /// cursor readout flips to the bottom of the plot while the pointer is in the top half,
    /// so the text is never under what the user is pointing at.</summary>
    public float? CursorPixelY { get; set; }

    /// <summary>Whether this chart's traces draw as connected lines or individual points - set
    /// independently per chart, not shared with Track Map/Traction Circle.</summary>
    public ChartDisplayMode DisplayMode { get; set; } = ChartDisplayMode.Line;

    /// <summary>
    /// Which stacked subgraph band (0-based) each channel name plots in - matches the WinForms
    /// app's "Assign to Graph" feature, letting channels with unrelated units (e.g. RPM vs.
    /// G-force) share the Strip Chart without sharing a Y scale. A channel missing from this
    /// map (or a null map) plots in band 0, so this is fully backward compatible with a single,
    /// full-height graph.
    /// </summary>
    public IReadOnlyDictionary<string, int>? ChannelGraphIndex { get; set; }

    private int GraphIndexFor(string channelName) =>
        ChannelGraphIndex != null && ChannelGraphIndex.TryGetValue(channelName, out int idx) ? idx : 0;

    /// <summary>
    /// Trace color for one specific (run, channel) pair, overriding the normal per-run
    /// auto-assigned color - scoped to just that one data set's instance of the channel, not
    /// shared with other runs' instances of the same channel name. A pair missing from this
    /// map (or a null map) keeps the default per-run color.
    /// </summary>
    public IReadOnlyDictionary<(string RunName, string ChannelName), Color>? ChannelColorOverride { get; set; }

    /// <summary>
    /// Per-channel color from the active channel profile (Channel Setup), used for the channel in
    /// every run - below a per-run override, above the run's auto-assigned color.
    /// </summary>
    public IReadOnlyDictionary<string, Color>? ChannelColor { get; set; }

    private Color ColorFor(RunData run, string channelName) =>
        ChannelColorOverride != null && ChannelColorOverride.TryGetValue((run.runName, channelName), out Color? overrideColor)
            ? overrideColor
            : ChannelColor != null && ChannelColor.TryGetValue(channelName, out Color? channelColor)
                ? channelColor
                : ChartColors.ForRunIndex(DataLogger.runData.IndexOf(run));

    /// <summary>
    /// Trace pen width (in pixels) per channel name - applies to every run's instance of the
    /// channel at once, like <see cref="InvertedChannels"/>. In point display mode it's the
    /// point radius instead. A channel missing from this map (or a null map) draws at
    /// <see cref="DefaultPenWidth"/>.
    /// </summary>
    public IReadOnlyDictionary<string, float>? ChannelPenWidth { get; set; }

    private float PenWidthFor(string channelName) =>
        ChannelPenWidth != null && ChannelPenWidth.TryGetValue(channelName, out float width) ? width : DefaultPenWidth;

    /// <summary>Display-only smoothing per channel name (see <see cref="ChannelFilter"/>),
    /// applied when building the cached display series - the raw data is never modified.
    /// Covers the Y channels and a non-Time X axis channel alike. A channel missing from
    /// this map (or a null map) draws unfiltered. Shared with the XY charts.</summary>
    public IReadOnlyDictionary<string, ChannelFilterSettings>? ChannelFilters { get; set; }

    private ChannelFilterSettings? FilterFor(string channelName) =>
        ChannelFilters != null && ChannelFilters.TryGetValue(channelName, out ChannelFilterSettings? settings) ? settings : null;

    /// <summary>
    /// Channel names whose trace is flipped vertically within its subgraph band - matches the
    /// WinForms tree's "Invert" context menu item, which also applies to every run's instance
    /// of the channel at once. Only mirrors where the trace is drawn; the band's shared Y-axis
    /// min/max labels are unaffected (same as WinForms, which only marks the channel name).
    /// </summary>
    public ISet<string>? InvertedChannels { get; set; }

    private bool IsInverted(string channelName) => InvertedChannels?.Contains(channelName) == true;

    /// <summary>
    /// Manual X-axis zoom window (axis-space, same units as <see cref="XAxisChannel"/>), set by
    /// dragging a region on the chart. Only the X axis is affected - each band's Y range still
    /// auto-fits the full data, matching the WinForms app (a Strip Chart time-zoom never
    /// rescales Y). Null (either) means auto-fit to the full data range ("Zoom All").
    /// </summary>
    public float? ZoomMinX { get; set; }
    public float? ZoomMaxX { get; set; }

    /// <summary>
    /// Draws the active track map's start/finish/sector crossings as vertical reference lines -
    /// each run's crossing at its own axis position (so on a distance axis they line up across
    /// runs, and on a time axis they fan out by how long each run took to reach them). Only shown
    /// when a map is loaded (<see cref="DataLogger.AlignmentTrackMap"/>) and the X axis is Time or
    /// a Distance channel. Start/Sector/Finish each have their own color (defaulting to the Track
    /// Map overlay's green/gold/red); <see cref="TrackMapLineWidth"/> is shared. A short label
    /// (Start / Finish / S1…) marks each distinct line once.
    /// </summary>
    public bool ShowTrackMapLines { get; set; }
    public Color TrackMapStartColor { get; set; } = Colors.LimeGreen;
    public Color TrackMapSectorColor { get; set; } = Colors.Gold;
    public Color TrackMapFinishColor { get; set; } = Colors.Red;
    public float TrackMapLineWidth { get; set; } = 1f;

    private Color TrackMapColorFor(LineType type) => type switch
    {
        LineType.Start => TrackMapStartColor,
        LineType.Finish => TrackMapFinishColor,
        _ => TrackMapSectorColor,
    };

    /// <summary>
    /// Pixel X coordinates of an in-progress drag-to-zoom selection (both set while dragging),
    /// drawn as a translucent band; null when not dragging. Set by the page hosting this
    /// drawable from pointer-press/move/release events.
    /// </summary>
    public float? DragStartPixelX { get; set; }
    public float? DragCurrentPixelX { get; set; }

    /// <summary>Full (unzoomed) X-axis data range from the most recent Draw(), for sizing a
    /// pan scrollbar; null until something has been plotted.</summary>
    public float? DataMinX => hasValidScale ? cachedFullMinX : null;
    public float? DataMaxX => hasValidScale ? cachedFullMaxX : null;

    // cached from the most recent successful Draw(), so PixelXToTime can invert mouse moves
    // without redoing the whole data scan/range calc on every pointer event
    private float cachedMinX, cachedMaxX, cachedPlotLeft, cachedPlotRight;
    private float cachedFullMinX, cachedFullMaxX;
    private bool hasValidScale;
    private List<(RunData Run, string ChannelName, List<(float X, float Y)> Points)> cachedSeries = new();

    // Draw()'s expensive step is joining every selected channel's points and computing the
    // derived ranges - redoing that on every repaint made touch cursor-scrubbing lag on big
    // logs, so the results are cached and rebuilt only when the input fingerprint changes
    // (cursor moves and zoom changes repaint from the cache). Null fingerprint = cache invalid.
    private int? cachedDataFingerprint;
    private int cachedGraphCount = 1;
    private float[] cachedBandMinY = { -1f };
    private float[] cachedBandMaxY = { 1f };

    // the pixel-space trace paths are cached too (like the WinForms app's cached
    // GraphicsPaths): once the data cache hits, building the paths (a scale + segment per
    // point) is the remaining per-frame cost, and cursor-only repaints don't change the
    // data->pixel mapping at all - they just re-stroke this cached geometry. Keyed on the
    // data fingerprint plus everything else that moves pixels: view size, the zoom window,
    // and which channels are inverted. (A data-space path reused across zooms via a canvas
    // transform - the other WinForms trick - doesn't work here: the X/Y scales are wildly
    // non-uniform and the transform would distort stroke widths.)
    private int? cachedPathKey;
    private List<(RunData Run, string ChannelName, PathF Path)> cachedPaths = new();

    // point-display-mode analogue of cachedPaths: the visible, deduped pixel positions per
    // series - without it every repaint (cursor moves included) rescaled and hit-tested
    // every data point again
    private int? cachedPointKey;
    private List<(RunData Run, string ChannelName, List<(float X, float Y)> Pixels)> cachedPointSeries = new();

    // track-map crossing positions in axis space (per run, per line), plus the label for the
    // representative instance of each line. Recomputed only when the data fingerprint or the
    // active map changes - not on cursor-only repaints. Each entry: axis-space X and an optional
    // label (non-null only on one instance per distinct line, to avoid repeating "S1" per run).
    private int? cachedTrackLineKey;
    private List<(float AxisX, LineType Type, string? Label)> cachedTrackLines = new();

    private int ComputePathKey(int dataFingerprint, RectF dirtyRect, float minX, float maxX)
    {
        HashCode hash = new();
        hash.Add(dataFingerprint);
        hash.Add(dirtyRect.Width);
        hash.Add(dirtyRect.Height);
        hash.Add(minX);
        hash.Add(maxX);
        if (InvertedChannels != null)
        {
            foreach (string name in InvertedChannels)
            {
                hash.Add(name);
            }
        }
        return hash.ToHashCode();
    }

    /// <summary>
    /// Cheap fingerprint of every input the cached data derives from: the X axis channel,
    /// which (run, channel) pairs are selected and how many points they hold, per-run time
    /// offsets, and the subgraph band assignments. O(runs + channels) per frame versus the
    /// O(points) rebuild it avoids. Point counts stand in for content, since channel data is
    /// only ever added wholesale, never edited in place.
    /// </summary>
    private int ComputeDataFingerprint()
    {
        HashCode hash = new();
        hash.Add(XAxisChannel);
        hash.Add(DataLogger.runData.Count);
        hash.Add(SelectedSeries.Count);
        foreach (RunData run in DataLogger.runData)
        {
            hash.Add(run.runName);
            hash.Add(HiddenRuns?.Contains(run.runName) ?? false);   // hiding a run also drops its track lines
            hash.Add(run.TimeOffset);
            hash.Add(run.DistanceOffset);
            if (run.channels.TryGetValue(XAxisChannel, out DataChannel? axisChannel))
            {
                hash.Add(axisChannel.DataPoints.Count);
            }
            foreach ((string channelName, DataChannel channel) in run.channels)
            {
                if (IsShown(run, channelName))
                {
                    hash.Add(channelName);
                    hash.Add(channel); // identity: a recalculated channel (e.g. TotalG) is a new object
                    hash.Add(channel.DataPoints.Count);
                }
            }
        }
        if (ChannelGraphIndex != null)
        {
            foreach ((string channelName, int graphIndex) in ChannelGraphIndex)
            {
                hash.Add(channelName);
                hash.Add(graphIndex);
            }
        }
        if (ChannelFilters != null)
        {
            foreach ((string channelName, ChannelFilterSettings settings) in ChannelFilters)
            {
                hash.Add(channelName);
                hash.Add(settings.Type);
                hash.Add(settings.WindowSize);
            }
        }
        return hash.ToHashCode();
    }

    /// <summary>
    /// Rebuilds everything derived purely from the data/selection/axis inputs: the joined
    /// per-series point lists (a timestamp join when the X axis isn't Time), the axis
    /// conversion curves, the full X range, and each subgraph band's Y range. Split out of
    /// Draw() and guarded by <see cref="ComputeDataFingerprint"/> because it touches every
    /// data point - repaints that only move the cursor or the zoom window reuse the cache.
    /// </summary>
    private void RebuildDataCache(bool xIsTime)
    {
        // a distance X axis gets the per-run DistanceOffset the same way Time gets
        // TimeOffset, so distance alignment (auto or via the wizard) shifts the display
        bool xIsDistance = !xIsTime && XAxisChannel.StartsWith("Distance", StringComparison.OrdinalIgnoreCase);

        List<(RunData Run, string ChannelName, List<(float X, float Y)> Points)> series = new();
        foreach (RunData run in DataLogger.runData)
        {
            float distanceOffset = xIsDistance ? run.DistanceOffset : 0f;
            DataChannel? xChan = null;
            if (!xIsTime && !run.channels.TryGetValue(XAxisChannel, out xChan))
            {
                continue;
            }
            // display filter for a non-Time X axis channel, applied once per run (the Y
            // channels each filter their own values below); index-aligned with xChan's keys
            IList<float>? xValues = xChan != null
                ? ChannelFilter.Apply(xChan.DataPoints.Values, FilterFor(XAxisChannel))
                : null;

            foreach ((string channelName, DataChannel yChan) in run.channels)
            {
                if (!IsShown(run, channelName) || yChan.DataPoints.Count == 0)
                {
                    continue;
                }
                List<(float, float)> points = new();
                IList<float> yValues = ChannelFilter.Apply(yChan.DataPoints.Values, FilterFor(channelName));
                IList<float> yTimes = yChan.DataPoints.Keys;
                for (int i = 0; i < yTimes.Count; i++)
                {
                    float time = yTimes[i];
                    float xVal;
                    if (xIsTime)
                    {
                        xVal = time + run.TimeOffset;
                    }
                    else
                    {
                        int xIdx = xChan!.DataPoints.IndexOfKey(time);
                        if (xIdx < 0)
                        {
                            continue;
                        }
                        xVal = xValues![xIdx] + distanceOffset;
                    }
                    points.Add((xVal, yValues[i]));
                }
                if (points.Count > 0)
                {
                    series.Add((run, channelName, points));
                }
            }
        }

        cachedSeries = series;

        float minX = float.MaxValue, maxX = float.MinValue;
        foreach ((_, _, List<(float X, float Y)> points) in series)
        {
            foreach ((float x, _) in points)
            {
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
            }
        }
        if (minX >= maxX)
        {
            minX -= 1f;
            maxX += 1f;
        }
        cachedFullMinX = minX;
        cachedFullMaxX = maxX;

        // one Y range per stacked subgraph band, from only the channels assigned to it -
        // matches the WinForms app's "Assign to Graph" feature (e.g. RPM in its own band so
        // it doesn't get flattened by sharing a Y scale with G-force channels)
        int graphCount = 1;
        foreach ((_, string channelName, _) in series)
        {
            graphCount = Math.Max(graphCount, GraphIndexFor(channelName) + 1);
        }
        float[] bandMinY = new float[graphCount];
        float[] bandMaxY = new float[graphCount];
        for (int g = 0; g < graphCount; g++)
        {
            bandMinY[g] = float.MaxValue;
            bandMaxY[g] = float.MinValue;
        }
        foreach ((_, string channelName, List<(float X, float Y)> points) in series)
        {
            int g = GraphIndexFor(channelName);
            foreach ((_, float y) in points)
            {
                bandMinY[g] = Math.Min(bandMinY[g], y);
                bandMaxY[g] = Math.Max(bandMaxY[g], y);
            }
        }
        for (int g = 0; g < graphCount; g++)
        {
            if (bandMinY[g] > bandMaxY[g])
            {
                // no channel ended up assigned to this band (a gap in saved graph indices)
                bandMinY[g] = -1f;
                bandMaxY[g] = 1f;
            }
            else if (bandMinY[g] == bandMaxY[g])
            {
                // flat data - pad so it doesn't collapse to a single line
                bandMinY[g] -= 1f;
                bandMaxY[g] += 1f;
            }
        }
        cachedGraphCount = graphCount;
        cachedBandMinY = bandMinY;
        cachedBandMaxY = bandMaxY;
    }

    /// <summary>
    /// Converts a pixel X coordinate (from a pointer/mouse event over the GraphicsView)
    /// to the corresponding X-axis value (in <see cref="XAxisChannel"/>'s own units - e.g.
    /// seconds when it's Time, but whatever unit the chosen channel uses otherwise), using
    /// the scale from the last Draw() call. Returns null if nothing has been plotted yet.
    /// </summary>
    public float? PixelXToTime(float pixelX)
    {
        if (!hasValidScale || cachedPlotRight <= cachedPlotLeft)
        {
            return null;
        }
        float t = cachedMinX + (pixelX - cachedPlotLeft) / (cachedPlotRight - cachedPlotLeft) * (cachedMaxX - cachedMinX);
        return Math.Clamp(t, cachedMinX, cachedMaxX);
    }

    /// <summary>Pixel X for an axis value using the last Draw()'s scale - the inverse of
    /// <see cref="PixelXToTime"/>. Null before anything has been plotted.</summary>
    public float? TimeToPixelX(float axisValue)
    {
        if (!hasValidScale || cachedMaxX <= cachedMinX)
        {
            return null;
        }
        float clamped = Math.Clamp(axisValue, cachedMinX, cachedMaxX);
        return cachedPlotLeft + (clamped - cachedMinX) / (cachedMaxX - cachedMinX) * (cachedPlotRight - cachedPlotLeft);
    }

    /// <summary>
    /// For each run, converts an X-axis-space value (whatever <see cref="PixelXToTime"/>
    /// returned) to that run's own real timestamp. Per run for the same reason as
    /// <see cref="GetPerRunTimeRange"/>: axis values are in offset-shifted display units
    /// while Track Map/Traction Circle are keyed by unshifted raw time, so one shared raw
    /// time would put every other run's box cursor at a different physical moment whenever
    /// runs are aligned with different offsets. On a Time axis the conversion is pure
    /// arithmetic (subtract the run's TimeOffset - exact, every run gets an entry); a
    /// distance axis goes through the run's own xDistance channel (keyed distance -> time,
    /// the parser-built inverse of Distance), and a run without it has no entry (it gets
    /// no box cursor rather than a misleading one).
    /// </summary>
    public IReadOnlyDictionary<string, float> GetPerRunCursorTimes(float axisValue)
    {
        Dictionary<string, float> result = new();
        foreach (RunData run in DataLogger.runData)
        {
            float? rawTime = XAxisChannel == TimeAxis
                ? axisValue - run.TimeOffset
                : RawTimeAtDistance(run, axisValue - run.DistanceOffset);
            if (rawTime.HasValue)
            {
                result[run.runName] = rawTime.Value;
            }
        }
        return result;
    }

    /// <summary>
    /// The inverse of <see cref="GetPerRunCursorTimes"/> for one run: the X-axis value at the
    /// run's raw timestamp. Time axis: add the run's TimeOffset. Any other axis: the X channel's
    /// value at the nearest logged time (plus DistanceOffset for a distance axis, matching how
    /// the traces are plotted). Null when the run doesn't have the X channel. Used to drive the
    /// cursor from a time-based source such as a synced video.
    /// </summary>
    public float? AxisValueForRawTime(RunData run, float rawTime)
    {
        if (XAxisChannel == TimeAxis)
        {
            return rawTime + run.TimeOffset;
        }
        if (!run.channels.TryGetValue(XAxisChannel, out DataChannel? xChan) || xChan.DataPoints.Count == 0)
        {
            return null;
        }
        IList<float> times = xChan.DataPoints.Keys;
        int lo = 0, hi = times.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (times[mid] < rawTime)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        if (lo > 0 && Math.Abs(times[lo - 1] - rawTime) < Math.Abs(times[lo] - rawTime))
        {
            lo--;
        }
        bool xIsDistance = XAxisChannel.StartsWith("Distance", StringComparison.OrdinalIgnoreCase);
        return xChan.DataPoints.Values[lo] + (xIsDistance ? run.DistanceOffset : 0f);
    }

    /// <summary>
    /// The run's raw timestamp at a raw (offset-free) distance, via the xDistance channel -
    /// keyed distance -> time, so it's sorted by distance and binary-searchable directly
    /// (its sibling Distance is keyed time -> distance, the other conversion direction).
    /// Null when the run has no xDistance data.
    /// </summary>
    private static float? RawTimeAtDistance(RunData run, float rawDistance)
    {
        if (!run.channels.TryGetValue("xDistance", out DataChannel? xDistance) || xDistance.DataPoints.Count == 0)
        {
            return null;
        }
        IList<float> distances = xDistance.DataPoints.Keys;
        int lo = 0, hi = distances.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (distances[mid] < rawDistance)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        if (lo > 0 && Math.Abs(distances[lo - 1] - rawDistance) < Math.Abs(distances[lo] - rawDistance))
        {
            lo--;
        }
        return xDistance.DataPoints.Values[lo];
    }

    /// <summary>
    /// For each run, converts an axis-space [axisMin, axisMax] window (a Strip Chart
    /// drag-to-zoom selection) to that run's own real-timestamp window, by finding the nearest
    /// raw time for each boundary on the run's own XAxisChannel curve. Mirrors the WinForms
    /// app's per-dataset time-range filter, needed because a Time-axis selection is in
    /// TimeOffset-shifted display units while Track Map/Traction Circle are keyed by unshifted
    /// raw time - handing them a single shared window would be wrong whenever runs are aligned
    /// with different offsets.
    /// </summary>
    public IReadOnlyDictionary<string, (float TMin, float TMax)> GetPerRunTimeRange(float axisMin, float axisMax)
    {
        Dictionary<string, (float, float)> result = new();
        foreach (RunData run in DataLogger.runData)
        {
            float? tAtMin;
            float? tAtMax;
            if (XAxisChannel == TimeAxis)
            {
                // Time axis: display -> raw is pure arithmetic per run
                tAtMin = axisMin - run.TimeOffset;
                tAtMax = axisMax - run.TimeOffset;
            }
            else
            {
                tAtMin = RawTimeAtDistance(run, axisMin - run.DistanceOffset);
                tAtMax = RawTimeAtDistance(run, axisMax - run.DistanceOffset);
            }
            if (tAtMin.HasValue && tAtMax.HasValue)
            {
                result[run.runName] = (Math.Min(tAtMin.Value, tAtMax.Value), Math.Max(tAtMin.Value, tAtMax.Value));
            }
        }
        return result;
    }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Colors.Black;
        canvas.FillRectangle(dirtyRect);

        if (DataLogger.runData.Count == 0)
        {
            hasValidScale = false;
            cachedSeries = new();
            cachedDataFingerprint = null;
            DrawCenteredMessage(canvas, dirtyRect, "No data loaded");
            return;
        }

        if (SelectedSeries.Count == 0)
        {
            hasValidScale = false;
            cachedSeries = new();
            cachedDataFingerprint = null;
            DrawCenteredMessage(canvas, dirtyRect, "No channels selected");
            return;
        }

        bool xIsTime = XAxisChannel == TimeAxis;

        int fingerprint = ComputeDataFingerprint();
        if (fingerprint != cachedDataFingerprint)
        {
            RebuildDataCache(xIsTime);
            cachedDataFingerprint = fingerprint;
        }

        if (cachedSeries.Count == 0)
        {
            hasValidScale = false;
            DrawCenteredMessage(canvas, dirtyRect, "Not enough data to plot");
            return;
        }

        List<(RunData Run, string ChannelName, List<(float X, float Y)> Points)> series = cachedSeries;
        float minX = cachedFullMinX;
        float maxX = cachedFullMaxX;

        // a drag-to-zoom selection narrows the visible X window without touching the data
        // itself - points outside it just fall outside the drawn/plot area, same as any zoom
        if (ZoomMinX.HasValue && ZoomMaxX.HasValue && ZoomMaxX.Value > ZoomMinX.Value)
        {
            minX = ZoomMinX.Value;
            maxX = ZoomMaxX.Value;
        }

        int graphCount = cachedGraphCount;
        float[] bandMinY = cachedBandMinY;
        float[] bandMaxY = cachedBandMaxY;

        const float plotLeft = 46, plotTop = 8, rightMargin = 8, bottomMargin = 22;
        float plotRight = dirtyRect.Width - rightMargin;
        float plotBottom = dirtyRect.Height - bottomMargin;

        cachedMinX = minX;
        cachedMaxX = maxX;
        cachedPlotLeft = plotLeft;
        cachedPlotRight = plotRight;
        hasValidScale = true;

        const float bandGap = 8;
        float totalGap = graphCount > 1 ? bandGap * (graphCount - 1) : 0;
        float bandHeight = (plotBottom - plotTop - totalGap) / graphCount;

        float BandTop(int g) => plotTop + g * (bandHeight + bandGap);
        float BandBottom(int g) => BandTop(g) + bandHeight;

        for (int g = 0; g < graphCount; g++)
        {
            DrawBandAxis(canvas, plotLeft, BandTop(g), plotRight, BandBottom(g), bandMinY[g], bandMaxY[g], minX, maxX, xIsTime, isLastBand: g == graphCount - 1);
        }

        float ScaleX(float x) => plotLeft + (x - minX) / (maxX - minX) * (plotRight - plotLeft);
        float ScaleYForBand(int g, float y) => BandBottom(g) - (y - bandMinY[g]) / (bandMaxY[g] - bandMinY[g]) * bandHeight;
        // an inverted channel mirrors its trace vertically within its own band, reflecting the
        // normal pixel Y around the band's vertical center - the band's shared axis labels
        // (drawn above from the un-mirrored bandMinY/bandMaxY) don't change
        float ScaleYForChannel(int g, float y, bool inverted) =>
            inverted ? BandTop(g) + BandBottom(g) - ScaleYForBand(g, y) : ScaleYForBand(g, y);

        bool drawPoints = DisplayMode is ChartDisplayMode.Point or ChartDisplayMode.LinePoint;
        bool drawLine = DisplayMode is ChartDisplayMode.Line or ChartDisplayMode.LinePoint;
        // traces that actually put something on screen in the current X window - the legend and
        // cursor readout only list these (a trace zoomed out of view gets no text)
        HashSet<(RunData Run, string ChannelName)> visibleSeries = new();

        // lines first so points sit on top of them in LinePoint mode
        if (drawLine)
        {
            int pathKey = ComputePathKey(fingerprint, dirtyRect, minX, maxX);
            if (pathKey != cachedPathKey)
            {
                cachedPaths = new();
                foreach ((RunData run, string channelName, List<(float X, float Y)> points) in series)
                {
                    if (points.Count < 2)
                    {
                        continue;
                    }
                    int g = GraphIndexFor(channelName);
                    bool inverted = IsInverted(channelName);
                    PathF path = new();
                    // no figure is opened until there's a visible segment to draw: every
                    // MoveTo must be followed by at least one LineTo before the next MoveTo,
                    // or Win2D's path builder throws ("A call to BeginFigure occurred, when
                    // the figure was already begun") - which happened when a trace's first
                    // point sat outside the zoom window
                    bool haveLast = false;
                    bool pendingMove = true;
                    float lastPx = 0, lastPy = 0;
                    foreach ((float x, float y) in points)
                    {
                        float px = ScaleX(x);
                        float py = ScaleYForChannel(g, y, inverted);
                        if (!haveLast)
                        {
                            haveLast = true;
                        }
                        else if ((px < plotLeft && lastPx < plotLeft) || (px > plotRight && lastPx > plotRight))
                        {
                            // both endpoints off the same side of the plot (zoomed): the whole
                            // segment is invisible - drop it and restart the path on re-entry
                            pendingMove = true;
                        }
                        else if (!pendingMove && Math.Abs(px - lastPx) < 0.5f && Math.Abs(py - lastPy) < 0.5f)
                        {
                            continue; // sub-pixel move - drop it, keep the previous point as anchor
                        }
                        else
                        {
                            if (pendingMove)
                            {
                                // start (or restart) the figure from the previous point so the
                                // first/crossing segment enters at the correct angle
                                path.MoveTo(lastPx, lastPy);
                                pendingMove = false;
                            }
                            path.LineTo(px, py);
                        }
                        lastPx = px;
                        lastPy = py;
                    }
                    if (path.Count > 0)
                    {
                        cachedPaths.Add((run, channelName, path));
                    }
                }
                cachedPathKey = pathKey;
            }

            // color and pen width are looked up at stroke time, so changing them doesn't
            // invalidate the cached geometry
            foreach ((RunData run, string channelName, PathF path) in cachedPaths)
            {
                canvas.StrokeColor = ColorFor(run, channelName);
                canvas.StrokeSize = PenWidthFor(channelName);
                canvas.DrawPath(path);
                visibleSeries.Add((run, channelName));
            }
        }

        if (drawPoints)
        {
            // visible pixel positions are cached like the line-mode paths - cursor-only
            // repaints just replay them instead of rescaling every data point. The
            // visibility margin is the stepper's max pen width, so the cache stays valid
            // when the pen width changes (radius is still looked up at draw time).
            const float maxPenWidth = 5f;
            int pointKey = ComputePathKey(fingerprint, dirtyRect, minX, maxX);
            if (pointKey != cachedPointKey)
            {
                cachedPointSeries = new();
                foreach ((RunData run, string channelName, List<(float X, float Y)> points) in series)
                {
                    if (points.Count == 0)
                    {
                        continue;
                    }
                    int g = GraphIndexFor(channelName);
                    bool inverted = IsInverted(channelName);
                    List<(float X, float Y)> pixels = new();
                    float lastPx = float.MinValue, lastPy = float.MinValue;
                    foreach ((float x, float y) in points)
                    {
                        float px = ScaleX(x);
                        if (px < plotLeft - maxPenWidth || px > plotRight + maxPenWidth)
                        {
                            continue; // outside the visible X window (when zoomed)
                        }
                        float py = ScaleYForChannel(g, y, inverted);
                        if (Math.Abs(px - lastPx) < 0.5f && Math.Abs(py - lastPy) < 0.5f)
                        {
                            continue; // sub-pixel duplicate of the previous drawn point
                        }
                        pixels.Add((px, py));
                        lastPx = px;
                        lastPy = py;
                    }
                    if (pixels.Count > 0)
                    {
                        cachedPointSeries.Add((run, channelName, pixels));
                    }
                }
                cachedPointKey = pointKey;
            }

            foreach ((RunData run, string channelName, List<(float X, float Y)> pixels) in cachedPointSeries)
            {
                float penWidth = PenWidthFor(channelName);
                canvas.FillColor = ColorFor(run, channelName);
                foreach ((float px, float py) in pixels)
                {
                    canvas.FillCircle(px, py, penWidth);
                }
                visibleSeries.Add((run, channelName));
            }
        }

        List<string>[] bandChannelNames = new List<string>[graphCount];
        for (int g = 0; g < graphCount; g++)
        {
            bandChannelNames[g] = new List<string>();
        }
        foreach ((RunData run, string channelName, _) in series)
        {
            if (!visibleSeries.Contains((run, channelName)))
            {
                continue;
            }
            string displayName = IsInverted(channelName) ? channelName + " (inv)" : channelName;
            List<string> names = bandChannelNames[GraphIndexFor(channelName)];
            if (!names.Contains(displayName))
            {
                names.Add(displayName);
            }
        }
        for (int g = 0; g < graphCount; g++)
        {
            DrawLegend(canvas, plotLeft, BandTop(g), bandChannelNames[g]);
        }

        // track-map start/finish/sector crossings as vertical reference lines (behind the cursor)
        if (ShowTrackMapLines && DataLogger.AlignmentTrackMap is TrackMap trackMap &&
            (xIsTime || XAxisChannel.StartsWith("Distance", StringComparison.OrdinalIgnoreCase)))
        {
            int trackLineKey = HashCode.Combine(fingerprint, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(trackMap));
            if (trackLineKey != cachedTrackLineKey)
            {
                RebuildTrackLines(trackMap, xIsTime);
                cachedTrackLineKey = trackLineKey;
            }
            float lineWidth = TrackMapLineWidth > 0 ? TrackMapLineWidth : 1f;
            foreach ((float axisX, LineType type, string? label) in cachedTrackLines)
            {
                float px = ScaleX(axisX);
                if (px < plotLeft || px > plotRight)
                {
                    continue;
                }
                Color color = TrackMapColorFor(type);
                canvas.StrokeColor = color;
                canvas.StrokeSize = lineWidth;
                canvas.DrawLine(px, plotTop, px, plotBottom);
                if (label != null)
                {
                    canvas.FontColor = color;
                    canvas.FontSize = 10;
                    canvas.DrawString(label, px + 2, plotTop + 2, 40, 12, HorizontalAlignment.Left, VerticalAlignment.Top);
                }
            }
        }

        if (CursorTime.HasValue)
        {
            float cursorX = ScaleX(Math.Clamp(CursorTime.Value, minX, maxX));
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 1;
            canvas.DrawLine(cursorX, plotTop, cursorX, plotBottom);

            const float labelWidth = 220;
            bool labelsOnRight = cursorX < (plotLeft + plotRight) / 2;
            float labelX = labelsOnRight ? cursorX + 4 : cursorX - labelWidth;

            // pointer in the top half? move the readout to the bottom of the plot (and vice
            // versa), so the text never sits on top of the data the user is pointing at
            bool labelsAtBottom = CursorPixelY.HasValue && CursorPixelY.Value < (plotTop + plotBottom) / 2;
            // visible traces whose data spans the cursor - one that ends before (or starts after)
            // the cursor has no value there, so it isn't listed rather than showing its end value
            float cursorAt = CursorTime.Value;
            var readoutSeries = series
                .Where(s => s.Points.Count > 0 && visibleSeries.Contains((s.Run, s.ChannelName)) &&
                            cursorAt >= s.Points[0].X && cursorAt <= s.Points[^1].X)
                .ToList();
            float readoutHeight = 16 + readoutSeries.Count * 14;
            float labelY = labelsAtBottom
                ? Math.Max(plotTop + 2, plotBottom - readoutHeight - 2)
                : plotTop + 2;

            // X-axis value readout at the top of the cursor line, so it's clear exactly
            // which moment (or distance, etc.) the tracked values below belong to
            string axisSuffix = xIsTime ? " s" : "";
            canvas.FontColor = Colors.White;
            canvas.FontSize = 12;
            canvas.DrawString($"{XAxisChannel}: {CursorTime.Value:0.##}{axisSuffix}", labelX, labelY, labelWidth, 16, HorizontalAlignment.Left, VerticalAlignment.Top);
            labelY += 16;

            foreach ((RunData run, string channelName, List<(float X, float Y)> points) in readoutSeries)
            {
                float nearestY = FindNearestY(points, CursorTime.Value);
                string displayName = IsInverted(channelName) ? channelName + " (inv)" : channelName;
                canvas.FontColor = ColorFor(run, channelName);
                canvas.FontSize = 11;
                // run name included: several runs usually track the same channels, and color
                // alone doesn't say which line of the readout belongs to which run
                canvas.DrawString($"{run.runName} {displayName}={nearestY:0.##}", labelX, labelY, labelWidth, 14, HorizontalAlignment.Left, VerticalAlignment.Top);
                labelY += 14;
            }
        }

        // in-progress drag-to-zoom selection - a translucent band the user is still dragging
        // out, applied as the actual zoom window on release
        if (DragStartPixelX.HasValue && DragCurrentPixelX.HasValue)
        {
            float dragLeft = Math.Min(DragStartPixelX.Value, DragCurrentPixelX.Value);
            float dragRight = Math.Max(DragStartPixelX.Value, DragCurrentPixelX.Value);
            canvas.FillColor = Colors.White.WithAlpha(0.15f);
            canvas.FillRectangle(dragLeft, plotTop, dragRight - dragLeft, plotBottom - plotTop);
            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 1;
            canvas.DrawRectangle(dragLeft, plotTop, dragRight - dragLeft, plotBottom - plotTop);
        }
    }

    /// <summary>
    /// Rebuilds <see cref="cachedTrackLines"/>: every run's crossing of every map line, converted
    /// to the current X axis (aligned time, or aligned distance interpolated on the axis channel).
    /// One instance per distinct line - the one at the smallest axis position - carries the label.
    /// </summary>
    private void RebuildTrackLines(TrackMap map, bool xIsTime)
    {
        // per distinct line: all its crossing X positions across runs, so the leftmost gets labeled
        Dictionary<TrackLine, List<float>> perLine = new();
        foreach (RunData run in DataLogger.runData)
        {
            if (HiddenRuns?.Contains(run.runName) ?? false)
            {
                continue;
            }
            foreach (LineCrossing crossing in TrackMapGeometry.FindCrossings(run, map))
            {
                float? axisX;
                if (xIsTime)
                {
                    axisX = crossing.Time + run.TimeOffset;
                }
                else
                {
                    float? rawDistance = run.channels.TryGetValue(XAxisChannel, out DataChannel? axisChan) && axisChan.DataPoints.Count > 0
                        ? InterpolateAt(axisChan.DataPoints, crossing.Time)
                        : null;
                    axisX = rawDistance.HasValue ? rawDistance.Value + run.DistanceOffset : null;
                }
                if (!axisX.HasValue)
                {
                    continue;
                }
                if (!perLine.TryGetValue(crossing.Line, out List<float>? xs))
                {
                    xs = new List<float>();
                    perLine[crossing.Line] = xs;
                }
                xs.Add(axisX.Value);
            }
        }

        List<(float AxisX, LineType Type, string? Label)> result = new();
        foreach ((TrackLine line, List<float> xs) in perLine)
        {
            string label = line.Type == LineType.Sector ? $"S{line.Order}" : line.Type.ToString();
            float minAxisX = xs.Min();
            foreach (float x in xs)
            {
                // label only the leftmost instance of this line (== the one at minAxisX)
                result.Add((x, line.Type, x == minAxisX ? label : null));
            }
        }
        cachedTrackLines = result;
    }

    /// <summary>Linear interpolation of a time-keyed channel at <paramref name="time"/>, clamped
    /// to the channel's endpoints.</summary>
    private static float InterpolateAt(SortedList<float, float> points, float time)
    {
        IList<float> keys = points.Keys;
        IList<float> values = points.Values;
        if (time <= keys[0])
        {
            return values[0];
        }
        if (time >= keys[^1])
        {
            return values[^1];
        }
        int lo = 0, hi = keys.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (keys[mid] < time)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        if (keys[lo] == time || lo == 0)
        {
            return values[lo];
        }
        float t0 = keys[lo - 1], t1 = keys[lo];
        return values[lo - 1] + (time - t0) / (t1 - t0) * (values[lo] - values[lo - 1]);
    }

    private static float FindNearestY(List<(float X, float Y)> points, float target)
    {
        int lo = 0, hi = points.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (points[mid].X < target)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        if (lo > 0 && Math.Abs(points[lo - 1].X - target) < Math.Abs(points[lo].X - target))
        {
            return points[lo - 1].Y;
        }
        return points[lo].Y;
    }

    /// <summary>Draws one stacked subgraph band's border and Y min/max labels; only the
    /// bottom-most band also gets the shared X-axis min/max labels below it.</summary>
    private static void DrawBandAxis(ICanvas canvas, float left, float top, float right, float bottom, float minY, float maxY, float minX, float maxX, bool xIsTime, bool isLastBand)
    {
        canvas.StrokeColor = Colors.Gray;
        canvas.StrokeSize = 1;
        canvas.DrawLine(left, bottom, right, bottom);
        canvas.DrawLine(left, top, left, bottom);

        canvas.FontColor = Colors.LightGray;
        canvas.FontSize = 10;
        canvas.DrawString(maxY.ToString("0.##"), 2, top, left - 6, 14, HorizontalAlignment.Right, VerticalAlignment.Top);
        canvas.DrawString(minY.ToString("0.##"), 2, bottom - 14, left - 6, 14, HorizontalAlignment.Right, VerticalAlignment.Bottom);

        if (isLastBand)
        {
            string suffix = xIsTime ? " s" : "";
            canvas.DrawString(minX.ToString("0.0"), left, bottom + 2, 60, 16, HorizontalAlignment.Left, VerticalAlignment.Top);
            canvas.DrawString(maxX.ToString("0.0") + suffix, right - 60, bottom + 2, 60, 16, HorizontalAlignment.Right, VerticalAlignment.Top);
        }
    }

    private static void DrawLegend(ICanvas canvas, float left, float top, IReadOnlyList<string> channelNames)
    {
        // plain white: a channel name can have different per-run color overrides, so there's
        // no single color left to show here once color is scoped to a specific (run, channel) pair
        canvas.FontColor = Colors.White;
        canvas.FontSize = 11;
        float y = top + 2;
        foreach (string name in channelNames)
        {
            canvas.DrawString(name, left + 4, y, 120, 14, HorizontalAlignment.Left, VerticalAlignment.Top);
            y += 14;
        }
    }

    private static void DrawCenteredMessage(ICanvas canvas, RectF dirtyRect, string message)
    {
        canvas.FontColor = Colors.Gray;
        canvas.FontSize = 14;
        canvas.DrawString(message, dirtyRect, HorizontalAlignment.Center, VerticalAlignment.Center);
    }
}

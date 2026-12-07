using System.Xml.Linq;
using YamuraView.Core;

namespace YamuraView;

public partial class MainPage : ContentPage
{
    private static readonly HashSet<string> NonSelectableChannels = new() { "Time", "Latitude", "Longitude" };
    private const char KeySeparator = '\u001F'; // ASCII unit separator - won't collide with real names

    private readonly DataLogger dataLogger = new();
    private readonly LogFileParser parser = new();
    private readonly AppSettings settings;

    private readonly StripChartDrawable stripChartDrawable;
    private readonly XYChartDrawable trackMapDrawable;
    // satellite tiles under the track map (null = imagery off); see ApplyMapImagery
    private MapTileCache? trackMapTiles;
    private int mapTileRepaintQueued;
    private readonly XYChartDrawable tractionCircleDrawable;
    // time-in-range bar chart, shown in the Traction Circle's pane when barChartShown (Channels > Bar Chart)
    private readonly BarChartDrawable barChartDrawable;
    private bool barChartShown;
    private string barChartChannel = "";
    private int barChartBarCount = 10;
    private float? barChartRangeMin;
    private float? barChartRangeMax;
    private BarChartUnits barChartUnits = BarChartUnits.Seconds;

    // per-graph selection state: strip chart is selected per (run, channel); the XY charts
    // have a user-selectable channel pair (X/Y axis, defaulted below), plus which runs to
    // include - all "by graph, by run" like the WinForms app's per-chart channel tree.
    private readonly HashSet<(string RunName, string ChannelName)> stripChartSelection = new();
    private readonly HashSet<string> trackMapSelectedRuns = new();
    private readonly HashSet<string> tractionCircleSelectedRuns = new();

    // which stacked Strip Chart subgraph band (0-based) each channel name plots in - matches
    // the WinForms app's "Assign to Graph" feature; a channel not present here plots in band 0
    private readonly Dictionary<string, int> stripChartChannelGraphIndex = new();

    // trace color for one specific (run, channel) pair, overriding the normal per-run auto
    // color; a pair not present here keeps the default per-run auto color
    private readonly Dictionary<(string RunName, string ChannelName), Color> stripChartChannelColorOverride = new();

    // channel names whose trace is flipped vertically on the Y axis, across every run at once -
    // matches the WinForms app's "Invert" tree context menu item
    private readonly HashSet<string> stripChartInvertedChannels = new();

    // trace pen width per channel name, across every run at once; a channel not present here
    // draws at StripChartDrawable.DefaultPenWidth
    private readonly Dictionary<string, float> stripChartChannelPenWidth = new();

    // channel names whose group starts expanded in the Strip Chart channel picker - groups
    // default to collapsed; remembered from the last time the picker was applied (and across
    // restarts via config)
    private readonly HashSet<string> stripChartExpandedChannels = new();

    // per-run trace overrides for the XY charts (color/invert/pen width, set from their run
    // pickers) - keyed by run name, independent per chart
    private readonly Dictionary<string, Color> trackMapRunColor = new();
    private readonly HashSet<string> trackMapInvertedRuns = new();
    private readonly Dictionary<string, float> trackMapRunPenWidth = new();
    private readonly Dictionary<string, Color> tractionCircleRunColor = new();
    private readonly HashSet<string> tractionCircleInvertedRuns = new();
    private readonly Dictionary<string, float> tractionCircleRunPenWidth = new();

    // default channel names applied to a run's first appearance on the Strip Chart; starts
    // out as gX/gY/gZ but is overwritten by whatever the config file remembers from last time
    private HashSet<string> stripChartDefaultChannelNames = new() { "gX", "gY", "gZ" };

    private string stripChartXAxis = StripChartDrawable.TimeAxis;
    private string trackMapXAxis = "Longitude";
    private string trackMapYAxis = "Latitude";
    private string tractionCircleXAxis = "gX";
    private string tractionCircleYAxis = "gY";

    // line vs. point trace display - set independently per chart
    private ChartDisplayMode stripChartDisplayMode = ChartDisplayMode.Line;
    private ChartDisplayMode trackMapDisplayMode = ChartDisplayMode.Line;
    private ChartDisplayMode tractionCircleDisplayMode = ChartDisplayMode.Line;

    /// <summary>Points before/after the cursor the Traction Circle's Cursor Trail mode
    /// draws a line through - user-set on the Settings page, persisted in the config.</summary>
    private int tractionCircleCursorTrailPoints = 25;

    /// <summary>Track Map background grid spacing as a physical distance (see
    /// <see cref="trackMapGridUnit"/>); GPS degree axes convert internally. 0 disables the
    /// grid. User-set on the Settings page, persisted in the config.</summary>
    private float trackMapGridSpacing = 100f;

    /// <summary>Unit the grid spacing is expressed in (feet or meters).</summary>
    private GridSpacingUnit trackMapGridUnit = GridSpacingUnit.Feet;

    /// <summary>Fill color for track-map location marks (cones/apexes), placed during a track walk
    /// and drawn as squares; user-selectable in Settings.</summary>
    private Color trackMapMarkColor = Colors.Orange;

    /// <summary>Size in pixels of track-map marks, on the analysis overlay and in the track-walk
    /// editor; user-selectable in Settings.</summary>
    private float trackMapMarkSize = TrackMarkRenderer.DefaultMarkSize;

    /// <summary>Show the active track map's start/finish/sector crossings as vertical lines on
    /// the Strip Chart, with their color and thickness. User-set on the Settings page, persisted
    /// in the config.</summary>
    private bool stripChartShowTrackMapLines;
    private Color stripChartTrackMapStartColor = Colors.LimeGreen;
    private Color stripChartTrackMapSectorColor = Colors.Gold;
    private Color stripChartTrackMapFinishColor = Colors.Red;
    private float stripChartTrackMapLineWidth = 1f;

    // display-only smoothing per channel name (vibration noise etc.), shared by all three
    // charts by reference - mutated in place on settings save so the drawables' fingerprints
    // pick up the change; raw data is never modified
    private readonly Dictionary<string, ChannelFilterSettings> channelFilters = new();
    // channel names/scaling profiles (Channels > Channel Setup) - the active one is handed to the
    // parser and applied to logs as they are opened; kept in the config file
    private ChannelProfiles channelProfiles = new();
    // the active profile's per-channel Strip Chart colors (all runs; a per-run override still wins) -
    // rebuilt by ApplyProfileDisplaySettings, not saved separately (the profile holds them)
    private readonly Dictionary<string, Color> profileChannelColors = new();
    // runs hidden from every chart (Files > Show / Hide Runs); their channel selections are kept so
    // showing a run again restores it. For this session only - not saved
    private readonly HashSet<string> hiddenRuns = new();

    // runs that have already been given their one-time default selections - loading more
    // files must never change checkboxes for runs that are already in this set
    private readonly HashSet<string> selectionInitializedRuns = new();

    // full paths already seen in the autoload folder - seeded with whatever's already there
    // when autoload (re)starts, so only files that show up afterward get auto-loaded, matching
    // the WinForms app's FolderToWatchFiles behavior
    private static readonly string[] AutoloadExtensions = { ".txt", ".ylg", ".yl5" };
    private readonly HashSet<string> autoloadKnownFiles = new(StringComparer.OrdinalIgnoreCase);
    private IDispatcherTimer? autoloadTimer;

    // Replay (VCR-style playback): a timer advances the Strip Chart's cursor through the run,
    // which drives the box cursors on the Track Map/Traction Circle exactly like manual
    // scrubbing. Speed is range-relative (not real-time), so it behaves the same whatever the
    // Strip Chart X axis is - at 1x the cursor crosses the whole visible range in
    // BaseTraverseSeconds; the speed multiplier scales that.
    private IDispatcherTimer? replayTimer;
    private bool replayPlaying;
    private float replaySpeed = 1f;
    private bool replayLoop;
    private DateTime replayLastTick;
    private const double ReplayFrameMs = 30; // ~33 fps
    private const float BaseTraverseSeconds = 20f; // full range crossed in this many seconds at 1x

    public MainPage()
    {
        InitializeComponent();
        AppLogger.Init();
        AppLogger.Log("Application started");
        parser.Log = message => AppLogger.Log(message);

        settings = AppSettings.Load();
        LoadConfigIfPresent();

        stripChartDrawable = new StripChartDrawable
        {
            DataLogger = dataLogger,
            SelectedSeries = stripChartSelection,
            HiddenRuns = hiddenRuns,
            XAxisChannel = stripChartXAxis,
            ChannelGraphIndex = stripChartChannelGraphIndex,
            ChannelColorOverride = stripChartChannelColorOverride,
            ChannelColor = profileChannelColors,
            InvertedChannels = stripChartInvertedChannels,
            ChannelPenWidth = stripChartChannelPenWidth,
            DisplayMode = stripChartDisplayMode,
            ChannelFilters = channelFilters,
            ShowTrackMapLines = stripChartShowTrackMapLines,
            TrackMapStartColor = stripChartTrackMapStartColor,
            TrackMapSectorColor = stripChartTrackMapSectorColor,
            TrackMapFinishColor = stripChartTrackMapFinishColor,
            TrackMapLineWidth = stripChartTrackMapLineWidth
        };
        trackMapDrawable = new XYChartDrawable
        {
            DataLogger = dataLogger,
            XChannel = trackMapXAxis,
            YChannel = trackMapYAxis,
            EqualScale = true,
            GridSpacing = trackMapGridSpacing,
            GridSpacingUnit = trackMapGridUnit,
            SelectedRuns = trackMapSelectedRuns,
            HiddenRuns = hiddenRuns,
            DisplayMode = trackMapDisplayMode,
            RunColorOverride = trackMapRunColor,
            InvertedRuns = trackMapInvertedRuns,
            RunPenWidth = trackMapRunPenWidth,
            ChannelFilters = channelFilters,
            MarkColor = trackMapMarkColor,
            MarkSize = trackMapMarkSize
        };
        tractionCircleDrawable = new XYChartDrawable
        {
            DataLogger = dataLogger,
            XChannel = tractionCircleXAxis,
            YChannel = tractionCircleYAxis,
            EqualScale = true,
            ShowGReference = true,
            SelectedRuns = tractionCircleSelectedRuns,
            HiddenRuns = hiddenRuns,
            DisplayMode = tractionCircleDisplayMode,
            CursorTrailPointCount = tractionCircleCursorTrailPoints,
            RunColorOverride = tractionCircleRunColor,
            InvertedRuns = tractionCircleInvertedRuns,
            RunPenWidth = tractionCircleRunPenWidth,
            ChannelFilters = channelFilters
        };

        barChartDrawable = new BarChartDrawable
        {
            DataLogger = dataLogger,
            Channel = barChartChannel,
            BarCount = barChartBarCount,
            RangeMin = barChartRangeMin,
            RangeMax = barChartRangeMax,
            Units = barChartUnits,
            HiddenRuns = hiddenRuns,
            ChannelFilters = channelFilters
        };

        StripChartView.Drawable = stripChartDrawable;
        TrackMapView.Drawable = trackMapDrawable;
        TractionCircleView.Drawable = tractionCircleDrawable;
        BarChartView.Drawable = barChartDrawable;
        UpdateLowerPane();
        ApplyMapImagery();

        // Strip Chart drives the cursor (vertical line); Track Map and Traction Circle just
        // track it (box cursor at the nearest point in time) - same relationship as the
        // WinForms app's VERTICAL/BOX cursor modes. Touch and mouse work differently:
        // one finger (or pen) always scrubs the cursor and a two-finger pinch zooms the
        // X window, while a mouse keeps hover-scrub plus the press-drag zoom band
        // (a mouse can't pinch).
        PointerGestureRecognizer stripChartPointer = new();
        stripChartPointer.PointerPressed += (_, e) => OnStripChartPointerPressed(e);
        stripChartPointer.PointerMoved += (_, e) => OnStripChartPointerMoved(e);
        stripChartPointer.PointerReleased += (_, e) => OnStripChartPointerReleased(e);
        stripChartPointer.PointerExited += (_, _) => OnStripChartPointerExited();
        StripChartView.GestureRecognizers.Add(stripChartPointer);

#if !MACCATALYST
        // touch pinch (iPad, Android, Windows touch). Not on the Mac: trackpad pinch was
        // unreliable there, and two-finger swipes zoom and pan instead (see below).
        PinchGestureRecognizer stripChartPinch = new();
        stripChartPinch.PinchUpdated += OnStripChartPinchUpdated;
        StripChartView.GestureRecognizers.Add(stripChartPinch);
#endif

        PanGestureRecognizer stripChartPan = new();
        stripChartPan.PanUpdated += OnStripChartPanUpdated;
        StripChartView.GestureRecognizers.Add(stripChartPan);

        // tap is the only touch input that reports an absolute position on Android (touch
        // raises no pointer events there - pointer gestures are mouse/stylus-only), so it
        // places the cursor outright on every platform
        TapGestureRecognizer stripChartTap = new();
        stripChartTap.Tapped += (_, e) => OnStripChartTapped(e.GetPosition(StripChartView));
        StripChartView.GestureRecognizers.Add(stripChartTap);

#if WINDOWS
        // MAUI has no cross-platform mouse-wheel event, so hook the native WinUI one on the
        // Strip Chart's platform view - wheel up zooms in around the pointer, down zooms out
        // (touch/trackpad platforms already have pinch). Re-subscribed defensively on every
        // handler change since the platform view can be replaced.
        StripChartView.HandlerChanged += (_, _) =>
        {
            if (StripChartView.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement element)
            {
                element.PointerWheelChanged -= OnStripChartPointerWheel;
                element.PointerWheelChanged += OnStripChartPointerWheel;
            }
        };
#elif MACCATALYST
        // Mac: scroll (mouse wheel, Magic Mouse or two-finger trackpad swipe) - mostly
        // vertical zooms like the Windows wheel (an iMac's Magic Mouse can't pinch at all),
        // mostly horizontal pans the zoomed window. A scroll-only pan recognizer (no touch
        // types) so clicks and drags still reach the MAUI gestures, and allowed to run
        // alongside them rather than competing.
        StripChartView.HandlerChanged += (_, _) =>
        {
            if (StripChartView.Handler?.PlatformView is UIKit.UIView view)
            {
                if (stripChartScrollZoom != null)
                {
                    stripChartScrollZoom.View?.RemoveGestureRecognizer(stripChartScrollZoom);
                }
                stripChartScrollZoom = new UIKit.UIPanGestureRecognizer(OnStripChartScrollZoom)
                {
                    AllowedScrollTypesMask = UIKit.UIScrollTypeMask.All,
                    AllowedTouchTypes = Array.Empty<Foundation.NSNumber>(),
                    Delegate = new SimultaneousGestureDelegate()
                };
                view.AddGestureRecognizer(stripChartScrollZoom);
            }
        };
#endif

        ReplaySpeedPicker.SelectedIndex = 2; // 1x (also sets replaySpeed via its handler)

        StartAutoload();
    }

#if WINDOWS
    private void OnStripChartPointerWheel(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        Microsoft.UI.Input.PointerPoint point = e.GetCurrentPoint((Microsoft.UI.Xaml.UIElement)sender);
        // 120 per physical notch; scale so one notch is one WheelZoomFactor step and finer
        // trackpad deltas zoom proportionally less
        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }
        float factor = MathF.Pow(WheelZoomFactor, delta / 120f);
        ZoomStripChartAroundPixel((float)point.Position.X, factor);
        e.Handled = true;
    }
#endif

#if MACCATALYST
    private UIKit.UIPanGestureRecognizer? stripChartScrollZoom;

    // points of scroll per WheelZoomFactor step - about one mouse-wheel notch
    private const float ScrollPointsPerZoomStep = 40f;

    // what the current scroll gesture does, decided by its first clear movement and kept
    // until it ends, so a swipe that drifts a little off-axis doesn't flip between the two
    private enum ScrollMode { Undecided, Zoom, Pan }
    private ScrollMode stripChartScrollMode;
    private float stripChartScrollPendingX;
    private float stripChartScrollPendingY;

    // movement (points) before a gesture commits to zoom or pan
    private const float ScrollDecidePoints = 4f;

    private void OnStripChartScrollZoom(UIKit.UIPanGestureRecognizer recognizer)
    {
        UIKit.UIView? view = recognizer.View;
        if (view == null)
        {
            return;
        }
        if (recognizer.State == UIKit.UIGestureRecognizerState.Began)
        {
            stripChartScrollMode = ScrollMode.Undecided;
            stripChartScrollPendingX = 0;
            stripChartScrollPendingY = 0;
        }
        else if (recognizer.State != UIKit.UIGestureRecognizerState.Changed)
        {
            stripChartScrollMode = ScrollMode.Undecided; // ended / cancelled
            return;
        }

        // incremental: take this event's movement, then zero it for the next one
        CoreGraphics.CGPoint translation = recognizer.TranslationInView(view);
        recognizer.SetTranslation(CoreGraphics.CGPoint.Empty, view);
        float dx = (float)translation.X;
        float dy = (float)translation.Y;

        if (stripChartScrollMode == ScrollMode.Undecided)
        {
            stripChartScrollPendingX += dx;
            stripChartScrollPendingY += dy;
            if (MathF.Max(MathF.Abs(stripChartScrollPendingX), MathF.Abs(stripChartScrollPendingY)) < ScrollDecidePoints)
            {
                return;
            }
            stripChartScrollMode = MathF.Abs(stripChartScrollPendingY) >= MathF.Abs(stripChartScrollPendingX)
                ? ScrollMode.Zoom
                : ScrollMode.Pan;
            // apply the movement that decided it, so the gesture doesn't feel sticky
            dx = stripChartScrollPendingX;
            dy = stripChartScrollPendingY;
        }

        if (stripChartScrollMode == ScrollMode.Zoom && dy != 0)
        {
            // scrolling up (content moving up, as with the Windows wheel turned away) zooms in
            float factor = MathF.Pow(WheelZoomFactor, -dy / ScrollPointsPerZoomStep);
            ZoomStripChartAroundPixel((float)recognizer.LocationInView(view).X, factor);
        }
        else if (stripChartScrollMode == ScrollMode.Pan && dx != 0)
        {
            PanStripChartByPixels(dx);
        }
    }

    /// <summary>Lets the scroll recognizer run at the same time as MAUI's pinch/pan/tap
    /// recognizers on the Strip Chart instead of competing with them.</summary>
    private sealed class SimultaneousGestureDelegate : UIKit.UIGestureRecognizerDelegate
    {
        public override bool ShouldRecognizeSimultaneously(UIKit.UIGestureRecognizer gestureRecognizer, UIKit.UIGestureRecognizer otherGestureRecognizer)
            => true;
    }
#endif

    /// <summary>
    /// Slides the zoomed Strip Chart window sideways by a pixel distance, the content
    /// following the fingers (a positive <paramref name="dx"/> moves the view earlier), like
    /// dragging the scrollbar. Does nothing when not zoomed in.
    /// </summary>
    private void PanStripChartByPixels(float dx)
    {
        float? dataMin = stripChartDrawable.DataMinX;
        float? dataMax = stripChartDrawable.DataMaxX;
        float? zoomMin = stripChartDrawable.ZoomMinX;
        float? zoomMax = stripChartDrawable.ZoomMaxX;
        if (!dataMin.HasValue || !dataMax.HasValue || !zoomMin.HasValue || !zoomMax.HasValue)
        {
            return;
        }
        float width = zoomMax.Value - zoomMin.Value;
        if (width <= 0 || width >= dataMax.Value - dataMin.Value - 0.0001f)
        {
            return;
        }
        // axis units per pixel: the window width over the plot area's pixel width (the
        // out-of-range values clamp to the plot's left/right edges as last drawn)
        float? left = stripChartDrawable.TimeToPixelX(float.MinValue);
        float? right = stripChartDrawable.TimeToPixelX(float.MaxValue);
        if (!left.HasValue || !right.HasValue || right.Value <= left.Value)
        {
            return;
        }
        float axisPerPixel = width / (right.Value - left.Value);

        float newMin = Math.Clamp(zoomMin.Value - dx * axisPerPixel, dataMin.Value, dataMax.Value - width);
        if (newMin == zoomMin.Value)
        {
            return;
        }
        stripChartDrawable.ZoomMinX = newMin;
        stripChartDrawable.ZoomMaxX = newMin + width;
        ApplyTimeRangeFilter(newMin, newMin + width);
        suppressScrollBarEvent = true;
        StripChartScrollBar.Value = Math.Clamp(newMin, StripChartScrollBar.Minimum, StripChartScrollBar.Maximum);
        suppressScrollBarEvent = false;
        RefreshCharts();
    }

    private const float WheelZoomFactor = 1.25f;

    /// <summary>
    /// Rescales the Strip Chart's X window by a factor (&gt;1 zooms in) around the axis value
    /// at the given pixel X, so the data under the mouse stays put - same anchoring as pinch.
    /// Zooming out past the full data range clears the window entirely (same as Zoom All).
    /// </summary>
    private void ZoomStripChartAroundPixel(float pixelX, float factor)
    {
        float? dataMin = stripChartDrawable.DataMinX;
        float? dataMax = stripChartDrawable.DataMaxX;
        if (!dataMin.HasValue || !dataMax.HasValue)
        {
            return; // nothing plotted yet
        }
        float fullWidth = dataMax.Value - dataMin.Value;
        float visibleMin = stripChartDrawable.ZoomMinX ?? dataMin.Value;
        float visibleMax = stripChartDrawable.ZoomMaxX ?? dataMax.Value;
        float width = Math.Max(visibleMax - visibleMin, 1e-6f);
        float anchorAxis = stripChartDrawable.PixelXToTime(pixelX) ?? (visibleMin + width / 2);
        float anchorFraction = (anchorAxis - visibleMin) / width;

        float newWidth = width / factor;
        if (newWidth >= fullWidth)
        {
            ResetZoomToFull();
            return;
        }
        newWidth = Math.Max(newWidth, fullWidth / 1000f); // same zoom-in depth cap as pinch

        float newMin = anchorAxis - anchorFraction * newWidth;
        newMin = Math.Clamp(newMin, dataMin.Value, dataMax.Value - newWidth);
        CancelDragZoom();
        ApplyZoom(newMin, newMin + newWidth);
    }

    /// <summary>
    /// (Re)starts watching the configured autoload folder, matching the WinForms app's
    /// checkAutoAddTimer: every 30 seconds, load the first not-yet-seen .txt/.ylg/.yl5 file
    /// found there. Files already present when this starts are marked as seen (not loaded),
    /// so only files that show up afterward get picked up. Called once at startup and again
    /// whenever the Settings page changes the autoload folder.
    /// </summary>
    private void StartAutoload()
    {
        autoloadTimer?.Stop();
        autoloadKnownFiles.Clear();

        if (string.IsNullOrWhiteSpace(settings.AutoloadFolderPath) || !Directory.Exists(settings.AutoloadFolderPath))
        {
            return;
        }

        foreach (string file in Directory.GetFiles(settings.AutoloadFolderPath))
        {
            autoloadKnownFiles.Add(file);
        }

        autoloadTimer ??= Dispatcher.CreateTimer();
        autoloadTimer.Interval = TimeSpan.FromSeconds(30);
        autoloadTimer.Tick -= OnAutoloadTimerTick;
        autoloadTimer.Tick += OnAutoloadTimerTick;
        autoloadTimer.Start();
    }

    /// <summary>
    /// Loads at most one new file per tick (same as the WinForms app - keeps a single locked/
    /// mid-upload file from blocking the rest, and naturally spreads loads across ticks). A
    /// file that can't be opened yet (e.g. still being written) is left unmarked so it's
    /// retried on a later tick instead of being skipped forever.
    /// </summary>
    private async void OnAutoloadTimerTick(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(settings.AutoloadFolderPath) || !Directory.Exists(settings.AutoloadFolderPath))
        {
            return;
        }

        string? newFile = null;
        foreach (string file in Directory.GetFiles(settings.AutoloadFolderPath))
        {
            if (!autoloadKnownFiles.Contains(file) && AutoloadExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                newFile = file;
                break;
            }
        }
        if (newFile == null)
        {
            AppLogger.Log($"Autoload: checked {settings.AutoloadFolderPath}, no new files found");
            // catch up on runs whose auto-align was deferred because the start-position
            // wizard was open (no wizard re-offer - the user isn't mid-action here)
            await AlignNewRunsAsync(offerWizard: false);
            return;
        }

        try
        {
            using FileStream testOpen = File.Open(newFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (IOException ex)
        {
            AppLogger.Log($"Autoload: {newFile} not ready yet, will retry: {ex.Message}");
            return;
        }

        autoloadKnownFiles.Add(newFile);
        string? warning = await ParseFileAsync(newFile);
        RefreshSelectionDefaults();
        // an in-use Delta-T extends to the just-loaded run (recomputed again after it's
        // aligned, but this covers loads where alignment doesn't run)
        RecomputeDeltaTime();
        RefreshCharts();
        if (!string.IsNullOrWhiteSpace(warning))
        {
            await DisplayAlertAsync("Parse Warnings", SummarizeWarnings(new[] { warning }), "OK");
        }
        await AlignNewRunsAsync();
    }

    private const float MinDragPixels = 6;

    /// <summary>
    /// What a press on the Strip Chart is doing. Touch has no hover, so one finger (or pen)
    /// always scrubs the cursor (TouchScrub) and zooming is a two-finger pinch instead; only
    /// a real mouse press starts the drag-to-zoom band (MouseZoomDrag), since a mouse can't
    /// pinch and still has hover for scrubbing.
    /// </summary>
    private enum StripChartGesture { None, TouchScrub, MouseZoomDrag }

    private StripChartGesture stripChartGesture = StripChartGesture.None;

    /// <summary>True from a pinch's Started until its Completed/Canceled - single-pointer
    /// handlers stand down so the two pinching fingers don't also scrub the cursor.</summary>
    private bool stripChartPinchActive;

    /// <summary>Pixel X where the current touch press landed - the anchor the pan-driven
    /// scrub offsets from, since pan events report translation, not position.</summary>
    private float stripChartTouchStartPixelX;

    // pinch-start snapshot: the visible X window and the axis value under the pinch center
    // (as a value + its fraction across the window), so each update rescales from a stable
    // baseline instead of compounding rounding on the live window
    private float pinchStartWidth;
    private float pinchAnchorAxis;
    private float pinchAnchorFraction;
    private float pinchTotalScale;

    /// <summary>Touch and pen scrub the cursor; only a real mouse gets the drag-zoom band.
    /// Non-Windows platforms are touch-first, so everything scrubs there.</summary>
    private static bool IsTouchLikePointer(PointerEventArgs e)
    {
#if WINDOWS
        Microsoft.UI.Xaml.Input.PointerRoutedEventArgs? platformArgs = e.PlatformArgs?.PointerRoutedEventArgs;
        return platformArgs != null
            && platformArgs.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse;
#else
        return true;
#endif
    }

    private void OnStripChartPointerPressed(PointerEventArgs e)
    {
        if (stripChartPinchActive)
        {
            return;
        }
        Point? position = e.GetPosition(StripChartView);
        if (!position.HasValue)
        {
            return;
        }
        if (IsTouchLikePointer(e))
        {
            // the cursor jumps to the finger immediately, so a plain tap places it too;
            // the press pixel anchors the pan-driven scrub (see OnStripChartPanUpdated)
            stripChartGesture = StripChartGesture.TouchScrub;
            stripChartTouchStartPixelX = (float)position.Value.X;
            SetCursorTime(stripChartDrawable.PixelXToTime(stripChartTouchStartPixelX), (float)position.Value.Y);
        }
        else
        {
            stripChartGesture = StripChartGesture.MouseZoomDrag;
            stripChartDrawable.DragStartPixelX = (float)position.Value.X;
            stripChartDrawable.DragCurrentPixelX = (float)position.Value.X;
        }
    }

    private void OnStripChartPointerMoved(PointerEventArgs e)
    {
        if (stripChartPinchActive)
        {
            return;
        }
        Point? position = e.GetPosition(StripChartView);
        switch (stripChartGesture)
        {
            case StripChartGesture.MouseZoomDrag:
                if (position.HasValue)
                {
                    stripChartDrawable.DragCurrentPixelX = (float)position.Value.X;
                }
                // the drag band only exists on the Strip Chart - the XY charts don't
                // change until the zoom is applied on release
                StripChartView.Invalidate();
                break;
            case StripChartGesture.TouchScrub:
            case StripChartGesture.None:
                // None = mouse hovering with no press - the cursor tracks the pointer
                // either way, except that a plain hover doesn't interrupt a playing video
                // (crossing the chart on the way to a button would pause it); a press does
                if (stripChartGesture == StripChartGesture.None && videoPlaying)
                {
                    break;
                }
                SetCursorTime(
                    position.HasValue ? stripChartDrawable.PixelXToTime((float)position.Value.X) : null,
                    position.HasValue ? (float)position.Value.Y : null);
                break;
        }
    }

    private void OnStripChartPointerReleased(PointerEventArgs e)
    {
        if (stripChartGesture == StripChartGesture.MouseZoomDrag)
        {
            FinishDragZoom(e.GetPosition(StripChartView));
        }
        stripChartGesture = StripChartGesture.None;
    }

    private void OnStripChartPointerExited()
    {
        CancelDragZoom();
        stripChartGesture = StripChartGesture.None;
        // deliberately keeps the cursor where it was rather than clearing it: on touch,
        // lifting the finger exits the control, and clearing here would erase the cursor
        // the user just placed (a side effect: leaving with the mouse also freezes the
        // cursor at its last position instead of hiding it, which keeps the readouts up)
    }

    private void OnStripChartTapped(Point? position)
    {
        if (stripChartPinchActive || !position.HasValue)
        {
            return;
        }
        SetCursorTime(stripChartDrawable.PixelXToTime((float)position.Value.X), (float)position.Value.Y);
    }

    /// <summary>
    /// One-finger drag scrub for touch, driven by the pan gesture because raw pointer-move
    /// events aren't available during touch drags: on Windows the pinch recognizer's
    /// manipulation mode swallows them mid-drag, and on Android touch raises no pointer
    /// events at all. On Windows the pointer press has already anchored the scrub at the
    /// finger (the cursor jumped there); on Android the pan itself starts the scrub,
    /// anchored at the current cursor so a drag slides it from where it was (tap places it
    /// outright). Mouse drags don't produce pan events, and the state checks keep this from
    /// fighting the mouse zoom band or a pinch.
    /// </summary>
    private void OnStripChartPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (stripChartPinchActive || stripChartGesture == StripChartGesture.MouseZoomDrag)
        {
            return;
        }
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                if (stripChartGesture != StripChartGesture.TouchScrub)
                {
                    stripChartGesture = StripChartGesture.TouchScrub;
                    float? anchor = stripChartDrawable.CursorTime.HasValue
                        ? stripChartDrawable.TimeToPixelX(stripChartDrawable.CursorTime.Value)
                        : null;
                    stripChartTouchStartPixelX = anchor ?? (float)(StripChartView.Width / 2);
                }
                break;
            case GestureStatus.Running:
                if (stripChartGesture == StripChartGesture.TouchScrub)
                {
                    SetCursorTime(stripChartDrawable.PixelXToTime(stripChartTouchStartPixelX + (float)e.TotalX));
                }
                break;
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                stripChartGesture = StripChartGesture.None;
                break;
        }
    }

    /// <summary>
    /// Two-finger pinch: rescales the Strip Chart's X window around the axis value under the
    /// pinch center - spreading zooms in, pinching zooms out, and zooming all the way out
    /// clears the window entirely (same as Zoom All). Track Map/Traction Circle narrow to the
    /// window's data as it changes, exactly like a drag-zoom.
    /// </summary>
    private void OnStripChartPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        switch (e.Status)
        {
            case GestureStatus.Started:
            {
                float? dataMin = stripChartDrawable.DataMinX;
                float? dataMax = stripChartDrawable.DataMaxX;
                if (!dataMin.HasValue || !dataMax.HasValue)
                {
                    return; // nothing plotted yet
                }
                stripChartGesture = StripChartGesture.None;
                CancelDragZoom();
                float visibleMin = stripChartDrawable.ZoomMinX ?? dataMin.Value;
                float visibleMax = stripChartDrawable.ZoomMaxX ?? dataMax.Value;
                pinchStartWidth = Math.Max(visibleMax - visibleMin, 1e-6f);
                float pixelX = (float)(e.ScaleOrigin.X * StripChartView.Width);
                pinchAnchorAxis = stripChartDrawable.PixelXToTime(pixelX) ?? (visibleMin + pinchStartWidth / 2);
                pinchAnchorFraction = (pinchAnchorAxis - visibleMin) / pinchStartWidth;
                pinchTotalScale = 1f;
                stripChartPinchActive = true;
                break;
            }
            case GestureStatus.Running when stripChartPinchActive:
                // e.Scale is the change since the last update, so accumulate
                pinchTotalScale *= (float)e.Scale;
                ApplyPinchWindow();
                break;
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                stripChartPinchActive = false;
                break;
        }
    }

    private void ApplyPinchWindow()
    {
        float? dataMin = stripChartDrawable.DataMinX;
        float? dataMax = stripChartDrawable.DataMaxX;
        if (!dataMin.HasValue || !dataMax.HasValue)
        {
            return;
        }
        float fullWidth = dataMax.Value - dataMin.Value;

        // fingers spreading (scale > 1) shrinks the window = zoom in
        float newWidth = pinchStartWidth / Math.Max(pinchTotalScale, 0.01f);
        if (newWidth >= fullWidth)
        {
            ResetZoomToFull();
            return;
        }
        newWidth = Math.Max(newWidth, fullWidth / 1000f); // cap zoom-in depth

        // keep the axis value that started under the pinch center at the same relative
        // position in the window, so the chart zooms "around the fingers"
        float newMin = pinchAnchorAxis - pinchAnchorFraction * newWidth;
        newMin = Math.Clamp(newMin, dataMin.Value, dataMax.Value - newWidth);
        ApplyZoom(newMin, newMin + newWidth);
    }

    /// <summary>
    /// Ends a Strip Chart drag-to-zoom gesture: too small a drag is treated as a click (no
    /// zoom change); otherwise the dragged pixel range becomes the Strip Chart's new X window,
    /// and Track Map/Traction Circle are narrowed to just that window's data per run.
    /// </summary>
    private void FinishDragZoom(Point? releasePosition)
    {
        if (!stripChartDrawable.DragStartPixelX.HasValue)
        {
            return;
        }
        float startPixel = stripChartDrawable.DragStartPixelX.Value;
        float endPixel = releasePosition.HasValue ? (float)releasePosition.Value.X : stripChartDrawable.DragCurrentPixelX ?? startPixel;

        stripChartDrawable.DragStartPixelX = null;
        stripChartDrawable.DragCurrentPixelX = null;

        if (Math.Abs(endPixel - startPixel) < MinDragPixels)
        {
            RefreshCharts();
            return;
        }

        float? axisA = stripChartDrawable.PixelXToTime(startPixel);
        float? axisB = stripChartDrawable.PixelXToTime(endPixel);
        if (!axisA.HasValue || !axisB.HasValue)
        {
            RefreshCharts();
            return;
        }

        ApplyZoom(Math.Min(axisA.Value, axisB.Value), Math.Max(axisA.Value, axisB.Value));
    }

    private void CancelDragZoom()
    {
        if (!stripChartDrawable.DragStartPixelX.HasValue)
        {
            return;
        }
        stripChartDrawable.DragStartPixelX = null;
        stripChartDrawable.DragCurrentPixelX = null;
        RefreshCharts();
    }

    // true while the scrollbar's own Value is being set from code (e.g. after a new drag-zoom
    // or a Zoom All reset) - suppresses OnStripChartScrollBarValueChanged so it doesn't treat
    // that programmatic move as a user pan and re-apply the same window redundantly
    private bool suppressScrollBarEvent;

    /// <summary>
    /// Applies a Strip Chart X-axis zoom window and narrows Track Map/Traction Circle to just
    /// that window's data, per run (a Time-axis selection is in TimeOffset-shifted display
    /// units per run, so each run needs its own converted window - see
    /// <see cref="StripChartDrawable.GetPerRunTimeRange"/>). Also resizes the pan scrollbar to
    /// the new window width, since this is called for a fresh drag-zoom selection (as opposed
    /// to just panning an existing window, which keeps the same width).
    /// </summary>
    private void ApplyZoom(float axisMin, float axisMax)
    {
        stripChartDrawable.ZoomMinX = axisMin;
        stripChartDrawable.ZoomMaxX = axisMax;
        ApplyTimeRangeFilter(axisMin, axisMax);
        UpdateScrollBarRange();
        RefreshCharts();
    }

    private void ApplyTimeRangeFilter(float axisMin, float axisMax)
    {
        IReadOnlyDictionary<string, (float TMin, float TMax)> timeRanges = stripChartDrawable.GetPerRunTimeRange(axisMin, axisMax);
        trackMapDrawable.TimeRangeFilter = timeRanges;
        tractionCircleDrawable.TimeRangeFilter = timeRanges;
        barChartDrawable.TimeRangeFilter = timeRanges;
    }

    /// <summary>
    /// Sizes the pan scrollbar to the current zoom window: its range covers every possible
    /// window start position (so the thumb can slide from the very start to the very end of
    /// the full data), and it's hidden entirely when not zoomed in (nothing to pan).
    /// </summary>
    private void UpdateScrollBarRange()
    {
        float? dataMin = stripChartDrawable.DataMinX;
        float? dataMax = stripChartDrawable.DataMaxX;
        float? zoomMin = stripChartDrawable.ZoomMinX;
        float? zoomMax = stripChartDrawable.ZoomMaxX;
        if (!dataMin.HasValue || !dataMax.HasValue || !zoomMin.HasValue || !zoomMax.HasValue)
        {
            StripChartScrollBar.IsVisible = false;
            return;
        }

        float windowWidth = zoomMax.Value - zoomMin.Value;
        float fullWidth = dataMax.Value - dataMin.Value;
        if (windowWidth <= 0 || windowWidth >= fullWidth - 0.0001f)
        {
            StripChartScrollBar.IsVisible = false;
            return;
        }

        suppressScrollBarEvent = true;
        StripChartScrollBar.Minimum = dataMin.Value;
        StripChartScrollBar.Maximum = dataMax.Value - windowWidth;
        StripChartScrollBar.Value = Math.Clamp(zoomMin.Value, StripChartScrollBar.Minimum, StripChartScrollBar.Maximum);
        suppressScrollBarEvent = false;
        StripChartScrollBar.IsVisible = true;
    }

    /// <summary>Pans the current zoom window (keeping its width) as the scrollbar is dragged.</summary>
    private void OnStripChartScrollBarValueChanged(object? sender, ValueChangedEventArgs e)
    {
        if (suppressScrollBarEvent || !stripChartDrawable.ZoomMinX.HasValue || !stripChartDrawable.ZoomMaxX.HasValue)
        {
            return;
        }
        float width = stripChartDrawable.ZoomMaxX.Value - stripChartDrawable.ZoomMinX.Value;
        float newMin = (float)e.NewValue;
        float newMax = newMin + width;

        stripChartDrawable.ZoomMinX = newMin;
        stripChartDrawable.ZoomMaxX = newMax;
        ApplyTimeRangeFilter(newMin, newMax);
        RefreshCharts();
    }

    /// <summary>
    /// When zoomed in, shifts the zoom window (same width) by however far the cursor is
    /// moving, so the cursor stays at the same relative position on screen - used while a
    /// synced video drives the cursor. If the cursor isn't currently inside the window (or
    /// there's none yet), the window is centred on the new position instead. The window is
    /// clamped to the data range, so near either end the cursor drifts toward the edge.
    /// </summary>
    private void PanZoomWindowWithCursor(float? oldCursor, float newCursor)
    {
        float? dataMin = stripChartDrawable.DataMinX;
        float? dataMax = stripChartDrawable.DataMaxX;
        float? zoomMin = stripChartDrawable.ZoomMinX;
        float? zoomMax = stripChartDrawable.ZoomMaxX;
        if (!dataMin.HasValue || !dataMax.HasValue || !zoomMin.HasValue || !zoomMax.HasValue)
        {
            return;
        }
        float width = zoomMax.Value - zoomMin.Value;
        if (width <= 0 || width >= dataMax.Value - dataMin.Value - 0.0001f)
        {
            return;
        }

        float newMin;
        if (oldCursor is float old && old >= zoomMin.Value && old <= zoomMax.Value)
        {
            newMin = zoomMin.Value + (newCursor - old);
        }
        else if (newCursor < zoomMin.Value || newCursor > zoomMax.Value)
        {
            newMin = newCursor - width / 2f;
        }
        else
        {
            return; // already in view and no reference to keep - leave the window alone
        }
        newMin = Math.Clamp(newMin, dataMin.Value, dataMax.Value - width);
        if (newMin == zoomMin.Value)
        {
            return;
        }

        stripChartDrawable.ZoomMinX = newMin;
        stripChartDrawable.ZoomMaxX = newMin + width;
        ApplyTimeRangeFilter(newMin, newMin + width);
        suppressScrollBarEvent = true;
        StripChartScrollBar.Value = Math.Clamp(newMin, StripChartScrollBar.Minimum, StripChartScrollBar.Maximum);
        suppressScrollBarEvent = false;
        RefreshCharts();
    }

    /// <summary>
    /// Updates the Strip Chart's own cursor line (in whatever units its X axis uses - e.g.
    /// seconds for Time, or arbitrary units for Distance) plus the other two charts' box
    /// cursor. The other charts key their data by raw, unoffset timestamp, so the axis
    /// value is converted per run - the same aligned cursor position is a different raw
    /// time in each run once alignment offsets differ.
    /// </summary>
    /// <param name="fromVideo">True when a playing/stepped synced video is moving the
    /// cursor - the video mustn't then be sent back to where it already is.</param>
    private void SetCursorTime(float? axisValue, float? pixelY = null, bool fromVideo = false)
    {
        // remember where the pointer is vertically so the readout can dodge it (drawn at
        // the opposite half of the plot); a null keeps the last known position - touch
        // scrubs drive this from pan events, which don't report an absolute Y
        if (pixelY.HasValue)
        {
            stripChartDrawable.CursorPixelY = pixelY;
        }
        // the Strip Chart always repaints (its readout follows the pointer vertically too),
        // but the XY box cursors only move when the axis value actually changes - purely
        // vertical pointer movement shouldn't convert and repaint them for nothing
        bool axisValueChanged = axisValue != stripChartDrawable.CursorTime;
        stripChartDrawable.CursorTime = axisValue;
        StripChartView.Invalidate();
        if (axisValueChanged)
        {
            IReadOnlyDictionary<string, float>? cursorTimes =
                axisValue.HasValue ? stripChartDrawable.GetPerRunCursorTimes(axisValue.Value) : null;
            trackMapDrawable.CursorTimes = cursorTimes;
            tractionCircleDrawable.CursorTimes = cursorTimes;
            barChartDrawable.CursorTimes = cursorTimes;
            TrackMapView.Invalidate();
            TractionCircleView.Invalidate();
            BarChartView.Invalidate();
            if (!fromVideo && cursorTimes != null)
            {
                VideoFollowCursor(cursorTimes);
            }
        }
    }

    // ===== Replay (VCR) controls =====

    /// <summary>Top-bar toggle: shows/hides the VCR control bar under the Strip Chart. Turning
    /// replay off also stops any in-progress playback.</summary>
    private void OnReplayToggleClicked(object? sender, EventArgs e)
    {
        bool on = !ReplayControls.IsVisible;
        ReplayControls.IsVisible = on;
        ReplayToggleButton.Text = on ? "Replay: On" : "Replay: Off";
        if (!on)
        {
            PauseReplay();
        }
    }

    /// <summary>The axis-space (seconds, for the Time axis) window replay plays through: the
    /// current zoom window if zoomed, otherwise the full data range. Null when nothing is
    /// plotted or the range is degenerate.</summary>
    private (float Min, float Max)? ReplayRange()
    {
        float? dataMin = stripChartDrawable.DataMinX;
        float? dataMax = stripChartDrawable.DataMaxX;
        if (!dataMin.HasValue || !dataMax.HasValue)
        {
            return null;
        }
        float min = stripChartDrawable.ZoomMinX ?? dataMin.Value;
        float max = stripChartDrawable.ZoomMaxX ?? dataMax.Value;
        return max > min ? (min, max) : null;
    }

    private void OnReplayPlayPause(object? sender, EventArgs e)
    {
        if (VideoDrivesReplay)
        {
            // a synced video on screen plays in real time and carries the cursor with it
            // (only the sweep timer is stopped here - PauseReplay would pause the video too)
            replayPlaying = false;
            replayTimer?.Stop();
            ToggleVideoPlayback();
            return;
        }
        if (replayPlaying)
        {
            PauseReplay();
            return;
        }
        if (ReplayRange() is not (float min, float max))
        {
            return; // nothing to play
        }
        // resume from the current cursor, unless it's unset or parked at the end
        float? cursor = stripChartDrawable.CursorTime;
        if (!cursor.HasValue || cursor.Value < min || cursor.Value >= max)
        {
            SetCursorTime(min);
        }
        replayTimer ??= CreateReplayTimer();
        replayLastTick = DateTime.UtcNow;
        replayPlaying = true;
        ReplayPlayPauseButton.Text = "⏸";
        replayTimer.Start();
    }

    private void PauseReplay()
    {
        replayPlaying = false;
        replayTimer?.Stop();
        ReplayPlayPauseButton.Text = "▶";
        PauseVideo();
    }

    private IDispatcherTimer CreateReplayTimer()
    {
        IDispatcherTimer timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ReplayFrameMs);
        timer.Tick += OnReplayTick;
        return timer;
    }

    private void OnReplayTick(object? sender, EventArgs e)
    {
        if (ReplayRange() is not (float min, float max))
        {
            PauseReplay();
            return;
        }
        // advance by real elapsed time so playback speed is independent of frame rate
        DateTime now = DateTime.UtcNow;
        float dt = (float)(now - replayLastTick).TotalSeconds;
        replayLastTick = now;

        // advance a fraction of the visible range, so playback speed means the same thing
        // regardless of what the X axis is (Time in seconds, Distance in feet, ...): at 1x the
        // cursor crosses the whole range in BaseTraverseSeconds, scaled by the speed multiplier
        float span = max - min;
        float next = (stripChartDrawable.CursorTime ?? min) + span * (dt * replaySpeed / BaseTraverseSeconds);
        if (next >= max)
        {
            if (replayLoop)
            {
                next = min + (next - min) % (max - min); // wrap, tolerant of a large dt
            }
            else
            {
                SetCursorTime(max);
                PauseReplay();
                return;
            }
        }
        SetCursorTime(next);
    }

    private void OnReplayToStart(object? sender, EventArgs e)
    {
        if (ReplayRange() is (float min, float _))
        {
            SetCursorTime(min);
            replayLastTick = DateTime.UtcNow; // keep playing smoothly if mid-playback
        }
    }

    private void OnReplayToEnd(object? sender, EventArgs e)
    {
        if (ReplayRange() is (float _, float max))
        {
            PauseReplay();
            SetCursorTime(max);
        }
    }

    private void OnReplayStepBack(object? sender, EventArgs e) => ReplayStep(-1);
    private void OnReplayStepForward(object? sender, EventArgs e) => ReplayStep(+1);

    /// <summary>Nudges the cursor one step (0.5% of the visible range) and pauses playback -
    /// stepping is a paused, frame-by-frame action.</summary>
    private void ReplayStep(int direction)
    {
        if (ReplayRange() is not (float min, float max))
        {
            return;
        }
        PauseReplay();
        float step = (max - min) / 200f;
        float cursor = stripChartDrawable.CursorTime ?? min;
        SetCursorTime(Math.Clamp(cursor + direction * step, min, max));
    }

    private void OnReplaySpeedChanged(object? sender, EventArgs e)
    {
        replaySpeed = ReplaySpeedPicker.SelectedIndex switch
        {
            0 => 0.25f,
            1 => 0.5f,
            3 => 2f,
            4 => 4f,
            _ => 1f,
        };
        if (videoPath != null)
        {
            // carry the playback estimate over to the new rate before changing it
            videoLastPosition = CurrentVideoPosition();
            videoLastPositionAt = DateTime.UtcNow;
            VideoPlayer.Speed = replaySpeed;
        }
    }

    private void OnReplayLoopToggle(object? sender, EventArgs e)
    {
        replayLoop = !replayLoop;
        ReplayLoopButton.Text = replayLoop ? "Loop: On" : "Loop: Off";
    }

    /// <summary>
    /// Keeps the Track Map/Traction Circle box cursor scoped to runs actually displayed on the
    /// Strip Chart. Those two charts have their own independent run selection (which usually
    /// defaults to every loaded run), so without this a run with no checked Strip Chart channel
    /// would still show a box cursor - looking like an extra, unexplained marker.
    /// </summary>
    private void UpdateCursorEligibleRuns()
    {
        HashSet<string> runNames = stripChartSelection.Select(s => s.RunName).Where(r => !hiddenRuns.Contains(r)).ToHashSet();
        trackMapDrawable.CursorEligibleRuns = runNames;
        tractionCircleDrawable.CursorEligibleRuns = runNames;
    }

    /// <summary>
    /// Files &gt; Open: one picker for any mix of log files, a track map and a video, sorted
    /// by extension. The track map loads first so the runs align to its start line as they
    /// load, then every log file, then the video (it needs the runs to sync against). Only
    /// the first track map and the first video are used - the rest are reported as skipped.
    /// </summary>
    private async void OnOpenAnyFilesClicked(object? sender, EventArgs e)
    {
        IReadOnlyList<string> picked;
        try
        {
            picked = await OpenFilesPicker.PickAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"OnOpenAnyFilesClicked: picker failed: {ex.Message}");
            await DisplayAlertAsync("Open Failed", ex.Message, "OK");
            return;
        }

        string? videoLoaded = null;
        try
        {
            static string Ext(string p) => Path.GetExtension(p).ToLowerInvariant();
            List<string> maps = picked.Where(p => Ext(p) == OpenFilesPicker.TrackMapExtension).ToList();
            List<string> videos = picked.Where(p => VideoFileAccess.Extensions.Contains(Ext(p))).ToList();
            List<string> logs = picked.Where(p => OpenFilesPicker.LogExtensions.Contains(Ext(p))).ToList();
            List<string> skipped = picked.Except(maps).Except(videos).Except(logs)
                .Select(p => $"{Path.GetFileName(p)} (not a log, track map or video)")
                .Concat(maps.Skip(1).Select(p => $"{Path.GetFileName(p)} (only one track map is used)"))
                .Concat(videos.Skip(1).Select(p => $"{Path.GetFileName(p)} (only one video is used)"))
                .ToList();

            if (maps.Count > 0)
            {
                // with logs coming, stay quiet: they align to the map as they load
                await LoadTrackMapAsync(maps[0], quietIfNoRuns: logs.Count > 0);
            }
            if (logs.Count > 0)
            {
                await LoadLogFilesAsync(logs);
            }
            if (videos.Count > 0 && await LoadVideoFromPathAsync(videos[0]))
            {
                videoLoaded = videos[0];
            }
            if (skipped.Count > 0)
            {
                await DisplayAlertAsync("Open", "Skipped:\n" + string.Join("\n", skipped), "OK");
            }
        }
        finally
        {
            // iOS/Mac: release the picked files' access, keeping only the loaded video's
            OpenFilesPicker.Finish(videoLoaded);
        }
    }

    private async Task LoadLogFilesAsync(IReadOnlyList<string> filePaths)
    {
        // Parse every file before touching the charts even once: redrawing the GraphicsViews
        // after each file in quick succession (once per file, back-to-back with no time for the
        // native WinUI compositor to settle) is what was crashing the whole process natively
        // (STATUS_STOWED_EXCEPTION inside Microsoft.UI.Xaml.dll) when several files were opened
        // at once. Loading one file at a time never hit it, since the picker's own dialog gave
        // the UI a break between redraws.
        List<string> warnings = new();
        foreach (string filePath in filePaths)
        {
            string? warning = await ParseFileAsync(filePath);
            if (!string.IsNullOrWhiteSpace(warning))
            {
                warnings.Add(warning);
            }
        }

        if (filePaths.Count > 0)
        {
            RefreshSelectionDefaults();
            // an in-use Delta-T extends to the just-loaded runs (recomputed again after
            // they're aligned, but this covers loads where alignment doesn't run)
            RecomputeDeltaTime();
            RefreshCharts();
        }

        if (warnings.Count > 0)
        {
            await DisplayAlertAsync("Parse Warnings", SummarizeWarnings(warnings), "OK");
        }

        if (filePaths.Count > 0)
        {
            // first load: the wizard marks the start position on the first run; every run
            // loaded after aligns to it automatically
            await AlignNewRunsAsync();
        }
    }

    /// <summary>
    /// Caps parse-warning text to something an alert dialog can actually lay out: a badly
    /// mismatched file produces a warning line per record, and handing DisplayAlert
    /// megabytes of text pinned the UI thread in layout - the app looked frozen right after
    /// the charts drew. The full text is in the app log (see ParseFileAsync).
    /// </summary>
    private static string SummarizeWarnings(IReadOnlyList<string> warnings)
    {
        const int maxLinesPerFile = 12;
        List<string> trimmed = new();
        foreach (string warning in warnings)
        {
            string[] lines = warning.Split('\n');
            if (lines.Length <= maxLinesPerFile)
            {
                trimmed.Add(warning);
            }
            else
            {
                trimmed.Add(string.Join("\n", lines.Take(maxLinesPerFile))
                    + $"\n... and {lines.Length - maxLinesPerFile} more warning lines (see the app log)");
            }
        }
        return string.Join("\n\n", trimmed);
    }

    /// <summary>Parses one log file into <see cref="dataLogger"/>. Returns any parse warning
    /// text (or null), and does not touch the charts - callers refresh them once, afterward.
    /// A file whose run is already loaded is refused with an alert: run names (the file name
    /// without extension) key all per-run state, so loading a duplicate corrupts selections
    /// and crashes Android outright.</summary>
    private async Task<string?> ParseFileAsync(string filePath)
    {
        string runName = Path.GetFileNameWithoutExtension(filePath);
        if (dataLogger.runData.Any(r => r.runName.Equals(runName, StringComparison.OrdinalIgnoreCase)))
        {
            AppLogger.Log($"Refused {filePath}: run \"{runName}\" is already loaded");
            await DisplayAlertAsync(
                "Already Loaded",
                $"{Path.GetFileName(filePath)} is already loaded. To reload it, remove the run in Settings first.",
                "OK");
            return null;
        }

        string extension = Path.GetExtension(filePath).ToLowerInvariant();
        AppLogger.Log($"Opening file {filePath}");
        await ShowBusyAsync($"Opening {Path.GetFileName(filePath)}…");
        try
        {
            string? warning = extension switch
            {
                ".txt" => await Task.Run(() => parser.ReadTXTFile(dataLogger, filePath)),
                ".ylg" => await Task.Run(() => parser.ReadYLGFile(dataLogger, filePath)),
                ".yl5" => await Task.Run(() => parser.ReadYL5File(dataLogger, filePath)),
                ".csv" => await Task.Run(() => parser.ReadDelimitedFile(dataLogger, filePath, ',')),
                ".tsv" => await Task.Run(() => parser.ReadDelimitedFile(dataLogger, filePath, '\t')),
                _ => throw new NotSupportedException($"Unsupported file type \"{extension}\".")
            };
            AppLogger.Log($"Opened file {filePath}");
            if (!string.IsNullOrWhiteSpace(warning))
            {
                // full warning text lives here; the alert only shows a capped summary
                AppLogger.Log($"Parse warnings for {filePath}:{Environment.NewLine}{warning}");
            }
            return warning;
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Failed to open {filePath}: {ex.Message}");
            HideBusy();
            await DisplayAlertAsync("Load Failed", $"{Path.GetFileName(filePath)}:\n{ex.Message}", "OK");
            return null;
        }
        finally
        {
            HideBusy();
        }
    }

    /// <summary>Shows the busy overlay with <paramref name="text"/> and gives the UI a moment
    /// to draw it, so work started right after (even on the UI thread) has it on screen.</summary>
    private async Task ShowBusyAsync(string text)
    {
        BusyLabel.Text = text;
        BusyIndicator.IsRunning = true;
        BusyOverlay.IsVisible = true;
        // Task.Yield can resume before the next frame renders; a short delay lets it draw
        await Task.Delay(30);
    }

    private void HideBusy()
    {
        BusyOverlay.IsVisible = false;
        BusyIndicator.IsRunning = false;
    }

    /// <summary>
    /// Gives each newly loaded run its default selections - and changes nothing else. A run
    /// is defaulted exactly once, when it first appears; loading more files never touches
    /// the checkboxes of runs already on the charts (it used to rebuild every graph's
    /// selection on each load, silently clobbering what the user had checked). Strip Chart
    /// defaults are stripChartDefaultChannelNames (the last applied picker selection, or
    /// gX/gY/gZ initially), falling back to all of the run's selectable channels; the XY
    /// charts simply include the run. X/Y axis channel choices are separate fields and
    /// persist as-is regardless of this method.
    /// </summary>
    private void RefreshSelectionDefaults()
    {
        foreach (RunData run in dataLogger.runData)
        {
            if (!selectionInitializedRuns.Add(run.runName))
            {
                continue; // already defaulted once - the user's checkboxes stand
            }

            List<string> channelsToDefault = run.channels.Keys
                .Where(stripChartDefaultChannelNames.Contains)
                .ToList();
            if (channelsToDefault.Count == 0)
            {
                channelsToDefault = run.channels.Keys.Where(n => !NonSelectableChannels.Contains(n)).ToList();
            }
            foreach (string name in channelsToDefault)
            {
                stripChartSelection.Add((run.runName, name));
            }
            // Delta-T in use? the new run gets the calculated channel too (data lands via
            // RecomputeDeltaTime right after this), so select it like the original runs
            // were when Delta-T was first computed. Safe to select before the data exists:
            // the drawable only draws channels the run actually has.
            if (deltaTimeBaseRunName != null)
            {
                stripChartSelection.Add((run.runName, DeltaTime.ChannelName));
            }

            trackMapSelectedRuns.Add(run.runName);
            tractionCircleSelectedRuns.Add(run.runName);
        }

        UpdateCursorEligibleRuns();
    }

    private static string EncodeSeriesKey(string channelName, string runName) => channelName + KeySeparator + runName;

    private static (string ChannelName, string RunName) DecodeSeriesKey(string key)
    {
        int idx = key.IndexOf(KeySeparator);
        return (key[..idx], key[(idx + 1)..]);
    }

    private List<string> GetAllChannelNames()
    {
        SortedSet<string> names = new();
        foreach (RunData run in dataLogger.runData)
        {
            foreach (string name in run.channels.Keys)
            {
                names.Add(name);
            }
        }
        return names.ToList();
    }

    /// <summary>Top-bar "Time": run alignment and the timing views, in one button to save
    /// toolbar width on narrower screens (iPad).</summary>
    private async void OnTimeMenuClicked(object? sender, EventArgs e)
    {
        const string alignRuns = "Align Runs";
        const string lapSector = "Lap/Sector Times";
        const string lapOverlay = "Lap Overlay";
        const string removeLapOverlay = "Remove Lap Overlay";
        const string deltaTime = "Delta Time";
        List<string> items = new() { alignRuns, lapSector, lapOverlay };
        if (dataLogger.runData.Any(r => r.LapSourceRunName != null))
        {
            items.Add(removeLapOverlay);
        }
        items.Add(deltaTime);
        string choice = await DisplayActionSheetAsync("Time", "Cancel", null, items.ToArray());
        switch (choice)
        {
            case alignRuns:
                OnAlignRunsClicked(sender, e);
                break;
            case lapSector:
                OnTrackTimingClicked(sender, e);
                break;
            case lapOverlay:
                await ShowLapOverlayAsync();
                break;
            case removeLapOverlay:
                RemoveLapOverlay();
                break;
            case deltaTime:
                OnDeltaTimeClicked(sender, e);
                break;
        }
    }

    /// <summary>
    /// Time &gt; Lap Overlay: cuts a run into one run per complete lap of the active circuit track
    /// map (see <see cref="LapSplitter"/>), each starting at time and distance zero on the start
    /// line, so the laps overlay on the Strip Chart like separate runs. The laps get the channels
    /// the source run had on the Strip Chart, and the source run is hidden. Overlaying a run again
    /// replaces its earlier laps.
    /// </summary>
    private async Task ShowLapOverlayAsync()
    {
        const string title = "Lap Overlay";
        TrackMap? map = dataLogger.AlignmentTrackMap;
        if (map == null)
        {
            await DisplayAlertAsync(title, "Load a track map first (Files > Open, or Files > Track Map > Load Track Map).", "OK");
            return;
        }
        if (!map.SameStartFinish)
        {
            await DisplayAlertAsync(title, $"'{map.Name}' is a point-to-point map - lap overlay needs a circuit map (start line = finish line).", "OK");
            return;
        }
        List<RunData> sources = dataLogger.runData.Where(r => r.LapSourceRunName == null).ToList();
        if (sources.Count == 0)
        {
            await DisplayAlertAsync(title, "Load a log file first.", "OK");
            return;
        }
        RunData? source = sources[0];
        if (sources.Count > 1)
        {
            string choice = await DisplayActionSheetAsync("Lap Overlay - pick the run", "Cancel", null,
                sources.Select(r => r.runName).ToArray());
            source = sources.FirstOrDefault(r => r.runName == choice);
            if (source == null)
            {
                return; // cancelled
            }
        }

        List<RunData> laps;
        try
        {
            laps = OverlayLaps(source, await SplitLapsAsync(source, map));
        }
        finally
        {
            HideBusy();
        }
        if (laps.Count == 0)
        {
            await DisplayAlertAsync(title, $"{source.runName} has no complete lap of '{map.Name}' (it needs two start-line crossings).", "OK");
            return;
        }
        RecomputeDeltaTime();
        UpdateCursorEligibleRuns();
        ResetZoomToFull();

        RunData best = laps.MinBy(l => l.LapTime ?? float.MaxValue)!;
        await DisplayAlertAsync(title,
            $"{laps.Count} laps of {source.runName} overlaid, each starting at 0 on the start line; {source.runName} itself is hidden.\n\n" +
            $"Best: {best.runName}.\n\n" +
            "Files > Show / Hide Runs picks the laps to compare. Time > Delta Time with the best lap as the base shows where each lap gains or loses time. " +
            "Time > Remove Lap Overlay goes back to the whole run.", "OK");
    }

    /// <summary>
    /// Cuts <paramref name="source"/> into its complete laps of the circuit <paramref name="map"/>
    /// off the UI thread, with the busy overlay up (the caller hides it). The split only reads
    /// the run, and the overlay blocks input meanwhile, so nothing changes it underneath.
    /// </summary>
    private async Task<List<RunData>> SplitLapsAsync(RunData source, TrackMap map)
    {
        await ShowBusyAsync($"Finding laps in {source.runName}…");
        return await Task.Run(() => LapSplitter.Split(source, map));
    }

    /// <summary>
    /// Adds <paramref name="laps"/> (from <see cref="SplitLapsAsync"/>) as runs, replacing any
    /// earlier laps of <paramref name="source"/>, each showing the Strip Chart channels the
    /// source run showed, and hides the source run. Returns the laps; empty - and nothing
    /// changed - when the run has no complete lap. The caller recomputes Delta-T and
    /// refreshes the charts.
    /// </summary>
    private List<RunData> OverlayLaps(RunData source, List<RunData> laps)
    {
        if (laps.Count == 0)
        {
            return laps;
        }

        // overlaying the same run again replaces its earlier laps
        List<string> earlier = dataLogger.runData.Where(r => r.LapSourceRunName == source.runName).Select(r => r.runName).ToList();
        if (earlier.Count > 0)
        {
            RemoveRuns(earlier);
        }

        // the laps show what the source run showed on the Strip Chart (or the defaults)
        List<string> channels = stripChartSelection.Where(s => s.RunName == source.runName).Select(s => s.ChannelName).ToList();
        if (channels.Count == 0)
        {
            channels = source.channels.Keys.Where(stripChartDefaultChannelNames.Contains).ToList();
        }
        foreach (RunData lap in laps)
        {
            dataLogger.runData.Add(lap);
            selectionInitializedRuns.Add(lap.runName);
            foreach (string channel in channels.Where(lap.channels.ContainsKey))
            {
                stripChartSelection.Add((lap.runName, channel));
            }
            if (deltaTimeBaseRunName != null)
            {
                stripChartSelection.Add((lap.runName, DeltaTime.ChannelName));
            }
            trackMapSelectedRuns.Add(lap.runName);
            tractionCircleSelectedRuns.Add(lap.runName);
        }
        hiddenRuns.Add(source.runName);
        // the laps carry their own start-line alignment
        alignedRunCount = dataLogger.runData.Count;
        AppLogger.Log($"Lap overlay: {laps.Count} laps of {source.runName}, best {laps.MinBy(l => l.LapTime ?? float.MaxValue)!.runName}");
        return laps;
    }

    /// <summary>
    /// The default view of a session on a circuit: every run in <paramref name="runs"/> with at
    /// least one complete lap of the active circuit track map (two or more start-line crossings)
    /// is shown as a lap overlay instead of one long trace. Lap runs themselves are skipped.
    /// Returns how many runs were overlaid.
    /// </summary>
    private async Task<int> AutoOverlayLapsAsync(IEnumerable<RunData> runs)
    {
        TrackMap? map = dataLogger.AlignmentTrackMap;
        if (map == null || !map.SameStartFinish)
        {
            return 0;
        }
        int overlaid = 0;
        try
        {
            foreach (RunData run in runs.Where(r => r.LapSourceRunName == null).ToList())
            {
                if (OverlayLaps(run, await SplitLapsAsync(run, map)).Count > 0)
                {
                    overlaid++;
                }
            }
        }
        finally
        {
            HideBusy();
        }
        if (overlaid > 0)
        {
            UpdateCursorEligibleRuns();
            ResetZoomToFull();
        }
        return overlaid;
    }

    /// <summary>Time &gt; Remove Lap Overlay: unloads every lap overlay run and shows their
    /// source runs again.</summary>
    private void RemoveLapOverlay()
    {
        List<RunData> laps = dataLogger.runData.Where(r => r.LapSourceRunName != null).ToList();
        HashSet<string> sources = laps.Select(r => r.LapSourceRunName!).ToHashSet();
        RemoveRuns(laps.Select(r => r.runName).ToList());
        hiddenRuns.ExceptWith(sources);
        UpdateCursorEligibleRuns();
        ResetZoomToFull();
    }

    /// <summary>Top-bar "Files": the combined Open and the Track Map menu, in one button to
    /// save toolbar width on narrower screens (iPad).</summary>
    private async void OnFilesMenuClicked(object? sender, EventArgs e)
    {
        const string open = "Open (logs, track map, video)";
        const string trackMap = "Track Map";
        const string showHide = "Show / Hide Runs";
        const string fileInfo = "File Info (sizes, channels, samples)";
        string choice = await DisplayActionSheetAsync("Files", "Cancel", null, open, trackMap, showHide, fileInfo);
        switch (choice)
        {
            case fileInfo:
                await Navigation.PushModalAsync(new FileInfoPage(dataLogger.runData));
                break;
            case showHide:
                await OpenRunVisibilityAsync();
                break;
            case open:
                OnOpenAnyFilesClicked(sender, e);
                break;
            case trackMap:
                OnTrackMapMenuClicked(sender, e);
                break;
        }
    }

    /// <summary>Top-bar "Channels": one menu for the three charts' channel pickers, to save
    /// toolbar width on narrower screens (iPad).</summary>
    private async void OnChannelsMenuClicked(object? sender, EventArgs e)
    {
        const string stripChart = "Strip Chart Channels";
        const string trackMap = "Track Map Channels";
        const string tractionCircle = "Traction Circle Channels";
        const string channelSetup = "Channel Setup (names, scaling)";
        const string hubSetup = "Hub Setup (config.ini nodes)";
        const string barChart = "Bar Chart (time in range)";
        string choice = await DisplayActionSheetAsync("Channels", "Cancel", null, stripChart, trackMap, tractionCircle, barChart, channelSetup, hubSetup);
        switch (choice)
        {
            case barChart:
                await OpenBarChartSetupAsync();
                break;
            case channelSetup:
                await OpenChannelSetupAsync();
                break;
            case hubSetup:
                await Navigation.PushModalAsync(new HubSetupPage());
                break;
            case stripChart:
                OnSelectStripChartChannelsClicked(sender, e);
                break;
            case trackMap:
                OnSelectTrackMapChannelsClicked(sender, e);
                break;
            case tractionCircle:
                OnSelectTractionCircleChannelsClicked(sender, e);
                break;
        }
    }

    private async void OnSelectStripChartChannelsClicked(object? sender, EventArgs e)
    {
        if (dataLogger.runData.Count == 0)
        {
            await DisplayAlertAsync("Select Channels", "No channels available yet - load a log file first.", "OK");
            return;
        }

        SortedDictionary<string, List<ChannelOption>> byChannel = new();
        for (int runIdx = 0; runIdx < dataLogger.runData.Count; runIdx++)
        {
            RunData run = dataLogger.runData[runIdx];
            foreach (string name in run.channels.Keys)
            {
                if (NonSelectableChannels.Contains(name))
                {
                    continue;
                }
                if (!byChannel.TryGetValue(name, out List<ChannelOption>? items))
                {
                    items = new List<ChannelOption>();
                    byChannel[name] = items;
                }
                string key = EncodeSeriesKey(name, run.runName);
                ChannelOption option = new(key, run.runName, stripChartSelection.Contains((run.runName, name)));
                // the color the trace actually draws with (run index into the auto palette,
                // same as the drawable), so the swatch isn't blank without an override
                option.AutoColor = profileChannelColors.TryGetValue(name, out Color? profileColor) ? profileColor : ChartColors.ForRunIndex(runIdx);
                if (stripChartChannelColorOverride.TryGetValue((run.runName, name), out Color? color))
                {
                    option.Color = color;
                }
                items.Add(option);
            }
        }
        List<SeriesGroup> groups = byChannel.Select(kv =>
        {
            SeriesGroup group = new(kv.Key, kv.Value);
            if (stripChartChannelGraphIndex.TryGetValue(kv.Key, out int graphIndex))
            {
                group.GraphIndex = graphIndex;
            }
            group.Inverted = stripChartInvertedChannels.Contains(kv.Key);
            if (stripChartChannelPenWidth.TryGetValue(kv.Key, out float penWidth))
            {
                group.PenWidth = penWidth;
            }
            group.Expanded = stripChartExpandedChannels.Contains(kv.Key);
            return group;
        }).ToList();
        // the Strip Chart's X axis only makes sense against Time or a distance channel -
        // plotting channel-vs-channel belongs to the XY charts. Distance-GPS is excluded:
        // only the calculated Distance channel is offered.
        List<string> xAxisOptions = new() { StripChartDrawable.TimeAxis };
        xAxisOptions.AddRange(GetAllChannelNames()
            .Where(n => n.StartsWith("Distance", StringComparison.OrdinalIgnoreCase)
                     && !n.Equals("Distance-GPS", StringComparison.OrdinalIgnoreCase)));

        ChannelSelectionPage page = new("Strip Chart Channels", groups, result =>
        {
            stripChartSelection.Clear();
            foreach (string key in result.SelectedKeys)
            {
                (string channelName, string runName) = DecodeSeriesKey(key);
                stripChartSelection.Add((runName, channelName));
            }
            if (result.XAxis != null)
            {
                stripChartXAxis = result.XAxis;
                stripChartDrawable.XAxisChannel = stripChartXAxis;
            }
            foreach (SeriesGroup group in groups)
            {
                stripChartChannelGraphIndex[group.Header] = group.GraphIndex;
                stripChartChannelPenWidth[group.Header] = group.PenWidth;
                if (group.Inverted)
                {
                    stripChartInvertedChannels.Add(group.Header);
                }
                else
                {
                    stripChartInvertedChannels.Remove(group.Header);
                }
                if (group.Expanded)
                {
                    stripChartExpandedChannels.Add(group.Header);
                }
                else
                {
                    stripChartExpandedChannels.Remove(group.Header);
                }
                // AllItems: rows hidden by a collapsed group still carry color overrides
                foreach (ChannelOption option in group.AllItems)
                {
                    (string channelName, string runName) = DecodeSeriesKey(option.Key);
                    if (option.Color != null)
                    {
                        stripChartChannelColorOverride[(runName, channelName)] = option.Color;
                    }
                    else
                    {
                        stripChartChannelColorOverride.Remove((runName, channelName));
                    }
                }
            }
            stripChartDefaultChannelNames = stripChartSelection.Select(s => s.ChannelName).ToHashSet();
            UpdateCursorEligibleRuns();
            SaveConfig();
            RefreshCharts();
        }, xAxisOptions, stripChartXAxis, showChannelGroupControls: true);
        await Navigation.PushModalAsync(page);
    }

    private async void OnSelectTrackMapChannelsClicked(object? sender, EventArgs e)
    {
        await SelectXYChannelsAsync("Track Map Channels", trackMapSelectedRuns, trackMapXAxis, trackMapYAxis,
            trackMapRunColor, trackMapInvertedRuns, trackMapRunPenWidth, result =>
        {
            trackMapSelectedRuns.Clear();
            foreach (string runName in result.SelectedKeys)
            {
                trackMapSelectedRuns.Add(runName);
            }
            if (result.XAxis != null)
            {
                trackMapXAxis = result.XAxis;
                trackMapDrawable.XChannel = trackMapXAxis;
            }
            if (result.YAxis != null)
            {
                trackMapYAxis = result.YAxis;
                trackMapDrawable.YChannel = trackMapYAxis;
            }
            SaveConfig();
            TrackMapView.Invalidate();
        });
    }

    private async void OnSelectTractionCircleChannelsClicked(object? sender, EventArgs e)
    {
        await SelectXYChannelsAsync("Traction Circle Channels", tractionCircleSelectedRuns, tractionCircleXAxis, tractionCircleYAxis,
            tractionCircleRunColor, tractionCircleInvertedRuns, tractionCircleRunPenWidth, result =>
        {
            tractionCircleSelectedRuns.Clear();
            foreach (string runName in result.SelectedKeys)
            {
                tractionCircleSelectedRuns.Add(runName);
            }
            if (result.XAxis != null)
            {
                tractionCircleXAxis = result.XAxis;
                tractionCircleDrawable.XChannel = tractionCircleXAxis;
            }
            if (result.YAxis != null)
            {
                tractionCircleYAxis = result.YAxis;
                tractionCircleDrawable.YChannel = tractionCircleYAxis;
            }
            SaveConfig();
            TractionCircleView.Invalidate();
        });
    }

    /// <summary>
    /// Channel picker for the XY charts (Track Map, Traction Circle): lets the user pick
    /// the X and Y axis channel (defaulted to Longitude/Latitude or gX/gY), which runs to
    /// include, and per-run trace overrides (invert, pen width, color - written back into
    /// the caller's collections when Done is pressed, before onApply runs so its SaveConfig
    /// sees them). Runs aren't filtered by channel availability up front - a run missing
    /// the chosen channels simply draws nothing, so switching axes later doesn't strand a
    /// run that was fine for the previous choice.
    /// </summary>
    private async Task SelectXYChannelsAsync(
        string title,
        HashSet<string> currentRunSelection,
        string currentXAxis,
        string currentYAxis,
        Dictionary<string, Color> runColors,
        HashSet<string> invertedRuns,
        Dictionary<string, float> runPenWidths,
        Action<SeriesSelectionResult> onApply)
    {
        if (dataLogger.runData.Count == 0)
        {
            await DisplayAlertAsync(title, "No data available yet - load a log file first.", "OK");
            return;
        }

        List<string> axisOptions = GetAllChannelNames();
        List<ChannelOption> items = dataLogger.runData.Select((r, runIdx) =>
        {
            ChannelOption option = new(r.runName, r.runName, currentRunSelection.Contains(r.runName));
            // the color the trace actually draws with when no override is set, so the
            // swatch shows the run's current color instead of sitting blank
            option.AutoColor = ChartColors.ForRunIndex(runIdx);
            if (runColors.TryGetValue(r.runName, out Color? color))
            {
                option.Color = color;
            }
            option.Inverted = invertedRuns.Contains(r.runName);
            if (runPenWidths.TryGetValue(r.runName, out float penWidth))
            {
                option.PenWidth = penWidth;
            }
            return option;
        }).ToList();
        List<SeriesGroup> groups = new() { new SeriesGroup("Runs", items) };

        ChannelSelectionPage page = new(title, groups, result =>
        {
            foreach (ChannelOption option in items)
            {
                if (option.Color != null)
                {
                    runColors[option.Key] = option.Color;
                }
                else
                {
                    runColors.Remove(option.Key);
                }
                if (option.Inverted)
                {
                    invertedRuns.Add(option.Key);
                }
                else
                {
                    invertedRuns.Remove(option.Key);
                }
                runPenWidths[option.Key] = option.PenWidth;
            }
            onApply(result);
        }, axisOptions, currentXAxis, axisOptions, currentYAxis, showRunControls: true);
        await Navigation.PushModalAsync(page);
    }

    private void RefreshCharts()
    {
        StripChartView.Invalidate();
        TrackMapView.Invalidate();
        TractionCircleView.Invalidate();
        BarChartView.Invalidate();
    }

    private void OnZoomAllClicked(object? sender, EventArgs e) => ResetZoomToFull();

    /// <summary>
    /// Builds the (run, series) list the alignment wizard needs from the candidate runs:
    /// each run's currently selected Strip Chart channels, falling back to a default/first
    /// channel so there's always a trace to mark against. Runs with no data on the axis
    /// (e.g. no distance data on a distance axis) are skipped.
    /// </summary>
    private List<(RunData Run, HashSet<(string RunName, string ChannelName)> Series)> BuildAlignmentWizardRuns(
        string axisChannel, IEnumerable<RunData> candidateRuns)
    {
        bool axisIsTime = axisChannel == StripChartDrawable.TimeAxis;
        List<(RunData Run, HashSet<(string RunName, string ChannelName)> Series)> wizardRuns = new();
        foreach (RunData run in candidateRuns)
        {
            if (!axisIsTime &&
                (!run.channels.TryGetValue(axisChannel, out DataChannel? axisData) || axisData.DataPoints.Count == 0))
            {
                continue; // can't distance-align a run that has no distance data
            }
            HashSet<(string RunName, string ChannelName)> series = stripChartSelection
                .Where(s => s.RunName == run.runName && run.channels.ContainsKey(s.ChannelName))
                .ToHashSet();
            if (series.Count == 0)
            {
                string? fallback = stripChartDefaultChannelNames.FirstOrDefault(n => run.channels.ContainsKey(n))
                    ?? run.channels.Keys.FirstOrDefault(n => !NonSelectableChannels.Contains(n));
                if (fallback == null)
                {
                    continue;
                }
                series.Add((run.runName, fallback));
            }
            wizardRuns.Add((run, series));
        }
        return wizardRuns;
    }

    /// <summary>True while the start-position wizard is on screen - stops a second one
    /// (e.g. from an autoload tick) from stacking on top of it.</summary>
    private bool alignWizardOpen;

    /// <summary>Number of loaded runs already aligned to the start position (the reference
    /// run counts as aligned); runs past this index still need auto-alignment.</summary>
    private int alignedRunCount;

    /// <summary>
    /// Aligns runs after every load. The first load opens the wizard so the user marks the
    /// start position on the first run; every run loaded after that (including any others
    /// in that first load) is aligned automatically - its GPS point nearest the marked
    /// position gets the start position's time/distance, setting the run's offsets. When
    /// the Strip Chart's X axis is Time, the wizard then also steps through the new runs
    /// so the user marks each one's zero time point by hand (the GPS match aligns distance
    /// well, but the time zero is set manually); an unmoved mark keeps the automatic
    /// alignment. No start position defined (wizard cancelled)? The wizard is offered
    /// again on the next load (<paramref name="offerWizard"/> false skips the wizard
    /// steps, for timer ticks where no user action happened).
    /// </summary>
    private async Task AlignNewRunsAsync(bool offerWizard = true)
    {
        if (alignWizardOpen || alignedRunCount >= dataLogger.runData.Count)
        {
            return;
        }

        // a loaded track map is the alignment source: align new runs to its start line
        // (precise crossing) rather than the nearest-point start position, and skip the
        // manual time-axis wizard - the crossing sets time exactly
        if (dataLogger.AlignmentTrackMap != null)
        {
            List<RunData> mapRuns = dataLogger.runData.Skip(alignedRunCount).ToList();
            List<string> mapWarnings = new();
            foreach (RunData run in mapRuns)
            {
                string? warning = TrackMapAlignment.AlignRun(run, dataLogger.AlignmentTrackMap);
                if (warning != null)
                {
                    mapWarnings.Add(warning);
                    AppLogger.Log($"Align to track map: {warning}");
                }
            }
            alignedRunCount = dataLogger.runData.Count;
            // a session with complete laps opens as a lap overlay
            await AutoOverlayLapsAsync(mapRuns);
            RecomputeDeltaTime();
            RefreshCharts();
            if (mapWarnings.Count > 0)
            {
                await DisplayAlertAsync("Track Map", string.Join("\n", mapWarnings), "OK");
            }
            return;
        }

        if (dataLogger.RunStartPosition == null)
        {
            if (offerWizard)
            {
                await ShowStartPositionWizardAsync(dataLogger.runData[0], showErrors: false);
            }
            return;
        }

        List<RunData> newRuns = dataLogger.runData.Skip(alignedRunCount).ToList();
        List<string> warnings = new();
        foreach (RunData run in newRuns)
        {
            string? warning = RunAlignment.AlignToStartPosition(dataLogger, run);
            if (warning != null)
            {
                warnings.Add(warning);
                AppLogger.Log($"Align to start position: {warning}");
            }
            else
            {
                AppLogger.Log($"Aligned {run.runName} to the start position "
                    + $"(time offset {run.TimeOffset:0.000}, distance offset {run.DistanceOffset:0.00})");
            }
        }
        alignedRunCount = dataLogger.runData.Count;
        RecomputeDeltaTime();
        RefreshCharts();
        if (warnings.Count > 0)
        {
            await DisplayAlertAsync("Align Runs", string.Join("\n", warnings), "OK");
        }

        // Time X axis: mark each new run's zero time point by hand, anchored to the stored
        // start position's time - distance-axis alignment stays fully automatic
        if (offerWizard && stripChartXAxis == StripChartDrawable.TimeAxis)
        {
            List<(RunData Run, HashSet<(string RunName, string ChannelName)> Series)> wizardRuns =
                BuildAlignmentWizardRuns(stripChartXAxis, newRuns);
            if (wizardRuns.Count == 0)
            {
                return;
            }
            AlignmentWizardPage page = new(dataLogger, stripChartXAxis, wizardRuns, onFinished: () =>
            {
                // the offsets just changed, so a Delta-T built from the old offsets is stale
                RecomputeDeltaTime();
                RefreshCharts();
            }, referenceValue: dataLogger.RunStartPosition.AlignedTime);
            alignWizardOpen = true;
            page.Disappearing += (_, _) => alignWizardOpen = false;
            await Navigation.PushModalAsync(page);
        }
    }

    /// <summary>
    /// Opens the start-position wizard on the given reference run (marking on the current
    /// Strip Chart X axis). On Finish the reference run becomes the coordinate baseline:
    /// every run's Time/Distance offsets are reset, the mark becomes the stored start
    /// position (in the reference run's raw space), and every other loaded run is aligned
    /// to it automatically. Cancelling changes nothing.
    /// </summary>
    private async Task ShowStartPositionWizardAsync(RunData referenceRun, bool showErrors)
    {
        List<(RunData Run, HashSet<(string RunName, string ChannelName)> Series)> wizardRuns =
            BuildAlignmentWizardRuns(stripChartXAxis, new[] { referenceRun });
        if (wizardRuns.Count == 0)
        {
            string message = $"{referenceRun.runName} has no {stripChartXAxis} data to mark a start position on.";
            AppLogger.Log($"Start position wizard: {message}");
            if (showErrors)
            {
                await DisplayAlertAsync("Align Runs", message, "OK");
            }
            return;
        }

        AlignmentWizardPage page = new(dataLogger, stripChartXAxis, wizardRuns, onFinished: () =>
        {
            // the wizard captured the start position in display space (the reference run's
            // current offsets applied); shift it into the run's raw space so that run can
            // become the zero-offset baseline everything realigns against
            StartPosition? anchor = dataLogger.RunStartPosition;
            if (anchor != null)
            {
                anchor.AlignedTime -= referenceRun.TimeOffset;
                anchor.AlignedDistance -= referenceRun.DistanceOffset; // NaN stays NaN
                dataLogger.DistanceAlignPoint = anchor.AlignedDistance;
            }

            // reset every offset, then rebuild each non-reference run's offsets from
            // scratch against the new start position
            List<string> warnings = new();
            foreach (RunData run in dataLogger.runData)
            {
                run.TimeOffset = 0.0F;
                run.DistanceOffset = 0.0F;
            }
            foreach (RunData run in dataLogger.runData)
            {
                if (run == referenceRun)
                {
                    continue;
                }
                string? warning = RunAlignment.AlignToStartPosition(dataLogger, run);
                if (warning != null)
                {
                    warnings.Add(warning);
                    AppLogger.Log($"Align to start position: {warning}");
                }
            }
            alignedRunCount = dataLogger.runData.Count;
            // the offsets just changed, so a Delta-T built from the old offsets is stale
            RecomputeDeltaTime();
            RefreshCharts();
            if (warnings.Count > 0)
            {
                _ = DisplayAlertAsync("Align Runs", string.Join("\n", warnings), "OK");
            }
        });
        alignWizardOpen = true;
        page.Disappearing += (_, _) => alignWizardOpen = false;
        await Navigation.PushModalAsync(page);
    }

    /// <summary>
    /// Align Runs command: pick the run to align against (skipped when only one is
    /// loaded), mark the start position on it in the wizard, and on Finish all runs'
    /// offsets are reset and realigned to that position (nearest GPS point sets each
    /// other run's time/distance offsets). Also the manual redo for a cancelled or
    /// misplaced on-load alignment.
    /// </summary>
    private async void OnAlignRunsClicked(object? sender, EventArgs e)
    {
        if (dataLogger.runData.Count == 0)
        {
            await DisplayAlertAsync("Align Runs", "Load a log file first.", "OK");
            return;
        }
        if (alignWizardOpen)
        {
            return;
        }

        RunData referenceRun;
        if (dataLogger.runData.Count == 1)
        {
            referenceRun = dataLogger.runData[0];
        }
        else
        {
            string[] runNames = dataLogger.runData.Select(r => r.runName).ToArray();
            string choice = await DisplayActionSheetAsync("Align Runs - pick the reference run", "Cancel", null, runNames);
            RunData? chosen = dataLogger.runData.FirstOrDefault(r => r.runName == choice);
            if (chosen == null)
            {
                return; // cancelled
            }
            referenceRun = chosen;
        }
        await ShowStartPositionWizardAsync(referenceRun, showErrors: true);
    }

    // base run of the most recent Delta-T computation, so anything that changes the
    // alignment offsets Delta-T was built from can recompute it automatically
    private string? deltaTimeBaseRunName;

    private void RecomputeDeltaTime()
    {
        if (deltaTimeBaseRunName != null && dataLogger.runData.Any(r => r.runName == deltaTimeBaseRunName))
        {
            DeltaTime.Compute(dataLogger, deltaTimeBaseRunName);
        }
    }

    /// <summary>
    /// Computes the calculated Delta-T channel (time gained/lost versus a base run at the
    /// same distance, like the WinForms app's delta time) after asking which run is the
    /// base. The channel lands in every run with distance data - including the base run,
    /// whose flat zero trace is the reference line - and is auto-selected onto the Strip
    /// Chart in its own subgraph band.
    /// </summary>
    private async void OnDeltaTimeClicked(object? sender, EventArgs e)
    {
        if (dataLogger.runData.Count < 2)
        {
            await DisplayAlertAsync("Delta Time", "Load at least two runs to compare.", "OK");
            return;
        }
        string[] runNames = dataLogger.runData.Select(r => r.runName).ToArray();
        string choice = await DisplayActionSheetAsync("Delta Time - pick the base run", "Cancel", null, runNames);
        if (string.IsNullOrEmpty(choice) || choice == "Cancel")
        {
            return;
        }

        string? warning = DeltaTime.Compute(dataLogger, choice);
        deltaTimeBaseRunName = choice;

        // show the result immediately: select Delta-T for every run that got it, stacked
        // into its own subgraph band (seconds gained/lost shouldn't share a Y scale with
        // RPM or G-force)
        if (!stripChartChannelGraphIndex.ContainsKey(DeltaTime.ChannelName))
        {
            int nextBand = 0;
            foreach ((string RunName, string ChannelName) selected in stripChartSelection)
            {
                int band = stripChartChannelGraphIndex.TryGetValue(selected.ChannelName, out int g) ? g : 0;
                nextBand = Math.Max(nextBand, band + 1);
            }
            stripChartChannelGraphIndex[DeltaTime.ChannelName] = Math.Min(nextBand, 7);
        }
        foreach (RunData run in dataLogger.runData)
        {
            if (run.channels.ContainsKey(DeltaTime.ChannelName))
            {
                stripChartSelection.Add((run.runName, DeltaTime.ChannelName));
            }
        }
        stripChartDefaultChannelNames = stripChartSelection.Select(s => s.ChannelName).ToHashSet();
        UpdateCursorEligibleRuns();
        SaveConfig();
        RefreshCharts();

        if (warning != null)
        {
            await DisplayAlertAsync("Delta Time", warning, "OK");
        }
    }

    /// <summary>
    /// Clears any zoom window (Strip Chart X range, Track Map/Traction Circle time filter)
    /// back to auto-fitting the full data range, then forces a redraw. Reached via the
    /// Zoom All button or by pinching all the way back out.
    /// </summary>
    private void ResetZoomToFull()
    {
        stripChartDrawable.ZoomMinX = null;
        stripChartDrawable.ZoomMaxX = null;
        trackMapDrawable.TimeRangeFilter = null;
        tractionCircleDrawable.TimeRangeFilter = null;
        barChartDrawable.TimeRangeFilter = null;
        StripChartScrollBar.IsVisible = false;
        RefreshCharts();
    }

    /// <summary>
    /// Unloads the given runs (picked in the Settings dialog) and scrubs every piece of
    /// per-run state that references them - chart selections and per-run trace overrides -
    /// so nothing keeps drawing or saving a run that no longer exists. A removed run's file
    /// stays in the autoload "seen" list, so autoload won't quietly bring it back; reload
    /// it through Open Files instead.
    /// </summary>
    private void RemoveRuns(IReadOnlyList<string> runNames)
    {
        if (runNames.Count == 0)
        {
            return;
        }
        HashSet<string> names = new(runNames);
        dataLogger.runData.RemoveAll(r => names.Contains(r.runName));
        stripChartSelection.RemoveWhere(s => names.Contains(s.RunName));
        hiddenRuns.ExceptWith(names);
        trackMapSelectedRuns.RemoveWhere(names.Contains);
        tractionCircleSelectedRuns.RemoveWhere(names.Contains);
        foreach ((string RunName, string ChannelName) key in
                 stripChartChannelColorOverride.Keys.Where(k => names.Contains(k.RunName)).ToList())
        {
            stripChartChannelColorOverride.Remove(key);
        }
        foreach (string name in names)
        {
            trackMapRunColor.Remove(name);
            trackMapInvertedRuns.Remove(name);
            trackMapRunPenWidth.Remove(name);
            tractionCircleRunColor.Remove(name);
            tractionCircleInvertedRuns.Remove(name);
            tractionCircleRunPenWidth.Remove(name);
            // forget the run was ever defaulted, so reloading it starts it fresh
            selectionInitializedRuns.Remove(name);
        }

        // the survivors keep their alignment, and nothing new is pending
        alignedRunCount = dataLogger.runData.Count;
        if (dataLogger.runData.Count == 0)
        {
            // nothing left that the start position anchors - the next load defines a new one
            dataLogger.RunStartPosition = null;
            dataLogger.DistanceAlignPoint = float.NaN;
        }

        if (deltaTimeBaseRunName != null && names.Contains(deltaTimeBaseRunName))
        {
            // Delta-T's base run is gone: the surviving traces compare against a run that no
            // longer exists, so drop them rather than keep showing a stale comparison
            deltaTimeBaseRunName = null;
            foreach (RunData run in dataLogger.runData)
            {
                run.channels.Remove(DeltaTime.ChannelName);
                run.channelRanges.Remove(DeltaTime.ChannelName);
            }
            stripChartSelection.RemoveWhere(s => s.ChannelName == DeltaTime.ChannelName);
        }

        OnRunsRemovedForVideo(names);
        AppLogger.Log($"Removed run(s): {string.Join(", ", runNames)}");
        UpdateCursorEligibleRuns();
        RefreshCharts();
    }

    /// <summary>
    /// Files > Show / Hide Runs: a check per loaded run; unchecked runs are hidden from every chart
    /// (Strip Chart, Track Map, Traction Circle) without losing their channel selections. Each change
    /// applies immediately.
    /// </summary>
    /// <summary>Channels > Bar Chart: the time-in-range bar chart's channel, bars, range and units,
    /// and whether it takes the Traction Circle's pane (hiding the video if that's open there).</summary>
    private async Task OpenBarChartSetupAsync()
    {
        List<string> channels = dataLogger.runData
            .SelectMany(r => r.channels.Keys)
            .Where(n => !NonSelectableChannels.Contains(n))
            .Distinct()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        BarChartSettings current = new(barChartShown, barChartChannel, barChartBarCount, barChartRangeMin, barChartRangeMax, barChartUnits);
        await Navigation.PushModalAsync(new BarChartSetupPage(current, channels, s =>
        {
            barChartShown = s.Show;
            barChartChannel = s.Channel;
            barChartBarCount = s.BarCount;
            barChartRangeMin = s.RangeMin;
            barChartRangeMax = s.RangeMax;
            barChartUnits = s.Units;
            barChartDrawable.Channel = s.Channel;
            barChartDrawable.BarCount = s.BarCount;
            barChartDrawable.RangeMin = s.RangeMin;
            barChartDrawable.RangeMax = s.RangeMax;
            barChartDrawable.Units = s.Units;
            if (s.Show && VideoPane.IsVisible)
            {
                ShowVideoPane(false);
            }
            else
            {
                UpdateLowerPane();
            }
            SaveConfig();
            BarChartView.Invalidate();
        }));
    }

    private async Task OpenRunVisibilityAsync()
    {
        if (dataLogger.runData.Count == 0)
        {
            await DisplayAlertAsync("Show / Hide Runs", "No runs loaded - open a log first.", "OK");
            return;
        }
        RunVisibilityPage page = new(
            dataLogger.runData.Select((run, idx) => (run.runName, ChartColors.ForRunIndex(idx), !hiddenRuns.Contains(run.runName))).ToList(),
            (runName, visible) =>
            {
                if (visible)
                {
                    hiddenRuns.Remove(runName);
                }
                else
                {
                    hiddenRuns.Add(runName);
                }
                UpdateCursorEligibleRuns();
                RefreshCharts();
            });
        await Navigation.PushModalAsync(page);
    }

    /// <summary>
    /// Channel Setup page - edits the channel profiles; on save the active profile goes to the parser
    /// (for logs opened from then on) and the profiles to the config file.
    /// </summary>
    private async Task OpenChannelSetupAsync()
    {
        // channels of the loaded runs as (raw id, current name), offered by Add Channel
        List<(string RawId, string CurrentName)> known = dataLogger.runData
            .SelectMany(run => run.channels.Keys
                .Where(name => name != "Time")
                .Select(name => (run.RawChannelIds.TryGetValue(name, out string? raw) ? raw : name, name)))
            .Distinct()
            .ToList();
        ChannelSetupPage page = new(channelProfiles.Clone(), known, updated =>
        {
            channelProfiles = updated;
            parser.ChannelOverrides = channelProfiles.ActiveOverrides;
            ApplyProfileDisplaySettings();
            AppLogger.Log($"Channel setup saved: {channelProfiles.Profiles.Count} profile(s), active \"{channelProfiles.ActiveProfile}\"");
            SaveConfig();
            RefreshCharts();
        });
        await Navigation.PushModalAsync(page);
    }

    /// <summary>
    /// Applies the active channel profile's display settings - filter, Strip Chart graph, line width
    /// (into the app's own per-channel settings, saved with the config as usual) and color (into
    /// <see cref="profileChannelColors"/>). Keyed by the channel's name as the profile renames it.
    /// Settings a profile entry doesn't set are left alone. Display only - none of this reaches the
    /// hub or the log. Called when the config is loaded and when Channel Setup saves.
    /// </summary>
    private void ApplyProfileDisplaySettings()
    {
        profileChannelColors.Clear();
        foreach ((string rawId, ChannelSetup setup) in channelProfiles.ActiveOverrides)
        {
            string name = setup.Name.Length > 0 ? setup.Name : rawId;
            if (setup.FilterType == ChannelFilterType.None)
            {
                channelFilters.Remove(name);
            }
            else if (setup.FilterType != null)
            {
                channelFilters[name] = new ChannelFilterSettings(setup.FilterType.Value, setup.FilterWindow);
            }
            if (setup.GraphIndex != null)
            {
                stripChartChannelGraphIndex[name] = setup.GraphIndex.Value;
            }
            if (setup.PenWidth != null)
            {
                stripChartChannelPenWidth[name] = setup.PenWidth.Value;
            }
            if (!string.IsNullOrEmpty(setup.Color))
            {
                try
                {
                    profileChannelColors[name] = Color.Parse(setup.Color);
                }
                catch (Exception ex)
                {
                    AppLogger.Log($"Channel profile \"{channelProfiles.ActiveProfile}\": bad color \"{setup.Color}\" for {rawId}: {ex.Message}");
                }
            }
        }
    }

    private async void OnSettingsClicked(object? sender, EventArgs e)
    {
        SettingsPage page = new(
            settings.ConfigFilePath,
            settings.AutoloadFolderPath,
            ChartColors.Palette,
            stripChartDisplayMode,
            trackMapDisplayMode,
            tractionCircleDisplayMode,
            tractionCircleCursorTrailPoints,
            trackMapGridSpacing,
            trackMapGridUnit,
            stripChartShowTrackMapLines,
            stripChartTrackMapStartColor,
            stripChartTrackMapSectorColor,
            stripChartTrackMapFinishColor,
            trackMapMarkColor,
            trackMapMarkSize,
            stripChartTrackMapLineWidth,
            parser.LatGChannel,
            parser.LongGChannel,
            dataLogger.runData.Select(r => r.runName).ToList(),
            dataLogger.runData.SelectMany(r => r.channels.Keys).Distinct()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            channelFilters,
            (path, autoloadFolder, colors, stripDisplay, trackMapDisplay, tractionCircleDisplay, tractionCircleTrailPoints, gridSpacing, gridUnit, showTrackMapLines, trackMapStartColor, trackMapSectorColor, trackMapFinishColor, trackMapMark, trackMapLineWidth, updatedFilters) =>
            {
                bool autoloadFolderChanged = autoloadFolder != settings.AutoloadFolderPath;
                settings.ConfigFilePath = path;
                settings.AutoloadFolderPath = autoloadFolder;
                ChartColors.Palette = colors;
                stripChartDisplayMode = stripDisplay;
                trackMapDisplayMode = trackMapDisplay;
                tractionCircleDisplayMode = tractionCircleDisplay;
                tractionCircleCursorTrailPoints = tractionCircleTrailPoints;
                trackMapGridSpacing = gridSpacing;
                trackMapGridUnit = gridUnit;
                trackMapDrawable.GridSpacing = trackMapGridSpacing;
                trackMapDrawable.GridSpacingUnit = trackMapGridUnit;
                trackMapMarkColor = trackMapMark.Color;
                trackMapDrawable.MarkColor = trackMapMarkColor;
                trackMapMarkSize = trackMapMark.Size;
                trackMapDrawable.MarkSize = trackMapMarkSize;
                stripChartShowTrackMapLines = showTrackMapLines;
                stripChartTrackMapStartColor = trackMapStartColor;
                stripChartTrackMapSectorColor = trackMapSectorColor;
                stripChartTrackMapFinishColor = trackMapFinishColor;
                stripChartTrackMapLineWidth = trackMapLineWidth;
                stripChartDrawable.ShowTrackMapLines = stripChartShowTrackMapLines;
                stripChartDrawable.TrackMapStartColor = stripChartTrackMapStartColor;
                stripChartDrawable.TrackMapSectorColor = stripChartTrackMapSectorColor;
                stripChartDrawable.TrackMapFinishColor = stripChartTrackMapFinishColor;
                stripChartDrawable.TrackMapLineWidth = stripChartTrackMapLineWidth;
                // mutate the shared map in place - the drawables hold this same instance,
                // and their data fingerprints fold in its contents, so this triggers a
                // display-cache rebuild on the next repaint
                channelFilters.Clear();
                foreach ((string channelName, ChannelFilterSettings filterSettings) in updatedFilters)
                {
                    channelFilters[channelName] = filterSettings;
                }
                stripChartDrawable.DisplayMode = stripChartDisplayMode;
                trackMapDrawable.DisplayMode = trackMapDisplayMode;
                tractionCircleDrawable.DisplayMode = tractionCircleDisplayMode;
                tractionCircleDrawable.CursorTrailPointCount = tractionCircleCursorTrailPoints;
                SaveConfig();
                if (autoloadFolderChanged)
                {
                    StartAutoload();
                }
                RefreshCharts();
            },
            RemoveRuns,
            ExportRunsAsync,
            SetTotalGChannels,
            settings.Imagery,
            imagery =>
            {
                settings.Imagery = imagery;
                ApplyMapImagery();
            });
        await Navigation.PushModalAsync(page);
    }

    /// <summary>
    /// (Re)creates the track map's satellite tile source from the app settings - none, Esri or
    /// Google - and hooks its tile arrivals to repaint the map. Called at startup and whenever the
    /// Settings page saves.
    /// </summary>
    private void ApplyMapImagery()
    {
        MapImagerySettings imagery = settings.Imagery;
        IMapTileProvider? provider = imagery.Provider switch
        {
            MapImageryProvider.Esri => new EsriImageryProvider(imagery.EsriApiKey),
            MapImageryProvider.Google => new GoogleSatelliteProvider(imagery.GoogleApiKey),
            _ => null,
        };
        trackMapTiles?.Dispose();
        trackMapTiles = provider == null ? null : new MapTileCache(provider, MapTileCache.DefaultCacheRoot);
        if (trackMapTiles != null)
        {
            trackMapTiles.TileLoaded += OnMapTileLoaded;
        }
        trackMapDrawable.Imagery = trackMapTiles;
        trackMapDrawable.ImageryDarken = imagery.DarkenPercent / 100f;
        // a 256-pixel tile drawn over 256 / density units lands one-to-one on physical pixels
        double density = DeviceDisplay.Current.MainDisplayInfo.Density;
        trackMapDrawable.ImageryTileSize = WebMercator.TileSize / (float)Math.Max(1.0, density);
        TrackMapView.Invalidate();
    }

    /// <summary>Tiles arrive on worker threads, often several at once - one repaint per burst.</summary>
    private void OnMapTileLoaded()
    {
        if (Interlocked.Exchange(ref mapTileRepaintQueued, 1) == 1)
        {
            return;
        }
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Interlocked.Exchange(ref mapTileRepaintQueued, 0);
            TrackMapView.Invalidate();
        });
    }

    /// <summary>
    /// Applies the Settings page's Total G source channels; on a change, recalculates TotalG for
    /// every loaded run. Called just before the page's onSave, whose SaveConfig persists them.
    /// </summary>
    private void SetTotalGChannels(string latG, string longG)
    {
        if (latG == parser.LatGChannel && longG == parser.LongGChannel)
        {
            return;
        }
        parser.LatGChannel = latG;
        parser.LongGChannel = longG;
        foreach (RunData run in dataLogger.runData)
        {
            parser.AddTotalGChannel(run);
        }
        AppLogger.Log($"Total G channels set to lateral '{latG}', longitudinal '{longG}'");
    }

    /// <summary>
    /// Writes each named run to a delimited file (CSV/TSV) alongside its source log file, using
    /// the same base name with the new extension. Returns a summary of what was written and any
    /// failures, for the Settings page to show. Called from the Settings dialog's Export button.
    /// </summary>
    private async Task<string> ExportRunsAsync(IReadOnlyList<string> runNames, DelimitedFormat format)
    {
        List<string> written = new();
        List<string> failed = new();
        foreach (string runName in runNames)
        {
            RunData? run = dataLogger.runData.FirstOrDefault(r => r.runName == runName);
            if (run == null)
            {
                failed.Add($"{runName}: run not loaded");
                continue;
            }
            try
            {
                string outputPath = LogFileExporter.OutputPath(run, format);
                string text = LogFileExporter.BuildText(run, format);
                await File.WriteAllTextAsync(outputPath, text);
                AppLogger.Log($"Exported run '{runName}' to {outputPath}");
                written.Add(outputPath);
            }
            catch (Exception ex)
            {
                AppLogger.Log($"Export of run '{runName}' failed: {ex.Message}");
                failed.Add($"{runName}: {ex.Message}");
            }
        }

        List<string> parts = new();
        if (written.Count > 0)
        {
            parts.Add($"Exported {written.Count} file(s):\n{string.Join("\n", written)}");
        }
        if (failed.Count > 0)
        {
            parts.Add($"Failed {failed.Count}:\n{string.Join("\n", failed)}");
        }
        return parts.Count > 0 ? string.Join("\n\n", parts) : "Nothing was exported.";
    }

    private async void OnAboutClicked(object? sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new AboutPage());
    }

    /// <summary>
    /// Combined "Track Map" menu button. The iPad menu bar is too narrow to fit Track Walk,
    /// Track Map from Run, and Load Track Map as separate buttons, so they live under one
    /// button and are presented as an action sheet that dispatches to the existing handlers.
    /// </summary>
    private async void OnTrackMapMenuClicked(object? sender, EventArgs e)
    {
        const string trackWalk = "Track Walk";
        const string mapFromRun = "Track Map from Run";
        const string editMap = "Open/Edit Track Map";
        const string loadMap = "Load Track Map";

        string choice = await DisplayActionSheetAsync("Track Map", "Cancel", null, trackWalk, mapFromRun, editMap, loadMap);

        switch (choice)
        {
            case trackWalk:
                OnTrackWalkClicked(sender, e);
                break;
            case mapFromRun:
                OnTrackMapFromRunClicked(sender, e);
                break;
            case editMap:
                OnEditTrackMapClicked(sender, e);
                break;
            case loadMap:
                OnLoadTrackMapClicked(sender, e);
                break;
        }
    }

    /// <summary>
    /// Opens an existing .ytm in the track-map editor so its start/finish/sector lines, notes,
    /// and marks can be changed and saved. Recording is enabled, so on a GPS device you can also
    /// add lines/marks at your current position (or by tapping the trail) - see
    /// <see cref="TrackWalkPage"/>. Distinct from "Load Track Map", which applies a map for
    /// alignment/overlay rather than editing it.
    /// </summary>
    private async void OnEditTrackMapClicked(object? sender, EventArgs e)
    {
        string? path;
        try
        {
            path = await TrackMapFilePicker.PickOpenAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"OnEditTrackMapClicked: picker failed: {ex.Message}");
            await DisplayAlertAsync("Edit Track Map", ex.Message, "OK");
            return;
        }
        if (path == null)
        {
            return;
        }

        TrackMap map;
        try
        {
            map = TrackMapFile.Read(path);
        }
        catch (Exception ex)
        {
            AppLogger.Log($"OnEditTrackMapClicked: read failed: {ex.Message}");
            await DisplayAlertAsync("Edit Track Map", $"Couldn't read the track map: {ex.Message}", "OK");
            return;
        }

        AppLogger.Log($"Editing track map '{map.Name}' from {path} ({map.Lines.Count} lines, {map.Notes.Count} notes, {map.Marks.Count} marks)");
        await Navigation.PushModalAsync(new TrackWalkPage(map, allowRecording: true) { MarkColor = trackMapMarkColor, MarkSize = trackMapMarkSize });
    }

    /// <summary>Opens the track-walk capture page (records GPS into a .ytm track map). Only
    /// useful on a device with a GPS receiver; the saved map is imported for analysis anywhere.</summary>
    private async void OnTrackWalkClicked(object? sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new TrackWalkPage { MarkColor = trackMapMarkColor, MarkSize = trackMapMarkSize });
    }

    /// <summary>
    /// Builds a track map from a loaded run's recorded GPS and opens the editor (recording
    /// disabled) so the user can place start/finish/sector lines and notes on that trail and
    /// save a .ytm - authoring a map from an existing log rather than a live track walk.
    /// </summary>
    private async void OnTrackMapFromRunClicked(object? sender, EventArgs e)
    {
        List<RunData> gpsRuns = dataLogger.runData.Where(TrackMapBuilder.HasGps).ToList();
        if (gpsRuns.Count == 0)
        {
            await DisplayAlertAsync("Track Map from Run",
                "Load a log file with GPS data first.", "OK");
            return;
        }

        RunData run;
        if (gpsRuns.Count == 1)
        {
            run = gpsRuns[0];
        }
        else
        {
            string[] runNames = gpsRuns.Select(r => r.runName).ToArray();
            string choice = await DisplayActionSheetAsync("Track Map from Run - pick a run", "Cancel", null, runNames);
            RunData? chosen = gpsRuns.FirstOrDefault(r => r.runName == choice);
            if (chosen == null)
            {
                return; // cancelled
            }
            run = chosen;
        }

        TrackMap seed = TrackMapBuilder.FromRun(run);
        await Navigation.PushModalAsync(new TrackWalkPage(seed, allowRecording: false) { MarkColor = trackMapMarkColor, MarkSize = trackMapMarkSize });
    }

    /// <summary>
    /// Imports a .ytm track map, makes it the active alignment source, and aligns every loaded
    /// run to its start line (precise crossing) - superseding the nearest-point start position.
    /// The map's lines/notes overlay the Track Map chart, and a base-run Delta-T recomputes on
    /// the new offsets. Works on any device: it reads the map against runs' existing GPS data.
    /// </summary>
    private async void OnLoadTrackMapClicked(object? sender, EventArgs e)
    {
        string? path;
        try
        {
            path = await TrackMapFilePicker.PickOpenAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"OnLoadTrackMapClicked: picker failed: {ex.Message}");
            await DisplayAlertAsync("Load Track Map", ex.Message, "OK");
            return;
        }
        if (path == null)
        {
            return;
        }
        await LoadTrackMapAsync(path, quietIfNoRuns: false);
    }

    /// <summary>Reads a .ytm and makes it the active track map (see
    /// <see cref="OnLoadTrackMapClicked"/>). With <paramref name="quietIfNoRuns"/> the
    /// "runs you open now will align" note is skipped - the multi-file Open loads the runs
    /// right after. Returns false if the file couldn't be read.</summary>
    private async Task<bool> LoadTrackMapAsync(string path, bool quietIfNoRuns)
    {
        TrackMap map;
        try
        {
            map = TrackMapFile.Read(path);
        }
        catch (Exception ex)
        {
            AppLogger.Log($"LoadTrackMapAsync: read failed: {ex.Message}");
            await DisplayAlertAsync("Load Track Map", $"Couldn't read the track map: {ex.Message}", "OK");
            return false;
        }

        trackMapDrawable.OverlayMap = map;
        AppLogger.Log($"Loaded track map '{map.Name}' from {path} ({map.Lines.Count} lines, {map.Notes.Count} notes)");

        if (dataLogger.runData.Count == 0)
        {
            // no runs yet: the map still becomes the active source, so runs loaded next align to it
            dataLogger.AlignmentTrackMap = map;
            RefreshCharts();
            if (!quietIfNoRuns)
            {
                await DisplayAlertAsync("Load Track Map",
                    $"Loaded '{map.Name}'. Runs you open now will align to its start line.", "OK");
            }
            return true;
        }

        // laps cut against an earlier map go; they're rebuilt against this one below (and a run
        // with no complete lap of it is shown whole again)
        List<RunData> staleLaps = dataLogger.runData.Where(r => r.LapSourceRunName != null).ToList();
        if (staleLaps.Count > 0)
        {
            RemoveRuns(staleLaps.Select(r => r.runName).ToList());
            hiddenRuns.ExceptWith(staleLaps.Select(r => r.LapSourceRunName!));
        }
        List<RunData> fileRuns = dataLogger.runData.ToList();

        string? warning = TrackMapAlignment.ApplyToAllRuns(dataLogger, map);
        alignedRunCount = dataLogger.runData.Count;
        // sessions with complete laps switch to a lap overlay
        int overlaid = await AutoOverlayLapsAsync(fileRuns);
        if (staleLaps.Count > 0 && overlaid == 0)
        {
            UpdateCursorEligibleRuns();
            ResetZoomToFull();
        }
        RecomputeDeltaTime();
        RefreshCharts();
        string message = warning ?? $"Aligned {fileRuns.Count} run(s) to '{map.Name}'.";
        if (overlaid > 0)
        {
            message += $"\n\nShowing the laps of {overlaid} run(s) overlaid - Time > Remove Lap Overlay shows the whole run.";
        }
        await DisplayAlertAsync("Load Track Map", message, "OK");
        return true;
    }

    /// <summary>Shows the lap/sector timing of every loaded run against the active track map.</summary>
    private async void OnTrackTimingClicked(object? sender, EventArgs e)
    {
        TrackMap? map = dataLogger.AlignmentTrackMap;
        if (map == null)
        {
            await DisplayAlertAsync("Lap/Sector Times", "Load a track map first (Files > Open, or Files > Track Map > Load Track Map).", "OK");
            return;
        }
        if (dataLogger.runData.Count == 0)
        {
            await DisplayAlertAsync("Lap/Sector Times", "Load a log file first.", "OK");
            return;
        }
        await Navigation.PushModalAsync(new TrackTimingPage(dataLogger, map));
    }

    /// <summary>Parses a hex color attribute, returning <paramref name="fallback"/> when it's
    /// absent or malformed.</summary>
    private static Color ParseColorAttr(XElement element, string attributeName, Color fallback)
    {
        string? hex = (string?)element.Attribute(attributeName);
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }
        try
        {
            return Color.FromArgb(hex);
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Bad {attributeName} '{hex}': {ex.Message}");
            return fallback;
        }
    }

    /// <summary>
    /// Loads the config file (colors, remembered Strip Chart channel names, XY chart axis
    /// choices) if the ini-remembered path exists. Called once at startup, before the
    /// drawables are created, so their initial X/Y axis fields already reflect it.
    /// </summary>
    private void LoadConfigIfPresent()
    {
        if (!File.Exists(settings.ConfigFilePath))
        {
            return;
        }
        try
        {
            XDocument doc = XDocument.Load(settings.ConfigFilePath);
            XElement? root = doc.Element("Config");
            if (root == null)
            {
                return;
            }

            List<Color> colors = root.Element("AutoColors")?.Elements("Color")
                .Select(el => Color.Parse(el.Value))
                .ToList() ?? new List<Color>();
            if (colors.Count > 0)
            {
                ChartColors.Palette = colors.ToArray();
            }

            channelFilters.Clear();
            foreach (XElement filterElement in root.Element("ChannelFilters")?.Elements("Filter") ?? Enumerable.Empty<XElement>())
            {
                string? name = (string?)filterElement.Attribute("Name");
                if (!string.IsNullOrEmpty(name) &&
                    Enum.TryParse((string?)filterElement.Attribute("Type"), out ChannelFilterType filterType) &&
                    filterType != ChannelFilterType.None &&
                    int.TryParse((string?)filterElement.Attribute("Window"), out int filterWindow) && filterWindow >= 3)
                {
                    channelFilters[name] = new ChannelFilterSettings(filterType, filterWindow);
                }
            }

            channelProfiles = ChannelProfiles.FromXml(root.Element("ChannelProfiles"));
            parser.ChannelOverrides = channelProfiles.ActiveOverrides;

            XElement? stripChart = root.Element("StripChart");
            if (stripChart != null)
            {
                stripChartXAxis = (string?)stripChart.Attribute("XAxis") ?? stripChartXAxis;
                if (Enum.TryParse((string?)stripChart.Attribute("DisplayMode"), out ChartDisplayMode stripDisplayMode))
                {
                    stripChartDisplayMode = stripDisplayMode;
                }
                if (bool.TryParse((string?)stripChart.Attribute("TrackMapLines"), out bool showTrackMapLines))
                {
                    stripChartShowTrackMapLines = showTrackMapLines;
                }
                stripChartTrackMapStartColor = ParseColorAttr(stripChart, "TrackMapStartColor", stripChartTrackMapStartColor);
                stripChartTrackMapSectorColor = ParseColorAttr(stripChart, "TrackMapSectorColor", stripChartTrackMapSectorColor);
                stripChartTrackMapFinishColor = ParseColorAttr(stripChart, "TrackMapFinishColor", stripChartTrackMapFinishColor);
                if (float.TryParse((string?)stripChart.Attribute("TrackMapLineWidth"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float trackMapLineWidth) && trackMapLineWidth > 0)
                {
                    stripChartTrackMapLineWidth = trackMapLineWidth;
                }
                List<string> channelNames = stripChart.Elements("Channel")
                    .Select(el => (string?)el.Attribute("Name"))
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Select(n => n!)
                    .ToList();
                if (channelNames.Count > 0)
                {
                    stripChartDefaultChannelNames = channelNames.ToHashSet();
                }

                stripChartChannelGraphIndex.Clear();
                stripChartChannelColorOverride.Clear();
                stripChartInvertedChannels.Clear();
                stripChartChannelPenWidth.Clear();
                stripChartExpandedChannels.Clear();
                foreach (XElement channelElement in stripChart.Elements("Channel"))
                {
                    string? name = (string?)channelElement.Attribute("Name");
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }
                    if (int.TryParse((string?)channelElement.Attribute("Graph"), out int graphIndex))
                    {
                        stripChartChannelGraphIndex[name] = graphIndex;
                    }
                    if (bool.TryParse((string?)channelElement.Attribute("Invert"), out bool inverted) && inverted)
                    {
                        stripChartInvertedChannels.Add(name);
                    }
                    if (float.TryParse((string?)channelElement.Attribute("PenWidth"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float penWidth))
                    {
                        stripChartChannelPenWidth[name] = penWidth;
                    }
                    if (bool.TryParse((string?)channelElement.Attribute("Expanded"), out bool expanded) && expanded)
                    {
                        stripChartExpandedChannels.Add(name);
                    }
                    foreach (XElement runColorElement in channelElement.Elements("RunColor"))
                    {
                        string? runName = (string?)runColorElement.Attribute("Name");
                        string? colorHex = (string?)runColorElement.Attribute("Color");
                        if (!string.IsNullOrEmpty(runName) && !string.IsNullOrEmpty(colorHex))
                        {
                            stripChartChannelColorOverride[(runName, name)] = Color.Parse(colorHex);
                        }
                    }
                }
            }

            XElement? trackMap = root.Element("TrackMap");
            if (trackMap != null)
            {
                trackMapXAxis = (string?)trackMap.Attribute("XAxis") ?? trackMapXAxis;
                trackMapYAxis = (string?)trackMap.Attribute("YAxis") ?? trackMapYAxis;
                if (Enum.TryParse((string?)trackMap.Attribute("DisplayMode"), out ChartDisplayMode trackMapDisplay))
                {
                    trackMapDisplayMode = trackMapDisplay;
                }
                if (float.TryParse((string?)trackMap.Attribute("GridSpacing"), out float gridSpacing) && gridSpacing >= 0)
                {
                    trackMapGridSpacing = gridSpacing;
                }
                if (Enum.TryParse((string?)trackMap.Attribute("GridUnit"), out GridSpacingUnit gridUnit))
                {
                    trackMapGridUnit = gridUnit;
                }
                // field only - this runs before the drawables exist; the constructor applies it
                trackMapMarkColor = ParseColorAttr(trackMap, "MarkColor", trackMapMarkColor);
                if (float.TryParse((string?)trackMap.Attribute("MarkSize"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float markSize) && markSize > 0)
                {
                    trackMapMarkSize = markSize;
                }
                LoadRunSettings(trackMap, trackMapRunColor, trackMapInvertedRuns, trackMapRunPenWidth);
            }

            XElement? tractionCircle = root.Element("TractionCircle");
            if (tractionCircle != null)
            {
                tractionCircleXAxis = (string?)tractionCircle.Attribute("XAxis") ?? tractionCircleXAxis;
                tractionCircleYAxis = (string?)tractionCircle.Attribute("YAxis") ?? tractionCircleYAxis;
                if (Enum.TryParse((string?)tractionCircle.Attribute("DisplayMode"), out ChartDisplayMode tractionCircleDisplay))
                {
                    tractionCircleDisplayMode = tractionCircleDisplay;
                }
                if (int.TryParse((string?)tractionCircle.Attribute("CursorTrailPoints"), out int trailPoints) && trailPoints > 0)
                {
                    tractionCircleCursorTrailPoints = trailPoints;
                }
                LoadRunSettings(tractionCircle, tractionCircleRunColor, tractionCircleInvertedRuns, tractionCircleRunPenWidth);
            }

            // fields only - this runs before the drawables exist; the constructor applies them
            XElement? barChart = root.Element("BarChart");
            if (barChart != null)
            {
                barChartShown = (bool?)barChart.Attribute("Show") ?? false;
                barChartChannel = (string?)barChart.Attribute("Channel") ?? "";
                if (int.TryParse((string?)barChart.Attribute("Bars"), out int bars) && bars >= 1 && bars <= BarChartSetupPage.MaxBars)
                {
                    barChartBarCount = bars;
                }
                float? Number(string name) =>
                    float.TryParse((string?)barChart.Attribute(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value) ? value : null;
                (float? rangeMin, float? rangeMax) = (Number("Min"), Number("Max"));
                if (rangeMin.HasValue && rangeMax.HasValue && rangeMax > rangeMin)
                {
                    barChartRangeMin = rangeMin;
                    barChartRangeMax = rangeMax;
                }
                if (Enum.TryParse((string?)barChart.Attribute("Units"), out BarChartUnits units))
                {
                    barChartUnits = units;
                }
            }

            XElement? totalG = root.Element("TotalG");
            if (totalG != null)
            {
                string? latG = (string?)totalG.Attribute("LatG");
                string? longG = (string?)totalG.Attribute("LongG");
                if (!string.IsNullOrWhiteSpace(latG))
                {
                    parser.LatGChannel = latG;
                }
                if (!string.IsNullOrWhiteSpace(longG))
                {
                    parser.LongGChannel = longG;
                }
            }

            LoadVideoConfig(root);

            // last, so the active profile's display settings win over the per-channel ones read above
            ApplyProfileDisplaySettings();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Failed to load config {settings.ConfigFilePath}: {ex.Message}");
        }
    }

    /// <summary>
    /// Saves colors, remembered Strip Chart channel names, and XY chart axis choices to the
    /// config file, and updates the ini file to point at it. Called whenever a channel/axis
    /// picker or the Settings page is applied.
    /// </summary>
    private void SaveConfig()
    {
        try
        {
            HashSet<string> channelNames = stripChartSelection.Select(s => s.ChannelName).Distinct().ToHashSet();
            if (channelNames.Count == 0)
            {
                channelNames = stripChartDefaultChannelNames;
            }

            XDocument doc = new(
                new XDeclaration("1.0", "utf-8", "yes"),
                new XElement("Config",
                    new XElement("AutoColors", ChartColors.Palette.Select(c => new XElement("Color", c.ToHex()))),
                    new XElement("ChannelFilters", channelFilters.OrderBy(kv => kv.Key).Select(kv =>
                        new XElement("Filter",
                            new XAttribute("Name", kv.Key),
                            new XAttribute("Type", kv.Value.Type.ToString()),
                            new XAttribute("Window", kv.Value.WindowSize)))),
                    channelProfiles.ToXml(),
                    new XElement("StripChart",
                        new XAttribute("XAxis", stripChartXAxis),
                        new XAttribute("DisplayMode", stripChartDisplayMode.ToString()),
                        new XAttribute("TrackMapLines", stripChartShowTrackMapLines),
                        new XAttribute("TrackMapStartColor", stripChartTrackMapStartColor.ToHex()),
                        new XAttribute("TrackMapSectorColor", stripChartTrackMapSectorColor.ToHex()),
                        new XAttribute("TrackMapFinishColor", stripChartTrackMapFinishColor.ToHex()),
                        new XAttribute("TrackMapLineWidth", stripChartTrackMapLineWidth),
                        channelNames.Select(n => new XElement("Channel",
                            new XAttribute("Name", n),
                            new XAttribute("Graph", stripChartChannelGraphIndex.TryGetValue(n, out int g) ? g : 0),
                            new XAttribute("Invert", stripChartInvertedChannels.Contains(n)),
                            new XAttribute("PenWidth", stripChartChannelPenWidth.TryGetValue(n, out float w) ? w : StripChartDrawable.DefaultPenWidth),
                            new XAttribute("Expanded", stripChartExpandedChannels.Contains(n)),
                            stripChartChannelColorOverride
                                .Where(kv => kv.Key.ChannelName == n)
                                .Select(kv => new XElement("RunColor",
                                    new XAttribute("Name", kv.Key.RunName),
                                    new XAttribute("Color", kv.Value.ToHex())))))),
                    new XElement("TrackMap",
                        new XAttribute("XAxis", trackMapXAxis),
                        new XAttribute("YAxis", trackMapYAxis),
                        new XAttribute("DisplayMode", trackMapDisplayMode.ToString()),
                        new XAttribute("GridSpacing", trackMapGridSpacing),
                        new XAttribute("GridUnit", trackMapGridUnit.ToString()),
                        new XAttribute("MarkColor", trackMapMarkColor.ToHex()),
                        new XAttribute("MarkSize", trackMapMarkSize),
                        BuildRunSettingElements(trackMapRunColor, trackMapInvertedRuns, trackMapRunPenWidth)),
                    new XElement("TractionCircle",
                        new XAttribute("XAxis", tractionCircleXAxis),
                        new XAttribute("YAxis", tractionCircleYAxis),
                        new XAttribute("DisplayMode", tractionCircleDisplayMode.ToString()),
                        new XAttribute("CursorTrailPoints", tractionCircleCursorTrailPoints),
                        BuildRunSettingElements(tractionCircleRunColor, tractionCircleInvertedRuns, tractionCircleRunPenWidth)),
                    new XElement("BarChart",
                        new XAttribute("Show", barChartShown),
                        new XAttribute("Channel", barChartChannel),
                        new XAttribute("Bars", barChartBarCount),
                        barChartRangeMin.HasValue ? new XAttribute("Min", barChartRangeMin.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
                        barChartRangeMax.HasValue ? new XAttribute("Max", barChartRangeMax.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
                        new XAttribute("Units", barChartUnits.ToString())),
                    new XElement("TotalG",
                        new XAttribute("LatG", parser.LatGChannel),
                        new XAttribute("LongG", parser.LongGChannel)),
                    BuildVideoConfigElement()));

            string? dir = Path.GetDirectoryName(settings.ConfigFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            doc.Save(settings.ConfigFilePath);
            settings.Save();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Failed to save config {settings.ConfigFilePath}: {ex.Message}");
        }
    }

    /// <summary>
    /// One config Run element per run that has any non-default trace override (color,
    /// invert, or pen width) on an XY chart - runs with all defaults aren't saved, since
    /// absent means default on load.
    /// </summary>
    private static IEnumerable<XElement> BuildRunSettingElements(
        Dictionary<string, Color> runColors, HashSet<string> invertedRuns, Dictionary<string, float> runPenWidths)
    {
        SortedSet<string> names = new(runColors.Keys);
        names.UnionWith(invertedRuns);
        foreach ((string name, float width) in runPenWidths)
        {
            if (width != StripChartDrawable.DefaultPenWidth)
            {
                names.Add(name);
            }
        }
        foreach (string name in names)
        {
            XElement element = new("Run", new XAttribute("Name", name));
            if (runColors.TryGetValue(name, out Color? color))
            {
                element.Add(new XAttribute("Color", color.ToHex()));
            }
            element.Add(new XAttribute("Invert", invertedRuns.Contains(name)));
            element.Add(new XAttribute("PenWidth",
                runPenWidths.TryGetValue(name, out float width) ? width : StripChartDrawable.DefaultPenWidth));
            yield return element;
        }
    }

    private static void LoadRunSettings(
        XElement chartElement, Dictionary<string, Color> runColors, HashSet<string> invertedRuns, Dictionary<string, float> runPenWidths)
    {
        runColors.Clear();
        invertedRuns.Clear();
        runPenWidths.Clear();
        foreach (XElement runElement in chartElement.Elements("Run"))
        {
            string? name = (string?)runElement.Attribute("Name");
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }
            string? colorHex = (string?)runElement.Attribute("Color");
            if (!string.IsNullOrEmpty(colorHex))
            {
                runColors[name] = Color.Parse(colorHex);
            }
            if (bool.TryParse((string?)runElement.Attribute("Invert"), out bool inverted) && inverted)
            {
                invertedRuns.Add(name);
            }
            if (float.TryParse((string?)runElement.Attribute("PenWidth"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float penWidth))
            {
                runPenWidths[name] = penWidth;
            }
        }
    }
}

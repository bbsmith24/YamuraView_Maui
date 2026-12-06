using YamuraView.Core;

namespace YamuraView;

/// <summary>
/// Settings &gt; Video Playback Check: which common action-camera recording modes this device
/// can decode, per codec, plus the decoders it found. On Android the table is a real yes/no per
/// mode; elsewhere it shows which codecs have a decoder (see VideoDecodeCapabilities).
/// </summary>
public sealed class VideoPlaybackCheckPage : ContentPage
{
    static readonly VideoCodec[] Codecs = { VideoCodec.H264, VideoCodec.Hevc };

    public VideoPlaybackCheckPage()
    {
        Title = "Video Playback Check";

        VerticalStackLayout layout = new() { Spacing = 10 };
        layout.Children.Add(new Label { Text = "Video Playback Check", FontSize = 18, FontAttributes = FontAttributes.Bold });
        layout.Children.Add(new Label { Text = VideoDecodeCapabilities.PlatformNote, FontSize = 13 });

        IReadOnlyList<DecoderInfo> decoders = VideoDecodeCapabilities.Decoders();
        layout.Children.Add(new Label { Text = Summary(decoders), FontSize = 14, FontAttributes = FontAttributes.Bold });
        layout.Children.Add(Sideways(ModeTable()));
        layout.Children.Add(new Label
        {
            FontSize = 12,
            Text = "✓ plays (hardware decoder)   slow = software decoder only, likely to stutter   " +
                   "✗ can't decode   ? decoder present, size limits not reported",
        });
        layout.Children.Add(new Label
        {
            FontSize = 13,
            Text = "If your camera's mode isn't supported: GoPro cameras save a low-resolution copy of " +
                   "each clip (same name, .LRV extension) that YamuraView can open, or record at a lower " +
                   "resolution, or convert clips before copying them to this device.",
        });

        layout.Children.Add(new Label { Text = "Decoders found", FontSize = 15, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0) });
        layout.Children.Add(Sideways(DecoderTable(decoders)));

        Button close = new() { Text = "Close", WidthRequest = 100, HorizontalOptions = LayoutOptions.End };
        close.Clicked += async (_, _) => await Navigation.PopModalAsync();

        Grid page = new()
        {
            Padding = 16,
            RowSpacing = 10,
            MaximumWidthRequest = 800,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            },
        };
        // vertical only, so the explanatory text wraps to the page width; the tables, which
        // can be wider than a phone screen, scroll sideways on their own (Sideways)
        page.Add(new ScrollView { Orientation = ScrollOrientation.Vertical, Content = layout }, 0, 0);
        page.Add(close, 0, 1);
        Content = page;
    }

    static ScrollView Sideways(View table) => new()
    {
        Orientation = ScrollOrientation.Horizontal,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Default,
        Content = table,
    };

    static string Summary(IReadOnlyList<DecoderInfo> decoders)
    {
        if (decoders.Count == 0)
        {
            return "No H.264 or HEVC video decoders were found.";
        }
        List<string> parts = new();
        foreach (VideoCodec codec in Codecs)
        {
            string name = codec == VideoCodec.Hevc ? "HEVC" : "H.264";
            if (!decoders.Any(d => d.Codec == codec))
            {
                parts.Add($"{name}: no decoder");
                continue;
            }
            if (!VideoDecodeCapabilities.SizesKnown)
            {
                parts.Add($"{name}: decoder installed");
                continue;
            }
            string? best = VideoDecodeCapabilities.BestMode(codec);
            parts.Add(best == null ? $"{name}: none of these modes" : $"{name}: up to {best}");
        }
        return "This device plays " + string.Join(";  ", parts);
    }

    static Grid ModeTable()
    {
        Grid grid = new() { ColumnSpacing = 24, RowSpacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.Add(Cell("Mode", bold: true), 0, 0);
        grid.Add(Cell("Size", bold: true), 1, 0);
        grid.Add(Cell("H.264", bold: true, center: true), 2, 0);
        grid.Add(Cell("HEVC", bold: true, center: true), 3, 0);
        int row = 1;
        foreach (VideoMode mode in VideoDecodeCapabilities.CommonModes)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            grid.Add(Cell(mode.Name), 0, row);
            grid.Add(Cell($"{mode.Width}x{mode.Height}"), 1, row);
            for (int c = 0; c < Codecs.Length; c++)
            {
                DecodeSupport support = VideoDecodeCapabilities.Check(Codecs[c], mode.Width, mode.Height, mode.FrameRate);
                grid.Add(SupportCell(support), 2 + c, row);
            }
            row++;
        }
        return grid;
    }

    static View DecoderTable(IReadOnlyList<DecoderInfo> decoders)
    {
        if (decoders.Count == 0)
        {
            return Cell("(none)");
        }
        bool sizes = decoders.Any(d => d.MaxWidth > 0);
        Grid grid = new() { ColumnSpacing = 20, RowSpacing = 2 };
        string[] headers = sizes ? new[] { "Decoder", "Codec", "Type", "Max size" } : new[] { "Decoder", "Codec" };
        foreach (string _ in headers)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < headers.Length; c++)
        {
            grid.Add(Cell(headers[c], bold: true), c, 0);
        }
        int row = 1;
        foreach (DecoderInfo decoder in decoders.OrderBy(d => d.Codec).ThenBy(d => !d.Hardware).ThenBy(d => d.Name))
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            grid.Add(Cell(decoder.Name), 0, row);
            grid.Add(Cell(decoder.Codec == VideoCodec.Hevc ? "HEVC" : "H.264"), 1, row);
            if (sizes)
            {
                grid.Add(Cell(decoder.Hardware ? "hardware" : "software"), 2, row);
                grid.Add(Cell(decoder.MaxWidth > 0 ? $"{decoder.MaxWidth}x{decoder.MaxHeight}" : "-"), 3, row);
            }
            row++;
        }
        return grid;
    }

    static Label SupportCell(DecodeSupport support) => support switch
    {
        DecodeSupport.Yes => Cell("✓", center: true, color: Colors.LimeGreen),
        DecodeSupport.Software => Cell("slow", center: true, color: Colors.Orange),
        DecodeSupport.No => Cell("✗", center: true, color: Colors.OrangeRed),
        _ => Cell("?", center: true),
    };

    static Label Cell(string text, bool bold = false, bool center = false, Color? color = null)
    {
        Label label = new()
        {
            Text = text,
            FontSize = 13,
            FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            HorizontalTextAlignment = center ? TextAlignment.Center : TextAlignment.Start,
        };
        if (color != null)
        {
            label.TextColor = color;
        }
        return label;
    }
}

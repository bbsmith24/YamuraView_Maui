using System.Globalization;
using YamuraView.Core;

namespace YamuraView;

/// <summary>
/// File Info (Files menu): for each loaded run, the log file it came from, its size and length,
/// how many channels are live (have data that changes), and per channel the sample count, the
/// average sample rate and the value range. Constant channels are shown greyed.
/// </summary>
public sealed class FileInfoPage : ContentPage
{
    static readonly string[] Columns = { "Channel", "Raw id", "Samples", "Rate (Hz)", "Min", "Max" };

    public FileInfoPage(IEnumerable<RunData> runs)
    {
        Title = "File Info";

        VerticalStackLayout runLayout = new() { Spacing = 22 };
        List<RunFileInfo> infos = runs.Select(RunFileInfo.From).ToList();
        if (infos.Count == 0)
        {
            runLayout.Children.Add(new Label { Text = "No logs are open.", FontSize = 14 });
        }
        foreach (RunFileInfo info in infos)
        {
            runLayout.Children.Add(RunView(info));
        }

        Button close = new() { Text = "Close", WidthRequest = 100, HorizontalOptions = LayoutOptions.End };
        close.Clicked += async (_, _) => await Navigation.PopModalAsync();

        Content = new Grid
        {
            Padding = 16,
            RowSpacing = 10,
            MaximumWidthRequest = 900,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            },
            Children =
            {
                new ScrollView
                {
                    Orientation = ScrollOrientation.Both,
                    Content = runLayout,
                },
                InRow(1, close),
            },
        };
    }

    static View InRow(int row, View view)
    {
        Grid.SetRow(view, row);
        return view;
    }

    static View RunView(RunFileInfo info)
    {
        VerticalStackLayout layout = new() { Spacing = 4 };
        layout.Children.Add(new Label { Text = info.RunName, FontSize = 17, FontAttributes = FontAttributes.Bold });
        if (!string.IsNullOrEmpty(info.FilePath))
        {
            layout.Children.Add(new Label { Text = info.FilePath, FontSize = 12, LineBreakMode = LineBreakMode.MiddleTruncation });
        }
        layout.Children.Add(new Label
        {
            FontSize = 13,
            Text = $"Size {RunFileInfo.FormatSize(info.FileSizeBytes)}   " +
                   $"Length {RunFileInfo.FormatDuration(info.Duration)}   " +
                   $"Channels {info.LiveChannels} live of {info.Channels.Count}   " +
                   $"Samples {info.TotalSamples.ToString("N0", CultureInfo.CurrentCulture)}",
        });
        if (info.ClocksDisagree)
        {
            layout.Children.Add(new Label
            {
                FontSize = 13,
                TextColor = Colors.OrangeRed,
                Text = $"Channel start times differ by {RunFileInfo.FormatDuration(info.StartSpread)} - the nodes' " +
                       "clocks disagree, so their channels won't line up in time.",
            });
        }
        layout.Children.Add(ChannelTable(info.Channels, info.ClocksDisagree));
        return layout;
    }

    // showStart adds each channel's first sample time, to show which node's clock is off
    static Grid ChannelTable(IReadOnlyList<ChannelInfo> channels, bool showStart)
    {
        string[] columns = showStart ? Columns.Append("Start (s)").ToArray() : Columns;
        Grid grid = new() { ColumnSpacing = 16, RowSpacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        foreach (string _ in columns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int col = 0; col < columns.Length; col++)
        {
            grid.Add(Cell(columns[col], col > 1, bold: true, dim: false), col, 0);
        }
        int row = 1;
        foreach (ChannelInfo channel in channels)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            bool dim = !channel.IsLive;
            List<string> values = new()
            {
                channel.IsLive ? channel.Name : $"{channel.Name} (constant)",
                channel.RawId,
                channel.Samples.ToString("N0", CultureInfo.CurrentCulture),
                channel.RateHz > 0 ? channel.RateHz.ToString(channel.RateHz < 10 ? "0.00" : "0.0", CultureInfo.CurrentCulture) : "-",
                Number(channel.Min),
                Number(channel.Max),
            };
            if (showStart)
            {
                values.Add(channel.Samples > 0 ? channel.FirstTime.ToString("0.0", CultureInfo.CurrentCulture) : "-");
            }
            for (int col = 0; col < values.Count; col++)
            {
                grid.Add(Cell(values[col], col > 1, bold: false, dim), col, row);
            }
            row++;
        }
        return grid;
    }

    static string Number(float value) =>
        float.IsNaN(value) ? "-" : value.ToString(Math.Abs(value) >= 1000 ? "0" : "0.###", CultureInfo.CurrentCulture);

    static Label Cell(string text, bool rightAlign, bool bold, bool dim) => new()
    {
        Text = text,
        FontSize = 13,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
        HorizontalTextAlignment = rightAlign ? TextAlignment.End : TextAlignment.Start,
        Opacity = dim ? 0.5 : 1.0,
    };
}

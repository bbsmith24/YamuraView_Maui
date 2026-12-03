using System.Globalization;

namespace YamuraView;

/// <summary>Bar chart settings: shown or not, channel, number of bars, range, units.</summary>
public sealed record BarChartSettings(bool Show, string Channel, int BarCount, float? RangeMin, float? RangeMax, BarChartUnits Units);

/// <summary>
/// Channels > Bar Chart: the time-in-range bar chart shown in the Traction Circle's pane - its
/// channel, how many bars, the range they split (blank = fitted to the data), and seconds or percent.
/// </summary>
public sealed class BarChartSetupPage : ContentPage
{
    public const int MaxBars = 50;

    static readonly string[] UnitChoices = { "Seconds", "Percent of time" };

    readonly Switch show = new() { VerticalOptions = LayoutOptions.Center };
    readonly Picker channel = new() { WidthRequest = 220 };
    readonly Entry bars = new() { WidthRequest = 70, Keyboard = Keyboard.Numeric };
    readonly Entry min = new() { WidthRequest = 90, Keyboard = Keyboard.Numeric, Placeholder = "auto" };
    readonly Entry max = new() { WidthRequest = 90, Keyboard = Keyboard.Numeric, Placeholder = "auto" };
    readonly Picker units = new() { ItemsSource = UnitChoices, WidthRequest = 160 };
    readonly Action<BarChartSettings> onApply;

    /// <param name="channels">Channel names in the loaded runs.</param>
    public BarChartSetupPage(BarChartSettings current, IReadOnlyList<string> channels, Action<BarChartSettings> onApply)
    {
        Title = "Bar Chart";
        this.onApply = onApply;

        List<string> names = channels.ToList();
        if (current.Channel.Length > 0 && !names.Contains(current.Channel))
        {
            names.Insert(0, current.Channel);
        }
        channel.ItemsSource = names;
        channel.SelectedItem = current.Channel.Length > 0 ? current.Channel : names.FirstOrDefault(n => n.Contains("throttle", StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
        show.IsToggled = current.Show;
        bars.Text = current.BarCount.ToString(CultureInfo.CurrentCulture);
        min.Text = current.RangeMin?.ToString(CultureInfo.CurrentCulture) ?? "";
        max.Text = current.RangeMax?.ToString(CultureInfo.CurrentCulture) ?? "";
        units.SelectedIndex = (int)current.Units;

        Label intro = new()
        {
            Text = "Time the channel spends in each range - time at each throttle position, say. The range is split " +
                   "into equal bars; each bar is the time the channel was inside it, one bar per shown run. Only time " +
                   "between the run's start and finish crossings (the active track map) counts - all of a run that " +
                   "has none - narrowed further by a Strip Chart zoom. Each run's bar at the cursor is outlined. Leave min and max " +
                   "blank to fit the data; with them set, time outside the range isn't counted. Percent compares runs " +
                   "of different lengths.",
            FontSize = 13,
        };

        View Line(string caption, params View[] views)
        {
            FlexLayout line = new()
            {
                Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            };
            line.Children.Add(new Label { Text = caption, WidthRequest = 140, VerticalOptions = LayoutOptions.Center });
            foreach (View view in views)
            {
                view.Margin = new Thickness(0, 2, 8, 2);
                line.Children.Add(view);
            }
            return line;
        }

        Button ok = new() { Text = "OK", WidthRequest = 100 };
        ok.Clicked += OnOk;
        Button cancel = new() { Text = "Cancel", WidthRequest = 100 };
        cancel.Clicked += async (_, _) => await Navigation.PopModalAsync();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16,
                Spacing = 10,
                MaximumWidthRequest = 600,
                Children =
                {
                    intro,
                    Line("Show bar chart", show, new Label { Text = "in place of the Traction Circle / video", FontSize = 13, TextColor = Colors.Gray, VerticalOptions = LayoutOptions.Center }),
                    Line("Channel", channel),
                    Line("Bars", bars, new Label { Text = $"1-{MaxBars}", FontSize = 13, TextColor = Colors.Gray, VerticalOptions = LayoutOptions.Center }),
                    Line("Range", min, new Label { Text = "to", VerticalOptions = LayoutOptions.Center }, max),
                    Line("Show time as", units),
                    new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End, Children = { ok, cancel } },
                },
            },
        };
    }

    static bool TryNumber(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    async void OnOk(object? sender, EventArgs e)
    {
        if (channel.SelectedItem is not string name || name.Length == 0)
        {
            await DisplayAlertAsync("Bar Chart", "Pick a channel (open a log first).", "OK");
            return;
        }
        if (!int.TryParse(bars.Text?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out int count) || count < 1 || count > MaxBars)
        {
            await DisplayAlertAsync("Bar Chart", $"Bars must be a whole number, 1-{MaxBars}.", "OK");
            return;
        }
        string minText = min.Text?.Trim() ?? "";
        string maxText = max.Text?.Trim() ?? "";
        float? rangeMin = null, rangeMax = null;
        if (minText.Length > 0 || maxText.Length > 0)
        {
            if (!TryNumber(minText, out float lo) || !TryNumber(maxText, out float hi) || hi <= lo)
            {
                await DisplayAlertAsync("Bar Chart", "The range needs both numbers, max above min - or leave both blank to fit the data.", "OK");
                return;
            }
            rangeMin = lo;
            rangeMax = hi;
        }
        onApply(new BarChartSettings(show.IsToggled, name, count, rangeMin, rangeMax, (BarChartUnits)Math.Max(units.SelectedIndex, 0)));
        await Navigation.PopModalAsync();
    }
}

namespace YamuraView;

/// <summary>
/// Files > Show / Hide Runs: a check per loaded run. Unchecking a run hides all of its channels on
/// every chart; its channel selections are kept, so checking it again brings the same channels back.
/// Each change is applied as it is made.
/// </summary>
public sealed class RunVisibilityPage : ContentPage
{
    readonly List<CheckBox> checks = new();

    /// <param name="runs">Loaded runs in load order: name, the run's chart color, and whether it is shown.</param>
    /// <param name="onChanged">Called with (run name, shown) for each change.</param>
    public RunVisibilityPage(IReadOnlyList<(string RunName, Color Color, bool Visible)> runs, Action<string, bool> onChanged)
    {
        Title = "Show / Hide Runs";

        VerticalStackLayout list = new() { Spacing = 6 };
        foreach ((string runName, Color color, bool visible) in runs)
        {
            CheckBox check = new() { IsChecked = visible, VerticalOptions = LayoutOptions.Center };
            check.CheckedChanged += (_, e) => onChanged(runName, e.Value);
            checks.Add(check);
            Label name = new() { Text = runName, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.MiddleTruncation };
            // tapping the name toggles the check too
            TapGestureRecognizer tap = new();
            tap.Tapped += (_, _) => check.IsChecked = !check.IsChecked;
            name.GestureRecognizers.Add(tap);
            Grid row = new()
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
            };
            row.Add(check, 0, 0);
            row.Add(new BoxView { Color = color, WidthRequest = 16, HeightRequest = 16, CornerRadius = 3, VerticalOptions = LayoutOptions.Center }, 1, 0);
            row.Add(name, 2, 0);
            list.Children.Add(row);
        }

        Button showAll = new() { Text = "Show All" };
        showAll.Clicked += (_, _) => SetAll(true);
        Button hideAll = new() { Text = "Hide All" };
        hideAll.Clicked += (_, _) => SetAll(false);
        Button close = new() { Text = "Close", WidthRequest = 100 };
        close.Clicked += async (_, _) => await Navigation.PopModalAsync();

        Grid layout = new()
        {
            Padding = 16,
            RowSpacing = 10,
            MaximumWidthRequest = 600,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            },
        };
        layout.Add(new Label
        {
            Text = "Unchecked runs are hidden on every chart. Their channel selections are kept, so checking a run again brings the same channels back.",
            FontSize = 13,
        }, 0, 0);
        layout.Add(new ScrollView { Content = list }, 0, 1);
        layout.Add(new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceBetween,
            Children =
            {
                new HorizontalStackLayout { Spacing = 8, Children = { showAll, hideAll } },
                close,
            },
        }, 0, 2);
        Content = layout;
    }

    // each changed check reports itself through CheckedChanged
    void SetAll(bool visible)
    {
        foreach (CheckBox check in checks)
        {
            check.IsChecked = visible;
        }
    }
}

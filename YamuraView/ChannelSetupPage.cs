using System.Globalization;
using YamuraView.Core;

namespace YamuraView;

/// <summary>
/// Channel Setup: named profiles (one per car, say) that rename and scale channels when a log is
/// opened - "AD0-A6" or "A2D_3" becomes "Brake Pressure" in psi. A profile's settings win over the
/// names and scaling a log carries itself. The selected profile is the one applied; "(none)" turns
/// overrides off. Rows are kept as text while editing and checked on Save.
/// </summary>
public sealed class ChannelSetupPage : ContentPage
{
    const string NoProfile = "(none)";

    /// <summary>One row's text while editing.</summary>
    sealed class Row
    {
        public string Raw = "", Name = "", Units = "", RawMin = "", RawMax = "", Min = "", Max = "";
    }

    readonly Dictionary<string, List<Row>> rows = new(StringComparer.OrdinalIgnoreCase);
    readonly IReadOnlyList<(string RawId, string CurrentName)> knownChannels;
    readonly Action<ChannelProfiles> onSave;
    readonly Picker profilePicker = new() { WidthRequest = 200 };
    readonly VerticalStackLayout rowLayout = new() { Spacing = 10 };
    readonly Button addButton = new() { Text = "Add Channel" };
    readonly Button renameButton = new() { Text = "Rename" };
    readonly Button deleteButton = new() { Text = "Delete" };
    string selectedProfile;

    /// <param name="profiles">Current profiles - not modified; the edited copy goes to <paramref name="onSave"/>.</param>
    /// <param name="knownChannels">Channels of the loaded runs, as (raw id, current name), offered by Add Channel.</param>
    public ChannelSetupPage(ChannelProfiles profiles, IReadOnlyList<(string RawId, string CurrentName)> knownChannels, Action<ChannelProfiles> onSave)
    {
        Title = "Channel Setup";
        this.knownChannels = knownChannels;
        this.onSave = onSave;
        foreach ((string name, Dictionary<string, ChannelSetup> profile) in profiles.Profiles)
        {
            rows[name] = profile.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => ToRow(kv.Key, kv.Value)).ToList();
        }
        selectedProfile = profiles.ActiveProfile;

        Label intro = new()
        {
            Text = "Rename and scale channels when a log is opened. The raw id is the channel's name without " +
                   "setup: AD0-A6 (A2D node 0, port 6), A2D_3 (older logs), RPM ... Scaling maps raw values " +
                   "linearly, e.g. raw 102 - 921 to 0 - 2000 psi; leave it blank to keep raw values. " +
                   "Settings here win over the names a log carries.",
            FontSize = 13,
        };
        Label note = new()
        {
            Text = "Applies to logs opened after saving. To apply it to a run that is already loaded, remove the " +
                   "run in Settings and open the log again.",
            FontSize = 12,
            TextColor = Colors.Gray,
        };

        Button newButton = new() { Text = "New" };
        newButton.Clicked += OnNewProfile;
        renameButton.Clicked += OnRenameProfile;
        deleteButton.Clicked += OnDeleteProfile;
        addButton.Clicked += OnAddChannel;
        profilePicker.SelectedIndexChanged += (_, _) =>
        {
            selectedProfile = profilePicker.SelectedItem as string is { } name && name != NoProfile ? name : "";
            ShowRows();
        };

        Button save = new() { Text = "Save", WidthRequest = 100 };
        save.Clicked += OnSave;
        Button cancel = new() { Text = "Cancel", WidthRequest = 100 };
        cancel.Clicked += async (_, _) => await Navigation.PopModalAsync();

        Content = new Grid
        {
            Padding = 16,
            RowSpacing = 10,
            MaximumWidthRequest = 760,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
            },
            Children =
            {
                intro,
                InRow(1, new FlexLayout
                {
                    Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                    AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
                    Children =
                    {
                        new Label { Text = "Profile", VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 8, 0) },
                        profilePicker, Spaced(newButton), Spaced(renameButton), Spaced(deleteButton),
                    },
                }),
                InRow(2, new ScrollView { Content = rowLayout }),
                InRow(3, new HorizontalStackLayout { Spacing = 8, Children = { addButton } }),
                InRow(4, new VerticalStackLayout
                {
                    Spacing = 8,
                    Children = { note, new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End, Children = { save, cancel } } },
                }),
            },
        };
        RefreshProfilePicker();
    }

    static View InRow(int row, View view)
    {
        Grid.SetRow(view, row);
        return view;
    }

    static View Spaced(View view)
    {
        view.Margin = new Thickness(8, 4, 0, 4);
        return view;
    }

    static Row ToRow(string raw, ChannelSetup setup)
    {
        static string Number(float value) => value.ToString(CultureInfo.CurrentCulture);
        return new Row
        {
            Raw = raw,
            Name = setup.Name,
            Units = setup.Units,
            RawMin = setup.Scaled ? Number(setup.RawMin) : "",
            RawMax = setup.Scaled ? Number(setup.RawMax) : "",
            Min = setup.Scaled ? Number(setup.Min) : "",
            Max = setup.Scaled ? Number(setup.Max) : "",
        };
    }

    void RefreshProfilePicker()
    {
        List<string> items = new() { NoProfile };
        items.AddRange(rows.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        profilePicker.ItemsSource = items;
        profilePicker.SelectedItem = rows.ContainsKey(selectedProfile) ? items.First(i => i.Equals(selectedProfile, StringComparison.OrdinalIgnoreCase)) : NoProfile;
        ShowRows();
    }

    void ShowRows()
    {
        bool hasProfile = rows.ContainsKey(selectedProfile);
        addButton.IsEnabled = hasProfile;
        renameButton.IsEnabled = hasProfile;
        deleteButton.IsEnabled = hasProfile;
        rowLayout.Children.Clear();
        if (!hasProfile)
        {
            rowLayout.Children.Add(new Label
            {
                Text = rows.Count == 0 ? "No profiles yet - press New to make one." : "No profile selected - channels are named as the logs name them.",
                TextColor = Colors.Gray,
            });
            return;
        }
        List<Row> profileRows = rows[selectedProfile];
        if (profileRows.Count == 0)
        {
            rowLayout.Children.Add(new Label { Text = "No channels yet - press Add Channel.", TextColor = Colors.Gray });
        }
        foreach (Row row in profileRows)
        {
            rowLayout.Children.Add(BuildRowView(row, profileRows));
        }
    }

    View BuildRowView(Row row, List<Row> profileRows)
    {
        Entry Field(string text, string placeholder, double width, Action<string> set, Keyboard? keyboard = null)
        {
            Entry entry = new() { Text = text, Placeholder = placeholder, WidthRequest = width, Keyboard = keyboard ?? Keyboard.Default };
            entry.TextChanged += (_, e) => set(e.NewTextValue ?? "");
            return entry;
        }
        Button remove = new() { Text = "✕", Padding = new Thickness(10, 2) };
        remove.Clicked += (_, _) =>
        {
            profileRows.Remove(row);
            ShowRows();
        };

        Grid nameLine = new()
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(110), new ColumnDefinition(GridLength.Star), new ColumnDefinition(80), new ColumnDefinition(GridLength.Auto) },
        };
        nameLine.Add(new Label { Text = row.Raw, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }, 0, 0);
        nameLine.Add(Field(row.Name, "Name", -1, v => row.Name = v), 1, 0);
        nameLine.Add(Field(row.Units, "Units", 80, v => row.Units = v), 2, 0);
        nameLine.Add(remove, 3, 0);

        FlexLayout scaleLine = new()
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Margin = new Thickness(118, 0, 0, 0),
            Children =
            {
                new Label { Text = "Scale raw", FontSize = 13, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 6, 0) },
                Field(row.RawMin, "min", 70, v => row.RawMin = v, Keyboard.Numeric),
                new Label { Text = " - ", VerticalOptions = LayoutOptions.Center },
                Field(row.RawMax, "max", 70, v => row.RawMax = v, Keyboard.Numeric),
                new Label { Text = "  to  ", FontSize = 13, VerticalOptions = LayoutOptions.Center },
                Field(row.Min, "min", 70, v => row.Min = v, Keyboard.Numeric),
                new Label { Text = " - ", VerticalOptions = LayoutOptions.Center },
                Field(row.Max, "max", 70, v => row.Max = v, Keyboard.Numeric),
            },
        };
        return new VerticalStackLayout { Spacing = 4, Children = { nameLine, scaleLine } };
    }

    async void OnNewProfile(object? sender, EventArgs e)
    {
        string? name = (await DisplayPromptAsync("New Profile", "Name for the profile (a car, say):"))?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return;
        }
        if (name == NoProfile || rows.ContainsKey(name))
        {
            await DisplayAlertAsync("New Profile", $"There is already a profile called \"{name}\".", "OK");
            return;
        }
        rows[name] = new List<Row>();
        selectedProfile = name;
        RefreshProfilePicker();
    }

    async void OnRenameProfile(object? sender, EventArgs e)
    {
        if (!rows.TryGetValue(selectedProfile, out List<Row>? profileRows))
        {
            return;
        }
        string? name = (await DisplayPromptAsync("Rename Profile", "New name:", initialValue: selectedProfile))?.Trim();
        if (string.IsNullOrEmpty(name) || name == selectedProfile)
        {
            return;
        }
        if (name == NoProfile || (rows.ContainsKey(name) && !name.Equals(selectedProfile, StringComparison.OrdinalIgnoreCase)))
        {
            await DisplayAlertAsync("Rename Profile", $"There is already a profile called \"{name}\".", "OK");
            return;
        }
        rows.Remove(selectedProfile);
        rows[name] = profileRows;
        selectedProfile = name;
        RefreshProfilePicker();
    }

    async void OnDeleteProfile(object? sender, EventArgs e)
    {
        if (!rows.ContainsKey(selectedProfile) ||
            !await DisplayAlertAsync("Delete Profile", $"Delete the profile \"{selectedProfile}\"? Its channel settings are lost when you save.", "Delete", "Cancel"))
        {
            return;
        }
        rows.Remove(selectedProfile);
        selectedProfile = "";
        RefreshProfilePicker();
    }

    async void OnAddChannel(object? sender, EventArgs e)
    {
        if (!rows.TryGetValue(selectedProfile, out List<Row>? profileRows))
        {
            return;
        }
        const string other = "Other (type a raw id)...";
        HashSet<string> taken = profileRows.Select(r => r.Raw).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // "AD0-A6 (Brake Pressure)" when the loaded run already shows it under another name
        Dictionary<string, string> choices = knownChannels
            .Where(c => !taken.Contains(c.RawId))
            .GroupBy(c => c.RawId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(c => c.RawId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(c => c.CurrentName.Equals(c.RawId, StringComparison.OrdinalIgnoreCase) ? c.RawId : $"{c.RawId} ({c.CurrentName})", c => c.RawId);
        string? choice = await DisplayActionSheetAsync("Add Channel", "Cancel", null, choices.Keys.Append(other).ToArray());
        string? raw = null;
        if (choice == other)
        {
            raw = (await DisplayPromptAsync("Add Channel", "Raw channel id (AD0-A6, A2D_3, RPM ...):"))?.Trim();
        }
        else if (choice != null && choices.TryGetValue(choice, out string? picked))
        {
            raw = picked;
        }
        if (string.IsNullOrEmpty(raw))
        {
            return;
        }
        if (taken.Contains(raw))
        {
            await DisplayAlertAsync("Add Channel", $"{raw} is already in this profile.", "OK");
            return;
        }
        profileRows.Add(new Row { Raw = raw });
        ShowRows();
    }

    async void OnSave(object? sender, EventArgs e)
    {
        static bool Number(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        ChannelProfiles result = new();
        foreach ((string profileName, List<Row> profileRows) in rows)
        {
            Dictionary<string, ChannelSetup> profile = new(StringComparer.OrdinalIgnoreCase);
            foreach (Row row in profileRows)
            {
                string[] scaling = { row.RawMin.Trim(), row.RawMax.Trim(), row.Min.Trim(), row.Max.Trim() };
                bool scaled = scaling.Any(s => s.Length > 0);
                float rawMin = 0, rawMax = 0, min = 0, max = 0;
                if (scaled && !(Number(scaling[0], out rawMin) & Number(scaling[1], out rawMax) &
                                Number(scaling[2], out min) & Number(scaling[3], out max) && rawMin != rawMax))
                {
                    await DisplayAlertAsync("Channel Setup",
                        $"{profileName}, {row.Raw}: scaling needs all four numbers, with raw min and raw max different. " +
                        "Clear all four to keep raw values.", "OK");
                    return;
                }
                profile[row.Raw] = new ChannelSetup
                {
                    Name = row.Name.Trim(),
                    Units = row.Units.Trim(),
                    Scaled = scaled,
                    RawMin = rawMin,
                    RawMax = rawMax,
                    Min = min,
                    Max = max,
                };
            }
            result.Profiles[profileName] = profile;
        }
        result.ActiveProfile = rows.ContainsKey(selectedProfile) ? selectedProfile : "";
        onSave(result);
        await Navigation.PopModalAsync();
    }
}

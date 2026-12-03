using System.Globalization;
using YamuraView.Core;

namespace YamuraView;

/// <summary>
/// Hub Setup: edits the node sections of the hub's config.ini (SD card). For each A2D node: the
/// sample interval, and each port's mode (off / analog / digital) with the name, units and scaling
/// the hub writes into every log. The hub sends the mode and interval to the node; the rest is for
/// YamuraView. Everything else in the file ([wifi], [ftp], [drivers], comments) is kept as it is.
/// </summary>
public sealed class HubSetupPage : ContentPage
{
    static readonly string[] Modes = { "off", "analog", "digital" };

    HubConfigFile config = HubConfigFile.New();
    string? path;
    bool dirty;
    readonly Label fileLabel = new() { FontSize = 13, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.MiddleTruncation };
    readonly VerticalStackLayout nodeLayout = new() { Spacing = 14 };
    readonly Button saveButton = new() { Text = "Save", WidthRequest = 100 };
    // rate text while editing, per node - checked on save
    readonly Dictionary<int, string> rateText = new();

    public HubSetupPage()
    {
        Title = "Hub Setup";

        Label intro = new()
        {
            Text = "Node setup in the hub's config.ini (top level of the hub's SD card). For each A2D node: the " +
                   "sample interval, and each port's mode. The hub sends the mode and interval to the node when " +
                   "they differ from what the node has (checked every 5 s, never while logging). Name, units and " +
                   "scaling go into each log, where YamuraView uses them. Off ports are left out of the file; a " +
                   "node with no section keeps the setup it has. The rest of the file is kept as it is.",
            FontSize = 13,
        };

        Button open = new() { Text = "Open config.ini..." };
        open.Clicked += OnOpen;
        Button newFile = new() { Text = "New" };
        newFile.Clicked += OnNew;
        Button addNode = new() { Text = "Add A2D Node" };
        addNode.Clicked += OnAddNode;
        saveButton.Clicked += OnSave;
        saveButton.IsVisible = HubConfigFilePicker.CanSaveInPlace;
        Button saveAs = new() { Text = HubConfigFilePicker.CanSaveInPlace ? "Save As..." : "Save / Share...", WidthRequest = HubConfigFilePicker.CanSaveInPlace ? 100 : 130 };
        saveAs.Clicked += OnSaveAs;
        Button close = new() { Text = "Close", WidthRequest = 100 };
        close.Clicked += OnClose;

        Content = new Grid
        {
            Padding = 16,
            RowSpacing = 10,
            MaximumWidthRequest = 820,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            },
            Children =
            {
                intro,
                InRow(1, new FlexLayout
                {
                    Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                    AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
                    Children = { Spaced(open), Spaced(newFile), Spaced(fileLabel) },
                }),
                InRow(2, new ScrollView { Content = nodeLayout }),
                InRow(3, new FlexLayout
                {
                    Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                    JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceBetween,
                    Children =
                    {
                        addNode,
                        new HorizontalStackLayout { Spacing = 8, Children = { saveButton, saveAs, close } },
                    },
                }),
            },
        };
        ShowFile();
    }

    static View InRow(int row, View view)
    {
        Grid.SetRow(view, row);
        return view;
    }

    static View Spaced(View view)
    {
        view.Margin = new Thickness(0, 4, 8, 4);
        return view;
    }

    void ShowFile()
    {
        fileLabel.Text = path ?? "New file - not saved yet";
        saveButton.IsEnabled = path != null;
        rateText.Clear();
        foreach (HubAdNode node in config.Nodes.Values)
        {
            rateText[node.Node] = node.RateMs.ToString(CultureInfo.InvariantCulture);
        }
        ShowNodes();
    }

    void ShowNodes()
    {
        nodeLayout.Children.Clear();
        if (config.Nodes.Count == 0)
        {
            nodeLayout.Children.Add(new Label
            {
                Text = "No A2D node sections - every node keeps the setup it has. Press Add A2D Node to set one up.",
                TextColor = Colors.Gray,
            });
        }
        foreach (HubAdNode node in config.Nodes.Values)
        {
            nodeLayout.Children.Add(BuildNodeView(node));
        }
    }

    View BuildNodeView(HubAdNode node)
    {
        Label hz = new() { FontSize = 13, TextColor = Colors.Gray, VerticalOptions = LayoutOptions.Center };
        void ShowHz()
        {
            hz.Text = int.TryParse(rateText[node.Node], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms) && ms >= 1 && ms <= 1000
                ? $"= {1000.0 / ms:0.#} Hz"
                : "1-1000 ms";
        }
        Entry rate = new() { Text = rateText[node.Node], WidthRequest = 70, Keyboard = Keyboard.Numeric };
        rate.TextChanged += (_, e) =>
        {
            rateText[node.Node] = (e.NewTextValue ?? "").Trim();
            dirty = true;
            ShowHz();
        };
        ShowHz();
        Button remove = new() { Text = "Remove Node", Padding = new Thickness(10, 2) };
        remove.Clicked += async (_, _) =>
        {
            if (await DisplayAlertAsync("Remove Node", $"Remove the [ad{node.Node}] section? The node then keeps the setup it has.", "Remove", "Cancel"))
            {
                config.Nodes.Remove(node.Node);
                rateText.Remove(node.Node);
                dirty = true;
                ShowNodes();
            }
        };

        FlexLayout header = new()
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children =
            {
                new Label { Text = $"A2D node {node.Node}  (CAN 0x{0x30 + node.Node:X2})", FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 16, 0) },
                new Label { Text = "Sample every", FontSize = 13, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 6, 0) },
                rate,
                new Label { Text = "ms", FontSize = 13, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(4, 0, 6, 0) },
                hz,
                new Label { WidthRequest = 16 },
                remove,
            },
        };

        VerticalStackLayout ports = new() { Spacing = 4 };
        for (int index = 0; index < HubAdNode.Ports; index++)
        {
            ports.Children.Add(BuildPortView(node.Port[index], index));
        }
        return new Border
        {
            Padding = 10,
            Stroke = Colors.Gray,
            StrokeThickness = 1,
            Content = new VerticalStackLayout { Spacing = 8, Children = { header, ports } },
        };
    }

    View BuildPortView(HubAdPort port, int index)
    {
        Entry Field(string text, string placeholder, double width, Action<string> set, Keyboard? keyboard = null)
        {
            Entry entry = new() { Text = text, Placeholder = placeholder, WidthRequest = width, Keyboard = keyboard ?? Keyboard.Default };
            entry.TextChanged += (_, e) =>
            {
                set((e.NewTextValue ?? "").Trim());
                dirty = true;
            };
            return entry;
        }
        Entry name = Field(port.Name, "Name", 170, v => port.Name = v);
        Entry units = Field(port.Units, "Units", 60, v => port.Units = v);
        Entry[] scale =
        {
            Field(port.RawMin, "raw min", 70, v => port.RawMin = v, Keyboard.Numeric),
            Field(port.RawMax, "raw max", 70, v => port.RawMax = v, Keyboard.Numeric),
            Field(port.Min, "min", 70, v => port.Min = v, Keyboard.Numeric),
            Field(port.Max, "max", 70, v => port.Max = v, Keyboard.Numeric),
        };
        Label to = new() { Text = "to", FontSize = 13, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(4, 0) };
        void ShowMode()
        {
            bool on = port.Mode != "off";
            bool analog = port.Mode == "analog";
            name.IsEnabled = units.IsEnabled = on;
            foreach (Entry entry in scale)
            {
                entry.IsEnabled = analog;
            }
            // digital ports only use the name
            units.IsVisible = analog;
            to.IsVisible = analog;
            foreach (Entry entry in scale)
            {
                entry.IsVisible = analog;
            }
        }
        Picker mode = new() { ItemsSource = Modes, SelectedIndex = Math.Max(Array.IndexOf(Modes, port.Mode), 0), WidthRequest = 100 };
        mode.SelectedIndexChanged += (_, _) =>
        {
            port.Mode = Modes[Math.Max(mode.SelectedIndex, 0)];
            dirty = true;
            ShowMode();
        };
        ShowMode();

        return new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children =
            {
                new Label { Text = $"A{index}", WidthRequest = 30, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center },
                mode, Spaced(name), Spaced(units), scale[0], new Label { Text = "-", VerticalOptions = LayoutOptions.Center, Margin = new Thickness(4, 0) }, scale[1], to, scale[2], new Label { Text = "-", VerticalOptions = LayoutOptions.Center, Margin = new Thickness(4, 0) }, scale[3],
            },
        };
    }

    async Task<bool> ConfirmDiscardAsync() =>
        !dirty || await DisplayAlertAsync("Hub Setup", "Discard the changes you haven't saved?", "Discard", "Cancel");

    async void OnOpen(object? sender, EventArgs e)
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }
        try
        {
            (string Path, string Text)? picked = await HubConfigFilePicker.PickOpenAsync();
            if (picked == null)
            {
                return;
            }
            config = HubConfigFile.Parse(picked.Value.Text);
            // a picked copy on mobile can't be written back - Save / Share makes a new file
            path = HubConfigFilePicker.CanSaveInPlace ? picked.Value.Path : null;
            dirty = false;
            ShowFile();
            if (!HubConfigFilePicker.CanSaveInPlace)
            {
                fileLabel.Text = $"{Path.GetFileName(picked.Value.Path)} - save with Save / Share";
            }
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Hub Setup open failed: {ex.Message}");
            await DisplayAlertAsync("Hub Setup", $"Could not open the file: {ex.Message}", "OK");
        }
    }

    async void OnNew(object? sender, EventArgs e)
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }
        config = HubConfigFile.New();
        path = null;
        dirty = false;
        ShowFile();
    }

    async void OnAddNode(object? sender, EventArgs e)
    {
        List<string> free = Enumerable.Range(0, HubConfigFile.AdNodes)
            .Where(n => !config.Nodes.ContainsKey(n))
            .Select(n => $"A2D node {n}")
            .ToList();
        if (free.Count == 0)
        {
            return;
        }
        string? choice = await DisplayActionSheetAsync("Add A2D Node (the node id set on the node)", "Cancel", null, free.ToArray());
        if (choice == null || !free.Contains(choice))
        {
            return;
        }
        int node = int.Parse(choice.Substring("A2D node ".Length), CultureInfo.InvariantCulture);
        const string defaults = "The node's built-in setup";
        const string allOff = "All ports off";
        string? start = await DisplayActionSheetAsync($"Start A2D node {node} from", "Cancel", null, defaults, allOff);
        if (start != defaults && start != allOff)
        {
            return;
        }
        HubAdNode cfg = start == defaults ? HubAdNode.NodeDefault(node) : new HubAdNode { Node = node };
        config.Nodes[node] = cfg;
        rateText[node] = cfg.RateMs.ToString(CultureInfo.InvariantCulture);
        dirty = true;
        ShowNodes();
    }

    /// <summary>Copies the rate text into the nodes and checks everything; false (after telling the user) if there's a problem.</summary>
    async Task<bool> PrepareAsync()
    {
        foreach (HubAdNode node in config.Nodes.Values)
        {
            node.RateMs = int.TryParse(rateText.GetValueOrDefault(node.Node, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms) ? ms : 0;
        }
        List<string> problems = config.Validate();
        if (problems.Count > 0)
        {
            await DisplayAlertAsync("Hub Setup", string.Join("\n", problems.Take(8)) + (problems.Count > 8 ? $"\n... and {problems.Count - 8} more" : ""), "OK");
            return false;
        }
        int lines = config.LineCount;
        if (lines > HubConfigFile.HubMaxLines &&
            !await DisplayAlertAsync("Hub Setup",
                $"The file would be {lines} lines. The hub can only rewrite a config.ini of up to {HubConfigFile.HubMaxLines} " +
                "lines, so selecting a driver or changing the FTP port on the hub would not be saved. Remove some comments " +
                "or nodes to fix it. Save anyway?", "Save", "Cancel"))
        {
            return false;
        }
        return true;
    }

    async void OnSave(object? sender, EventArgs e)
    {
        if (path == null)
        {
            OnSaveAs(sender, e);
            return;
        }
        if (!await PrepareAsync())
        {
            return;
        }
        try
        {
            await HubConfigFilePicker.SaveInPlaceAsync(path, config.ToText());
            dirty = false;
            await DisplayAlertAsync("Hub Setup", $"Saved {path}.", "OK");
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Hub Setup save failed: {ex.Message}");
            await DisplayAlertAsync("Hub Setup", $"Could not save: {ex.Message}", "OK");
        }
    }

    async void OnSaveAs(object? sender, EventArgs e)
    {
        if (!await PrepareAsync())
        {
            return;
        }
        try
        {
            string? saved = await HubConfigFilePicker.SaveAsAsync(config.ToText());
            if (HubConfigFilePicker.CanSaveInPlace)
            {
                if (saved == null)
                {
                    return;
                }
                path = saved;
                fileLabel.Text = path;
                saveButton.IsEnabled = true;
            }
            dirty = false;
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Hub Setup save failed: {ex.Message}");
            await DisplayAlertAsync("Hub Setup", $"Could not save: {ex.Message}", "OK");
        }
    }

    async void OnClose(object? sender, EventArgs e)
    {
        if (await ConfirmDiscardAsync())
        {
            await Navigation.PopModalAsync();
        }
    }
}

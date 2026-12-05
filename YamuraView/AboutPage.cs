using System.Text;
using System.Text.RegularExpressions;

namespace YamuraView;

/// <summary>
/// About dialog: app name and version, plus a read-only box with the whole update history - the
/// check-in descriptions (commit subjects), newest first, grouped by release. Each "Bump build
/// number to N" commit marks release 1.0.N: the commits before it (back to the previous bump)
/// went into that release, and anything after the newest bump is listed as not yet released.
/// Embedded at build time as the ReleaseNotes.txt resource (see the GenerateReleaseNotes target
/// in the csproj).
/// </summary>
public sealed class AboutPage : ContentPage
{
    static readonly Regex BumpCommit = new(@"^Bump build number to (\d+)", RegexOptions.IgnoreCase);

    public AboutPage()
    {
        Title = "About YamuraView";

        Label name = new() { Text = "YamuraView", FontAttributes = FontAttributes.Bold, FontSize = 18 };
        Label version = new() { Text = $"Version {AppVersion.Number} ({AppVersion.Status})" };
        Label updatesHeader = new() { Text = "Update history", FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0) };
        Editor updates = new()
        {
            Text = LoadReleaseNotes(),
            IsReadOnly = true,
            AutoSize = EditorAutoSizeOption.Disabled,
            FontSize = 13,
        };

        Button ok = new() { Text = "OK", HorizontalOptions = LayoutOptions.End, WidthRequest = 100 };
        ok.Clicked += async (_, _) => await Navigation.PopModalAsync();

        Grid layout = new()
        {
            Padding = 16,
            RowSpacing = 6,
            MaximumWidthRequest = 700,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
            }
        };
        layout.Add(name, 0, 0);
        layout.Add(version, 0, 1);
        layout.Add(updatesHeader, 0, 2);
        layout.Add(updates, 0, 3);
        layout.Add(ok, 0, 4);
        Content = layout;
    }

    /// <summary>The embedded history as release headings with "• subject" lines under each, or a
    /// placeholder when the build had no git history to read.</summary>
    private static string LoadReleaseNotes()
    {
        try
        {
            using Stream? stream = typeof(AboutPage).Assembly.GetManifestResourceStream("ReleaseNotes.txt");
            if (stream != null)
            {
                using StreamReader reader = new(stream);
                string text = FormatHistory(reader.ReadToEnd().Split('\n'));
                if (text.Length > 0)
                {
                    return text;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Log($"Couldn't read release notes: {ex.Message}");
        }
        return "(no updates listed)";
    }

    /// <summary>Groups "date&lt;tab&gt;subject" lines (newest first) under release headings.</summary>
    private static string FormatHistory(IEnumerable<string> lines)
    {
        StringBuilder text = new();
        int itemsInGroup = 0;
        bool anyHeading = false;

        void Heading(string heading)
        {
            if (anyHeading)
            {
                if (itemsInGroup == 0)
                {
                    text.AppendLine("• (no other changes)");
                }
                text.AppendLine();
            }
            text.AppendLine(heading);
            anyHeading = true;
            itemsInGroup = 0;
        }

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            // older builds embedded subjects only, without the date
            int tab = line.IndexOf('\t');
            string date = tab > 0 ? line[..tab] : "";
            string subject = tab > 0 ? line[(tab + 1)..].Trim() : line;

            Match bump = BumpCommit.Match(subject);
            if (bump.Success)
            {
                Heading(date.Length > 0 ? $"Version 1.0.{bump.Groups[1].Value} - {date}" : $"Version 1.0.{bump.Groups[1].Value}");
                continue;
            }
            if (!anyHeading)
            {
                Heading("Not yet released");
            }
            text.AppendLine("• " + subject);
            itemsInGroup++;
        }
        if (anyHeading && itemsInGroup == 0)
        {
            text.AppendLine("• (no other changes)");
        }
        return text.ToString().TrimEnd();
    }
}

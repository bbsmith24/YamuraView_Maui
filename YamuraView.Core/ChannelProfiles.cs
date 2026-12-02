using System.Globalization;
using System.Xml.Linq;

namespace YamuraView.Core
{
    /// <summary>
    /// Named sets of channel overrides - one per car, say - each mapping a raw channel id (the name
    /// the parser gives a channel without metadata: AD0-A6, A2D_3, RPM ...) to a name, units and
    /// linear scaling. The active profile's overrides are applied when a log is read, and win over
    /// the names and scaling a log carries in its own metadata. Kept in the config file.
    /// </summary>
    public class ChannelProfiles
    {
        static readonly IReadOnlyDictionary<string, ChannelSetup> NoOverrides = new Dictionary<string, ChannelSetup>();

        /// <summary>Profile name -> (raw channel id -> setup).</summary>
        public SortedDictionary<string, Dictionary<string, ChannelSetup>> Profiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The profile applied when logs are read; empty for none.</summary>
        public string ActiveProfile { get; set; } = "";

        /// <summary>The active profile's overrides, or none.</summary>
        public IReadOnlyDictionary<string, ChannelSetup> ActiveOverrides =>
            Profiles.TryGetValue(ActiveProfile, out Dictionary<string, ChannelSetup>? profile) ? profile : NoOverrides;

        public ChannelProfiles Clone()
        {
            ChannelProfiles copy = new() { ActiveProfile = ActiveProfile };
            foreach ((string name, Dictionary<string, ChannelSetup> profile) in Profiles)
            {
                copy.Profiles[name] = new Dictionary<string, ChannelSetup>(profile, StringComparer.OrdinalIgnoreCase);
            }
            return copy;
        }

        /// <summary>
        /// &lt;ChannelProfiles Active="Miata"&gt;&lt;Profile Name="Miata"&gt;&lt;Channel Raw="AD0-A6" Name="Brake Pressure"
        /// Units="psi" RawMin="102" RawMax="921" Min="0" Max="2000"/&gt;...
        /// </summary>
        public XElement ToXml()
        {
            static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
            return new XElement("ChannelProfiles",
                new XAttribute("Active", ActiveProfile),
                Profiles.Select(profile => new XElement("Profile",
                    new XAttribute("Name", profile.Key),
                    profile.Value.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv =>
                    {
                        XElement channel = new("Channel",
                            new XAttribute("Raw", kv.Key),
                            new XAttribute("Name", kv.Value.Name),
                            new XAttribute("Units", kv.Value.Units));
                        if (kv.Value.Scaled)
                        {
                            channel.Add(new XAttribute("RawMin", Number(kv.Value.RawMin)),
                                        new XAttribute("RawMax", Number(kv.Value.RawMax)),
                                        new XAttribute("Min", Number(kv.Value.Min)),
                                        new XAttribute("Max", Number(kv.Value.Max)));
                        }
                        // display settings - only the ones that are set
                        if (kv.Value.FilterType != null)
                        {
                            channel.Add(new XAttribute("Filter", kv.Value.FilterType.Value.ToString()),
                                        new XAttribute("FilterWindow", kv.Value.FilterWindow));
                        }
                        if (kv.Value.GraphIndex != null)
                        {
                            channel.Add(new XAttribute("Graph", kv.Value.GraphIndex.Value));
                        }
                        if (kv.Value.PenWidth != null)
                        {
                            channel.Add(new XAttribute("PenWidth", Number(kv.Value.PenWidth.Value)));
                        }
                        if (!string.IsNullOrEmpty(kv.Value.Color))
                        {
                            channel.Add(new XAttribute("Color", kv.Value.Color));
                        }
                        return channel;
                    }))));
        }

        /// <summary>Reads what <see cref="ToXml"/> wrote; a missing element gives no profiles.</summary>
        public static ChannelProfiles FromXml(XElement? element)
        {
            ChannelProfiles profiles = new();
            if (element == null)
            {
                return profiles;
            }
            static bool Number(XElement el, string name, out float value) =>
                float.TryParse((string?)el.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            foreach (XElement profileElement in element.Elements("Profile"))
            {
                string? profileName = (string?)profileElement.Attribute("Name");
                if (string.IsNullOrWhiteSpace(profileName))
                {
                    continue;
                }
                Dictionary<string, ChannelSetup> profile = new(StringComparer.OrdinalIgnoreCase);
                foreach (XElement channel in profileElement.Elements("Channel"))
                {
                    string? raw = (string?)channel.Attribute("Raw");
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        continue;
                    }
                    bool scaled = Number(channel, "RawMin", out float rawMin) & Number(channel, "RawMax", out float rawMax) &
                                  Number(channel, "Min", out float min) & Number(channel, "Max", out float max) && rawMin != rawMax;
                    ChannelFilterType? filterType = Enum.TryParse((string?)channel.Attribute("Filter"), out ChannelFilterType parsedFilter) ? parsedFilter : null;
                    int filterWindow = int.TryParse((string?)channel.Attribute("FilterWindow"), out int parsedWindow) && parsedWindow >= 3 ? parsedWindow : 9;
                    int? graph = int.TryParse((string?)channel.Attribute("Graph"), out int parsedGraph) && parsedGraph >= 0 && parsedGraph <= 7 ? parsedGraph : null;
                    float? penWidth = Number(channel, "PenWidth", out float parsedWidth) && parsedWidth > 0 ? parsedWidth : null;
                    string? color = (string?)channel.Attribute("Color");
                    profile[raw.Trim()] = new ChannelSetup
                    {
                        Name = ((string?)channel.Attribute("Name") ?? "").Trim(),
                        Units = ((string?)channel.Attribute("Units") ?? "").Trim(),
                        Scaled = scaled,
                        RawMin = rawMin,
                        RawMax = rawMax,
                        Min = min,
                        Max = max,
                        FilterType = filterType,
                        FilterWindow = filterWindow,
                        GraphIndex = graph,
                        PenWidth = penWidth,
                        Color = string.IsNullOrWhiteSpace(color) ? null : color.Trim(),
                    };
                }
                profiles.Profiles[profileName.Trim()] = profile;
            }
            profiles.ActiveProfile = (string?)element.Attribute("Active") ?? "";
            if (!profiles.Profiles.ContainsKey(profiles.ActiveProfile))
            {
                profiles.ActiveProfile = "";
            }
            return profiles;
        }
    }
}

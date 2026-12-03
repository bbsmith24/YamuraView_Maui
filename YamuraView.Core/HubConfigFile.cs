using System.Globalization;
using System.Text;

namespace YamuraView.Core
{
    /// <summary>One A2D node port in the hub's config.ini: "A6=analog, Brake Pressure, psi, 102, 921, 0, 2000".</summary>
    public class HubAdPort
    {
        /// <summary>"analog", "digital" or "off".</summary>
        public string Mode { get; set; } = "off";
        public string Name { get; set; } = "";
        public string Units { get; set; } = "";
        /// <summary>Scaling as typed: all four empty, or all four numbers.</summary>
        public string RawMin { get; set; } = "";
        public string RawMax { get; set; } = "";
        public string Min { get; set; } = "";
        public string Max { get; set; } = "";

        /// <summary>True if any scaling field is set on an analog port (a digital port only uses the name).</summary>
        public bool HasScaling => Mode == "analog" && (RawMin.Length > 0 || RawMax.Length > 0 || Min.Length > 0 || Max.Length > 0);

        /// <summary>The text after "A6=", trailing empty fields left out. A digital port writes only its name.</summary>
        public string ToText()
        {
            List<string> fields = new() { Mode, Name, Mode == "analog" ? Units : "" };
            if (HasScaling)
            {
                fields.AddRange(new[] { RawMin, RawMax, Min, Max });
            }
            while (fields.Count > 1 && fields[^1].Length == 0)
            {
                fields.RemoveAt(fields.Count - 1);
            }
            return string.Join(", ", fields);
        }

        public static HubAdPort Parse(string text)
        {
            int comment = text.IndexOf(';');
            if (comment >= 0)
            {
                text = text.Substring(0, comment);
            }
            string[] fields = text.Split(',');
            string Field(int idx) => idx < fields.Length ? fields[idx].Trim() : "";
            string mode = Field(0).ToLowerInvariant();
            return new HubAdPort
            {
                // the hub turns an unknown mode off
                Mode = mode is "analog" or "digital" ? mode : "off",
                Name = Field(1),
                Units = Field(2),
                RawMin = Field(3),
                RawMax = Field(4),
                Min = Field(5),
                Max = Field(6),
            };
        }
    }

    /// <summary>One [adN] section: the node's sample interval and its 8 ports.</summary>
    public class HubAdNode
    {
        public const int Ports = 8;
        public const int DefaultRateMs = 10;

        public int Node { get; set; }
        public int RateMs { get; set; } = DefaultRateMs;
        public HubAdPort[] Port { get; } = Enumerable.Range(0, Ports).Select(_ => new HubAdPort()).ToArray();

        /// <summary>The A2D node's built-in setup (YamuraNode_AD), the hub's config.ini.sample.</summary>
        public static HubAdNode NodeDefault(int node)
        {
            HubAdNode cfg = new() { Node = node };
            string[] lines =
            {
                "digital, Brake Light", "digital, Clutch Switch", "digital, Button 1", "digital, Button 2",
                "analog, Throttle, %, 0, 1023, 0, 100", "analog, Steering, deg, 0, 1023, -540, 540",
                "analog, Brake Pressure, psi, 102, 921, 0, 2000", "analog, Oil Pressure, psi, 102, 921, 0, 100",
            };
            for (int port = 0; port < Ports; port++)
            {
                cfg.Port[port] = HubAdPort.Parse(lines[port]);
            }
            return cfg;
        }
    }

    /// <summary>
    /// The hub's /config.ini (SD card). Only the node sections ([ad0] ... [ad15]) are edited; every
    /// other line - [wifi], [ftp], [drivers], comments - is written back as it was read.
    /// The hub reads a node section like this: ports not listed are off; a node with no section
    /// keeps the setup it has. So off ports are left out when writing, which keeps the file short
    /// (the hub can only rewrite a file of up to <see cref="HubMaxLines"/> lines when it saves the
    /// selected driver or FTP port).
    /// </summary>
    public class HubConfigFile
    {
        public const string FileName = "config.ini";
        public const int AdNodes = 16;
        /// <summary>Lines the hub can hold when it rewrites config.ini (SetConfigValue in Config.cpp).</summary>
        public const int HubMaxLines = 128;
        /// <summary>Longest port text the hub keeps (CFG_AD_TEXT_LEN - 1).</summary>
        public const int HubMaxPortText = 95;

        readonly List<string> lines = new();

        /// <summary>Node sections, by node number. Add or remove entries to add or remove sections.</summary>
        public SortedDictionary<int, HubAdNode> Nodes { get; } = new();

        /// <summary>A2D node number from a section name "ad0" ... "ad15", or -1 (the hub's AdSectionNode).</summary>
        public static int AdSectionNode(string section)
        {
            section = section.Trim().ToLowerInvariant();
            if (section.Length < 3 || !section.StartsWith("ad") || !char.IsDigit(section[2]))
            {
                return -1;
            }
            // like atoi: the leading digits
            int end = 2;
            while (end < section.Length && char.IsDigit(section[end]))
            {
                end++;
            }
            return int.TryParse(section.AsSpan(2, end - 2), NumberStyles.None, CultureInfo.InvariantCulture, out int node) && node < AdNodes ? node : -1;
        }

        static bool IsHeader(string trimmed, out string section)
        {
            section = "";
            if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed.EndsWith(']'))
            {
                section = trimmed.Substring(1, trimmed.Length - 2).Trim();
                return true;
            }
            return false;
        }

        static bool IsComment(string trimmed) => trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == ';';

        /// <summary>An empty file with a short header comment, for a card that has no config.ini yet.</summary>
        public static HubConfigFile New()
        {
            return Parse(
                "# YamuraLog hub configuration - see config.ini.sample in YamuraHubV6.1 for every setting.\n" +
                "# Node sections written by YamuraView (Hub Setup).\n");
        }

        public static HubConfigFile Parse(string text)
        {
            HubConfigFile file = new();
            file.lines.AddRange(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
            // drop the empty fragment after a trailing newline
            if (file.lines.Count > 0 && file.lines[^1].Length == 0)
            {
                file.lines.RemoveAt(file.lines.Count - 1);
            }

            HubAdNode? current = null;
            foreach (string raw in file.lines)
            {
                string t = raw.Trim();
                if (IsComment(t))
                {
                    continue;
                }
                if (IsHeader(t, out string section))
                {
                    int node = AdSectionNode(section);
                    current = null;
                    if (node >= 0)
                    {
                        // a repeated section adds to the first, as on the hub
                        if (!file.Nodes.TryGetValue(node, out current))
                        {
                            current = new HubAdNode { Node = node };
                            file.Nodes[node] = current;
                        }
                    }
                    continue;
                }
                int eq = t.IndexOf('=');
                if (current == null || eq <= 0)
                {
                    continue;
                }
                string key = t.Substring(0, eq).Trim().ToLowerInvariant();
                string val = t.Substring(eq + 1).Trim();
                if (key == "rate_ms")
                {
                    // the hub reads the leading number (toInt) and keeps the default if it is out of range
                    int end = 0;
                    while (end < val.Length && (char.IsDigit(val[end]) || (end == 0 && val[end] == '-')))
                    {
                        end++;
                    }
                    if (int.TryParse(val.AsSpan(0, end), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int rate) && rate >= 1 && rate <= 1000)
                    {
                        current.RateMs = rate;
                    }
                }
                else if (key.Length == 2 && key[0] == 'a' && key[1] >= '0' && key[1] < '0' + HubAdNode.Ports)
                {
                    current.Port[key[1] - '0'] = HubAdPort.Parse(val);
                }
            }
            return file;
        }

        /// <summary>The section's lines: "[adN]", "rate_ms=..", then each port that isn't off.</summary>
        static List<string> SectionLines(HubAdNode node)
        {
            List<string> result = new() { $"[ad{node.Node}]", $"rate_ms={node.RateMs.ToString(CultureInfo.InvariantCulture)}" };
            for (int port = 0; port < HubAdNode.Ports; port++)
            {
                if (node.Port[port].Mode != "off")
                {
                    result.Add($"A{port}={node.Port[port].ToText()}");
                }
            }
            return result;
        }

        /// <summary>
        /// The file text. Each existing node section has its key lines replaced (comments and blank
        /// lines in it stay); a removed node's header and keys go; new nodes are added at the end.
        /// </summary>
        public string ToText()
        {
            List<string> output = new();
            HashSet<int> written = new();
            // true while inside a node section (its key lines are dropped)
            bool inNode = false;
            foreach (string raw in lines)
            {
                string t = raw.Trim();
                if (IsHeader(t, out string section))
                {
                    int node = AdSectionNode(section);
                    inNode = node >= 0;
                    if (inNode && Nodes.TryGetValue(node, out HubAdNode? cfg) && written.Add(node))
                    {
                        output.AddRange(SectionLines(cfg));
                    }
                    else if (!inNode)
                    {
                        output.Add(raw);
                    }
                    continue;
                }
                if (inNode && !IsComment(t))
                {
                    continue;
                }
                output.Add(raw);
            }
            foreach (HubAdNode cfg in Nodes.Values.Where(n => !written.Contains(n.Node)))
            {
                if (output.Count > 0 && output[^1].Trim().Length > 0)
                {
                    output.Add("");
                }
                output.AddRange(SectionLines(cfg));
            }
            StringBuilder sb = new();
            foreach (string line in output)
            {
                sb.Append(line).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Problems the hub would have with the current settings (empty if none): rate out of range,
        /// incomplete scaling, commas or ';' in a name, port text longer than the hub keeps.
        /// </summary>
        public List<string> Validate()
        {
            List<string> problems = new();
            static bool Number(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            foreach (HubAdNode node in Nodes.Values)
            {
                if (node.RateMs < 1 || node.RateMs > 1000)
                {
                    problems.Add($"ad{node.Node}: the sample interval must be 1-1000 ms.");
                }
                for (int port = 0; port < HubAdNode.Ports; port++)
                {
                    HubAdPort p = node.Port[port];
                    if (p.Mode == "off")
                    {
                        continue;
                    }
                    string where = $"ad{node.Node} A{port}";
                    if ((p.Name + (p.Mode == "analog" ? p.Units : "")).IndexOfAny(new[] { ',', ';' }) >= 0)
                    {
                        problems.Add($"{where}: names and units can't contain ',' or ';'.");
                    }
                    if (p.HasScaling)
                    {
                        string[] s = { p.RawMin, p.RawMax, p.Min, p.Max };
                        if (!s.All(Number))
                        {
                            problems.Add($"{where}: scaling needs all four numbers (use '.' for decimals), or none.");
                        }
                        else if (float.Parse(p.RawMin, CultureInfo.InvariantCulture) == float.Parse(p.RawMax, CultureInfo.InvariantCulture))
                        {
                            problems.Add($"{where}: raw min and raw max must differ.");
                        }
                    }
                    if (p.ToText().Length > HubMaxPortText)
                    {
                        problems.Add($"{where}: the line is longer than the hub keeps ({HubMaxPortText} characters) - shorten the name.");
                    }
                }
            }
            return problems;
        }

        /// <summary>Number of lines <see cref="ToText"/> writes.</summary>
        public int LineCount => ToText().Count(c => c == '\n');
    }
}

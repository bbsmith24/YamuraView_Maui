using System.Globalization;

namespace YamuraView.Core
{
    /// <summary>
    /// Name, units and linear scaling for one A2D node port, from the hub's config.ini line
    /// (written into each log as metadata): "analog, Brake Pressure, psi, 102, 921, 0, 2000" means
    /// raw counts 102-921 map to 0-2000 psi. Everything after the mode is optional; a digital
    /// port only uses the name.
    /// </summary>
    public class ChannelSetup
    {
        public string Mode { get; init; } = "";
        public string Name { get; init; } = "";
        public string Units { get; init; } = "";
        public bool Scaled { get; init; }
        public float RawMin { get; init; }
        public float RawMax { get; init; }
        public float Min { get; init; }
        public float Max { get; init; }

        /// <summary>Raw value in engineering units (unchanged if the port has no scaling).</summary>
        public float Apply(float raw) =>
            Scaled ? Min + (raw - RawMin) * (Max - Min) / (RawMax - RawMin) : raw;

        /// <summary>Description for the channel list, e.g. "Brake Pressure (psi) - A2D node 0 port 6".</summary>
        public string Describe(int node, int port) =>
            (Name.Length > 0 ? Name : $"Port {port}") + (Units.Length > 0 ? $" ({Units})" : "") + $" - A2D node {node} port {port}";

        /// <summary>
        /// Parses the text after "A0=". Scaling needs all four numbers, with raw min and max
        /// different; otherwise the values stay raw.
        /// </summary>
        public static ChannelSetup Parse(string text)
        {
            string[] fields = text.Split(',');
            string Field(int idx) => idx < fields.Length ? fields[idx].Trim() : "";
            bool Number(int idx, out float value) =>
                float.TryParse(Field(idx), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            bool scaled = Number(3, out float rawMin) & Number(4, out float rawMax) &
                          Number(5, out float min) & Number(6, out float max) && rawMax != rawMin;
            return new ChannelSetup
            {
                Mode = Field(0).ToLowerInvariant(),
                Name = Field(1),
                Units = Field(2),
                Scaled = scaled,
                RawMin = rawMin,
                RawMax = rawMax,
                Min = min,
                Max = max,
            };
        }

        /// <summary>
        /// Reads one metadata line, "ad0.A6=analog, Brake Pressure, ...", into <paramref name="setups"/>
        /// under its port's channel ids (AD0-A6 and AD0-D6 - the mode in the data says which is used).
        /// Lines that aren't A2D port lines are ignored. Returns true if the line was one.
        /// </summary>
        public static bool ParseMetadataLine(string line, IDictionary<string, ChannelSetup> setups)
        {
            int eq = line.IndexOf('=');
            if (eq < 0 || !line.StartsWith("ad", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string key = line.Substring(0, eq).Trim();          // "ad0.A6"
            int dot = key.IndexOf('.');
            if (dot < 3 || !int.TryParse(key.AsSpan(2, dot - 2), out int node) ||
                key.Length != dot + 3 || char.ToUpperInvariant(key[dot + 1]) != 'A' || !char.IsDigit(key[dot + 2]))
            {
                return false;
            }
            int port = key[dot + 2] - '0';
            ChannelSetup setup = Parse(line.Substring(eq + 1));
            setups[$"AD{node}-A{port}"] = setup;
            setups[$"AD{node}-D{port}"] = setup;
            return true;
        }
    }
}

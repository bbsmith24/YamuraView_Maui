namespace YamuraView.Core
{
    /// <summary>
    /// OBD-II PID formulas for the Bluetooth node's 0xB0 records, which carry the raw reply
    /// bytes (A, B, C, D). Values are converted to the units the rest of the app uses: mph,
    /// degrees F, psi. A PID that isn't listed still gets a channel, "OBD-mmpp", with the raw
    /// bytes combined most significant first.
    /// </summary>
    public static class ObdPids
    {
        public record Pid(string Name, string Description, int MinBytes, Func<byte[], float> Value);

        const float KmhToMph = 0.621371F;
        const float KpaToPsi = 0.1450377F;
        const float LitresToGallons = 0.264172F;

        static float CToF(float celsius) => celsius * 9.0F / 5.0F + 32.0F;
        static float Percent(byte value) => value * 100.0F / 255.0F;
        static float Word(byte[] d) => d[0] * 256.0F + d[1];
        static float FuelTrim(byte value) => value * 100.0F / 128.0F - 100.0F;

        /// <summary>Mode 0x01 (current data) PIDs, keyed by PID.</summary>
        public static readonly IReadOnlyDictionary<byte, Pid> Mode01 = new Dictionary<byte, Pid>
        {
            [0x04] = new("OBD-Load", "Calculated engine load (%)", 1, d => Percent(d[0])),
            [0x05] = new("OBD-Coolant", "Coolant temperature (F)", 1, d => CToF(d[0] - 40)),
            [0x06] = new("OBD-STFT1", "Short term fuel trim, bank 1 (%)", 1, d => FuelTrim(d[0])),
            [0x07] = new("OBD-LTFT1", "Long term fuel trim, bank 1 (%)", 1, d => FuelTrim(d[0])),
            [0x08] = new("OBD-STFT2", "Short term fuel trim, bank 2 (%)", 1, d => FuelTrim(d[0])),
            [0x09] = new("OBD-LTFT2", "Long term fuel trim, bank 2 (%)", 1, d => FuelTrim(d[0])),
            [0x0A] = new("OBD-FuelPressure", "Fuel pressure, gauge (psi)", 1, d => d[0] * 3 * KpaToPsi),
            [0x0B] = new("OBD-MAP", "Intake manifold pressure, absolute (psi)", 1, d => d[0] * KpaToPsi),
            [0x0C] = new("OBD-RPM", "Engine RPM", 2, d => Word(d) / 4.0F),
            [0x0D] = new("OBD-Speed", "Vehicle speed (mph)", 1, d => d[0] * KmhToMph),
            [0x0E] = new("OBD-Timing", "Ignition timing advance (deg before TDC)", 1, d => d[0] / 2.0F - 64.0F),
            [0x0F] = new("OBD-IAT", "Intake air temperature (F)", 1, d => CToF(d[0] - 40)),
            [0x10] = new("OBD-MAF", "Mass air flow (g/s)", 2, d => Word(d) / 100.0F),
            [0x11] = new("OBD-Throttle", "Throttle position (%)", 1, d => Percent(d[0])),
            [0x1F] = new("OBD-RunTime", "Time since engine start (s)", 2, d => Word(d)),
            [0x2F] = new("OBD-FuelLevel", "Fuel level (%)", 1, d => Percent(d[0])),
            [0x33] = new("OBD-Baro", "Barometric pressure (psi)", 1, d => d[0] * KpaToPsi),
            [0x42] = new("OBD-Voltage", "Control module voltage (V)", 2, d => Word(d) / 1000.0F),
            [0x45] = new("OBD-RelThrottle", "Relative throttle position (%)", 1, d => Percent(d[0])),
            [0x46] = new("OBD-Ambient", "Ambient air temperature (F)", 1, d => CToF(d[0] - 40)),
            [0x47] = new("OBD-ThrottleB", "Absolute throttle position B (%)", 1, d => Percent(d[0])),
            [0x49] = new("OBD-PedalD", "Accelerator pedal position D (%)", 1, d => Percent(d[0])),
            [0x4A] = new("OBD-PedalE", "Accelerator pedal position E (%)", 1, d => Percent(d[0])),
            [0x5C] = new("OBD-OilTemp", "Engine oil temperature (F)", 1, d => CToF(d[0] - 40)),
            [0x5E] = new("OBD-FuelRate", "Engine fuel rate (gal/h)", 2, d => Word(d) / 20.0F * LitresToGallons),
        };

        /// <summary>
        /// Channel name, description and value for one reply. <paramref name="data"/> holds the
        /// reply bytes A-D; <paramref name="byteCount"/> says how many of them the dongle returned.
        /// </summary>
        public static (string Name, string Description, float Value) Decode(byte mode, byte pid, byte byteCount, byte[] data)
        {
            int count = Math.Clamp((int)byteCount, 0, 4);
            if (mode == 0x01 && Mode01.TryGetValue(pid, out Pid? known) && count >= known.MinBytes)
            {
                return (known.Name, known.Description, known.Value(data));
            }
            float raw = 0.0F;
            for (int idx = 0; idx < count; idx++)
            {
                raw = raw * 256.0F + data[idx];
            }
            string name = $"OBD-{mode:X2}{pid:X2}";
            return (name, $"OBD mode {mode:X2} PID {pid:X2}, raw value", raw);
        }
    }
}

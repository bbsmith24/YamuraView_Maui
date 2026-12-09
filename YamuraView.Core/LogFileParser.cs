using System.Globalization;
using System.Text;

namespace YamuraView.Core
{
    /// <summary>
    /// Parses YamuraLog TXT/YLG/YL5 log files into a DataLogger, and provides
    /// GPS-distance and run-alignment logic. UI-independent: callers are
    /// responsible for showing busy state, and for displaying any warnings
    /// returned from the Read*File methods and any messages sent to <see cref="Log"/>.
    /// </summary>
    public class LogFileParser
    {
        public bool DistanceAlign { get; set; } = true;
        public bool TimeAlign { get; set; } = true;
        public string TimeAlignChannel { get; set; } = "gX";
        public float TimeAlignThreshold { get; set; } = 0.5f;
        public bool TimeAlignRisingEdge { get; set; } = true;

        /// <summary>Name of the calculated combined-acceleration channel, sqrt(latG² + longG²).</summary>
        public const string TotalGChannelName = "TotalG";
        /// <summary>Channel read as lateral G when calculating <see cref="TotalGChannelName"/>.</summary>
        public string LatGChannel { get; set; } = "gX";
        /// <summary>Channel read as longitudinal G when calculating <see cref="TotalGChannelName"/>.</summary>
        public string LongGChannel { get; set; } = "gY";

        // caps accumulated parse-warning text: a badly mismatched file can otherwise
        // produce a warning line per record/sentence, ballooning memory during the parse
        // and then locking up the UI thread when the text hits the warnings dialog
        const int MaxErrorTextLength = 16_000;
        static void AppendParseError(StringBuilder errStr, string message)
        {
            if (errStr.Length >= MaxErrorTextLength)
            {
                return;
            }
            errStr.AppendLine(message);
            if (errStr.Length >= MaxErrorTextLength)
            {
                errStr.AppendLine("(further parse warnings suppressed)");
            }
        }

        /// <summary>
        /// Optional sink for non-fatal parse issues (mirrors the WinForms app's AppLogger).
        /// </summary>
        public Action<string>? Log { get; set; }

        /// <summary>
        /// Reads a YamuraLog v6 TXT file into <paramref name="dataLogger"/>.
        /// Returns an empty string (this format has no recoverable-error reporting).
        /// </summary>
        public string ReadTXTFile(DataLogger dataLogger, string fileName)
        {
            string inputStr;
            int runIdx = 0;
            int firstNewRun = dataLogger.runData.Count;
            float priorLatVal = 0.0F;
            float priorLongVal = 0.0F;
            float latVal = 0.0F;
            float longVal = 0.0F;
            float gX = 0.0F;
            float gY = 0.0F;
            float gZ = 0.0F;
            ulong timestamp = 0;
            ulong timestampOffset = 0;
            float timestampSeconds = 0.0F;
            float mph = 0;
            float heading = 0;
            bool timestampOffsetValid = false;
            bool gpsDistanceValid = false;
            float gpsDist = 0.0F;

            string tempLogFile = fileName.Replace(".txt", ".tmp");
            tempLogFile = tempLogFile.Replace(".TXT", ".TMP");
            StreamReader readLog = new StreamReader(fileName, true);
            StreamWriter writeLog = new StreamWriter(tempLogFile, false);
            string tmp_text = readLog.ReadToEnd();
            StringBuilder gpx_text = new StringBuilder();
            foreach (char c in tmp_text)
            {
                if ((c != 0x01) && (c != 0x11) && (c != 0x0C))
                {
                    writeLog.Write(c);
                    gpx_text.Append(c);
                }
            }
            readLog.Close();
            writeLog.Close();

            string[] splitStr;
            string runName = GetFileName(fileName, false);

            StreamReader readTemp = new StreamReader(tempLogFile, true);
            while (!readTemp.EndOfStream)
            {
                inputStr = readTemp.ReadLine() ?? "";
                if (inputStr.Length == 0)
                {
                    continue;
                }
                // run start, add a new run to logger
                if (string.Compare(inputStr, "Start", true) == 0)
                {
                    gpsDistanceValid = false;
                    gpsDist = 0.0F;
                    timestampOffsetValid = false;
                    timestampOffset = 0;
                    dataLogger.runData.Add(new RunData(runName));
                    runIdx = dataLogger.runData.Count - 1;
                    dataLogger.runData[runIdx].SetSourceFile(fileName);
                    dataLogger.runData[runIdx].runName = runName;
                    dataLogger.runData[runIdx].AddChannel("Time", "Timestamp", "Internal", runName, 1.0F);
                    continue;
                }
                // run end, skip just a marker
                else if ((string.Compare(inputStr, "Stop", true) == 0) ||
                         inputStr.StartsWith("GPS") ||
                         inputStr.StartsWith("Accel") ||
                         inputStr.StartsWith("Team Yamura"))
                {
                    continue;
                }
                splitStr = inputStr.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

                timestamp = (ulong)BitConverter.ToUInt32(BitConverter.GetBytes(Convert.ToInt32(splitStr[0])), 0);
                if (!timestampOffsetValid)
                {
                    timestampOffset = timestamp;
                    timestampOffsetValid = true;
                }
                timestamp -= timestampOffset;
                timestampSeconds = Convert.ToSingle(timestamp) / 1000000.0F;
                dataLogger.runData[runIdx].channels["Time"].AddPoint(timestampSeconds, timestampSeconds);

                // gps only (8 fields), or gps+accelerometer (11 fields)
                if ((splitStr.Length == 8) || (splitStr.Length == 11))
                {
                    latVal = Convert.ToSingle(splitStr[3]);
                    longVal = Convert.ToSingle(splitStr[4]);
                    mph = Convert.ToSingle(splitStr[5]);
                    heading = Convert.ToSingle(splitStr[6]);
                    if (dataLogger.runData[runIdx].dateStr.Length == 0)
                    {
                        dataLogger.runData[runIdx].dateStr = splitStr[1];
                        dataLogger.runData[runIdx].timeStr = splitStr[2];
                    }
                    dataLogger.runData[runIdx].AddChannel("Latitude", "GPS Latitude", "GPS", runName, 1.0F);
                    dataLogger.runData[runIdx].AddChannel("Longitude", "GPS Longitude", "GPS", runName, 1.0F);
                    dataLogger.runData[runIdx].AddChannel("Speed-GPS", "GPS Speed", "GPS", runName, 1.0F);
                    dataLogger.runData[runIdx].AddChannel("Heading-GPS", "GPS Heading", "GPS", runName, 1.0F);
                    dataLogger.runData[runIdx].AddChannel("Distance-GPS", "GPS Distance", "GPS", runName, 1.0F);
                    dataLogger.runData[runIdx].channels["Latitude"].AddPoint(timestampSeconds, latVal);
                    dataLogger.runData[runIdx].channels["Longitude"].AddPoint(timestampSeconds, longVal);
                    dataLogger.runData[runIdx].channels["Speed-GPS"].AddPoint(timestampSeconds, mph);
                    dataLogger.runData[runIdx].channels["Heading-GPS"].AddPoint(timestampSeconds, heading);
                    if (!gpsDistanceValid)
                    {
                        dataLogger.runData[runIdx].channels["Distance-GPS"].AddPoint(timestampSeconds, 0.0F);
                        priorLatVal = latVal;
                        priorLongVal = longVal;
                        gpsDistanceValid = true;
                    }
                    else
                    {
                        gpsDist += GPSDistance(priorLatVal, priorLongVal, latVal, longVal);
                        dataLogger.runData[runIdx].channels["Distance-GPS"].AddPoint(timestampSeconds, gpsDist);
                        priorLatVal = latVal;
                        priorLongVal = longVal;
                    }
                }
                // accelerometer only (4 fields), or gps+accelerometer (11 fields)
                if ((splitStr.Length == 4) || (splitStr.Length == 11))
                {
                    int xValIdx = splitStr.Length == 4 ? 1 : 8;
                    int yValIdx = splitStr.Length == 4 ? 2 : 9;
                    int zValIdx = splitStr.Length == 4 ? 3 : 10;

                    gX = Convert.ToSingle(splitStr[xValIdx]);
                    gY = Convert.ToSingle(splitStr[yValIdx]);
                    gZ = Convert.ToSingle(splitStr[zValIdx]);
                    dataLogger.runData[runIdx].AddChannel("gX", "X Axis Acceleration", "IMU", runName, 1.0F);
                    dataLogger.runData[runIdx].AddChannel("gY", "Y Axis Acceleration", "IMU", runName, 1.0F);
                    dataLogger.runData[runIdx].AddChannel("gZ", "Z Axis Acceleration", "IMU", runName, 1.0F);
                    dataLogger.runData[runIdx].channels["gX"].AddPoint(timestampSeconds, gX);
                    dataLogger.runData[runIdx].channels["gY"].AddPoint(timestampSeconds, gY);
                    dataLogger.runData[runIdx].channels["gZ"].AddPoint(timestampSeconds, gZ);
                }
            }
            readTemp.Close();
            File.Delete(tempLogFile);
            // only runs this file added - an earlier run must not be overridden (scaled) twice
            for (int newRun = firstNewRun; newRun < dataLogger.runData.Count; newRun++)
            {
                ApplyChannelOverrides(dataLogger.runData[newRun]);
            }
            return "";
        }

        /// <summary>
        /// Reads a delimited text log - the CSV/TSV files written by <see cref="LogFileExporter"/>,
        /// or any file with the same shape - into <paramref name="dataLogger"/>. The first row is
        /// the header: its first column is Time (the sample timestamp in seconds) and each
        /// remaining column is a channel name. Each following row is one timestamp followed by
        /// that channel's value at the timestamp; an empty cell means the channel has no sample
        /// there. One reader serves both CSV and TSV - only <paramref name="delimiter"/> differs
        /// (',' for CSV, '\t' for TSV). Returns any non-fatal parse warnings.
        /// </summary>
        public string ReadDelimitedFile(DataLogger dataLogger, string fileName, char delimiter)
        {
            StringBuilder errStr = new();
            string runName = GetFileName(fileName, false);

            dataLogger.runData.Add(new RunData(runName));
            int runIdx = dataLogger.runData.Count - 1;
            dataLogger.runData[runIdx].SetSourceFile(fileName);
            dataLogger.runData[runIdx].runName = runName;
            dataLogger.runData[runIdx].AddChannel("Time", "Timestamp", "Internal", runName, 1.0F);

            using StreamReader reader = new StreamReader(fileName, true);

            string? headerLine = reader.ReadLine();
            if (headerLine == null)
            {
                AppendParseError(errStr, $"ReadDelimitedFile: {fileName} is empty");
                return errStr.ToString();
            }
            // header[0] is the Time column (skipped - Time is added above); header[1..] are
            // channel names, added as channels up front so column order is fixed for every row
            List<string> header = SplitDelimitedLine(headerLine, delimiter);
            for (int col = 1; col < header.Count; col++)
            {
                string channelName = header[col];
                if (channelName.Length == 0 || channelName.Equals("Time", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                dataLogger.runData[runIdx].AddChannel(channelName, channelName, "Imported", runName, 1.0F);
            }

            int lineNumber = 1;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                lineNumber++;
                if (line.Length == 0)
                {
                    continue;
                }
                List<string> fields = SplitDelimitedLine(line, delimiter);
                if (fields.Count == 0 || fields[0].Length == 0)
                {
                    continue;
                }
                if (!float.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float timestampSeconds))
                {
                    AppendParseError(errStr, $"ReadDelimitedFile: {fileName} line {lineNumber}: bad timestamp '{fields[0]}'");
                    continue;
                }
                dataLogger.runData[runIdx].channels["Time"].AddPoint(timestampSeconds, timestampSeconds);

                for (int col = 1; col < header.Count && col < fields.Count; col++)
                {
                    string channelName = header[col];
                    if (channelName.Length == 0 || !dataLogger.runData[runIdx].channels.ContainsKey(channelName))
                    {
                        continue;
                    }
                    string cell = fields[col];
                    if (cell.Length == 0)
                    {
                        continue; // no sample for this channel at this timestamp
                    }
                    if (!float.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                    {
                        AppendParseError(errStr, $"ReadDelimitedFile: {fileName} line {lineNumber}: bad value '{cell}' for channel '{channelName}'");
                        continue;
                    }
                    dataLogger.runData[runIdx].channels[channelName].AddPoint(timestampSeconds, value);
                }
            }
            AddTotalGChannel(dataLogger.runData[runIdx]);
            ApplyChannelOverrides(dataLogger.runData[runIdx]);
            return errStr.ToString();
        }

        /// <summary>
        /// (Re)calculates the <see cref="TotalGChannelName"/> channel for <paramref name="run"/> as
        /// sqrt(latG² + longG²) from <see cref="LatGChannel"/> and <see cref="LongGChannel"/>, at
        /// each lateral-G timestamp (longitudinal G is linearly interpolated where the two
        /// channels' timestamps differ). Any existing TotalG is replaced - so an imported file
        /// that already carries the column, or a change to the channel settings, recalculates it.
        /// If either source channel is missing or empty, the run is left without TotalG.
        /// </summary>
        public void AddTotalGChannel(RunData run)
        {
            run.channels.Remove(TotalGChannelName);
            run.channelRanges.Remove(TotalGChannelName);
            if (!run.channels.TryGetValue(LatGChannel, out DataChannel? latChan) ||
                !run.channels.TryGetValue(LongGChannel, out DataChannel? longChan) ||
                latChan.dataPoints.Count == 0 || longChan.dataPoints.Count == 0)
            {
                return;
            }
            run.AddChannel(TotalGChannelName, "Total G (lateral + longitudinal)", "Calculated", run.runName, 1.0F);
            DataChannel total = run.channels[TotalGChannelName];
            IList<float> longTimes = longChan.dataPoints.Keys;
            IList<float> longVals = longChan.dataPoints.Values;
            int j = 0; // walks forward with the (sorted) lateral timestamps
            foreach ((float t, float lat) in latChan.dataPoints)
            {
                while (j < longTimes.Count - 1 && longTimes[j + 1] <= t)
                {
                    j++;
                }
                float lng;
                if (t <= longTimes[0])
                {
                    lng = longVals[0];
                }
                else if (j >= longTimes.Count - 1)
                {
                    lng = longVals[^1];
                }
                else
                {
                    float span = longTimes[j + 1] - longTimes[j];
                    lng = span > 0
                        ? longVals[j] + (longVals[j + 1] - longVals[j]) * ((t - longTimes[j]) / span)
                        : longVals[j];
                }
                total.AddPoint(t, MathF.Sqrt(lat * lat + lng * lng));
            }
        }

        /// <summary>
        /// Splits one delimited line into fields, honoring double-quote quoting (a quoted field
        /// may contain the delimiter, and "" is an escaped quote) as written by CSV exporters.
        /// TSV data has no quoting, so this behaves as a plain split there.
        /// </summary>
        private static List<string> SplitDelimitedLine(string line, char delimiter)
        {
            List<string> fields = new();
            StringBuilder field = new();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == delimiter)
                {
                    fields.Add(field.ToString());
                    field.Clear();
                }
                else
                {
                    field.Append(c);
                }
            }
            fields.Add(field.ToString());
            return fields;
        }

        /// <summary>
        /// Reads a YamuraLog v6 YLG (binary, tagged-record) file into <paramref name="dataLogger"/>.
        /// Returns any non-fatal parse warnings collected while reading.
        /// </summary>
        public string ReadYLGFile(DataLogger dataLogger, string fileName)
        {
            char[] b = new char[3];
            int runIdx;
            uint timeStamp = 0;
            uint timeStampOffset = 0;
            bool timeStampOffsetSet = false;
            float timestampSeconds = 0;
            float priorLatVal = 0.0F;
            float priorLongVal = 0.0F;
            bool gpsDistanceValid = false;
            float gpsDist = 0.0F;
            StringBuilder errStr = new StringBuilder();

            string runName = GetFileName(fileName, false);
            dataLogger.runData.Add(new RunData(runName));
            runIdx = dataLogger.runData.Count - 1;

            dataLogger.runData[runIdx].AddChannel("Time", "Timestamp", "Internal", runName, 1.0F);
            dataLogger.runData[runIdx].SetSourceFile(fileName);

            using (BinaryReader inFile = new BinaryReader(File.Open(fileName, FileMode.Open)))
            {
                // check for EOF
                while (inFile.BaseStream.Position != inFile.BaseStream.Length)
                {
                    try
                    {
                        b[0] = (char)inFile.ReadByte();
                    }
                    catch (Exception ex)
                    {
                        Log?.Invoke($"ReadYLGFile: error reading record type byte from {fileName}: {ex.Message}");
                        continue;
                    }
                    // 'T', next 4 bytes are a unsigned long int
                    if ((char)b[0] == 'T')
                    {
                        timeStamp = inFile.ReadUInt32();
                        if (!timeStampOffsetSet)
                        {
                            timeStampOffset = timeStamp;
                            timeStampOffsetSet = true;
                        }
                        timeStamp -= timeStampOffset;
                        timestampSeconds = (float)timeStamp / 1000000.0F;
                        dataLogger.runData[runIdx].channels["Time"].AddPoint(timestampSeconds, timestampSeconds);
                        continue;
                    }
                    try
                    {
                        b[1] = (char)inFile.ReadByte();
                        b[2] = (char)inFile.ReadByte();
                    }
                    catch (Exception ex)
                    {
                        Log?.Invoke($"ReadYLGFile: error reading channel type from {fileName}: {ex.Message}");
                        break;
                    }
                    // GPS (gps device) returns NMEA strings - 4 byte channel number followed by NMEA string
                    if ((b[0] == 'G') && (b[1] == 'P') && (b[2] == 'S'))
                    {
                        inFile.ReadUInt32();
                        if (ParseGPS_NMEA(inFile, out _, out _, out _, out _, out float lat, out _, out float lng, out _, out float hd, out float speed, out _, ref errStr))
                        {
                            dataLogger.runData[runIdx].AddChannel("Latitude", "GPS Latitude", "GPS", runName, 1.0F);
                            dataLogger.runData[runIdx].AddChannel("Longitude", "GPS Longitude", "GPS", runName, 1.0F);
                            dataLogger.runData[runIdx].AddChannel("Speed-GPS", "GPS Speed", "GPS", runName, 1.0F);
                            dataLogger.runData[runIdx].AddChannel("Heading-GPS", "GPS Heading", "GPS", runName, 1.0F);
                            dataLogger.runData[runIdx].AddChannel("Distance-GPS", "GPS Distance", "GPS", runName, 1.0F);
                            dataLogger.runData[runIdx].channels["Latitude"].AddPoint(timestampSeconds, lat);
                            dataLogger.runData[runIdx].channels["Longitude"].AddPoint(timestampSeconds, lng);
                            dataLogger.runData[runIdx].channels["Speed-GPS"].AddPoint(timestampSeconds, speed);
                            dataLogger.runData[runIdx].channels["Heading-GPS"].AddPoint(timestampSeconds, hd);
                            if (!gpsDistanceValid)
                            {
                                dataLogger.runData[runIdx].channels["Distance-GPS"].AddPoint(timestampSeconds, 0.0F);
                                priorLatVal = lat;
                                priorLongVal = lng;
                                gpsDistanceValid = true;
                            }
                            else
                            {
                                gpsDist += GPSDistance(priorLatVal, priorLongVal, lat, lng);
                                dataLogger.runData[runIdx].channels["Distance-GPS"].AddPoint(timestampSeconds, gpsDist);
                            }
                        }
                    }
                    // ACC - 3 axis accelerometer, byte channel number followed by 3 float values
                    else if ((b[0] == 'A') && (b[1] == 'C') && (b[2] == 'C'))
                    {
                        inFile.ReadUInt32();
                        dataLogger.runData[runIdx].AddChannel("gX", "X Axis Acceleration", "IMU", runName, 1.0F);
                        dataLogger.runData[runIdx].AddChannel("gY", "Y Axis Acceleration", "IMU", runName, 1.0F);
                        dataLogger.runData[runIdx].AddChannel("gZ", "Z Axis Acceleration", "IMU", runName, 1.0F);
                        for (int valIdx = 0; valIdx < 3; valIdx++)
                        {
                            float accelVal = inFile.ReadSingle();
                            if (valIdx == 0)
                            {
                                dataLogger.runData[runIdx].channels["gX"].AddPoint(timestampSeconds, accelVal);
                            }
                            else if (valIdx == 1)
                            {
                                dataLogger.runData[runIdx].channels["gY"].AddPoint(timestampSeconds, accelVal);
                            }
                            else if (valIdx == 2)
                            {
                                dataLogger.runData[runIdx].channels["gZ"].AddPoint(timestampSeconds, accelVal);
                            }
                        }
                    }
                    // analog channel - 4 byte channel number followed by 1 float value
                    else if ((b[0] == 'A') && (b[1] == '2') && (b[2] == 'D'))
                    {
                        uint channelNum = inFile.ReadUInt32();
                        uint channelVal = inFile.ReadUInt32();
                        float channelValF = channelVal;
                        string channelName = "A2D" + channelNum.ToString();
                        dataLogger.runData[runIdx].AddChannel(channelName, "Analog to Digital channel " + channelName, "A2D", runName, 1.0F);
                        dataLogger.runData[runIdx].channels[channelName].AddPoint(timestampSeconds, channelValF);
                    }
                    else
                    {
                        AppendParseError(errStr, $"unexpected channel type - read {b[0]}{b[1]}");
                    }
                }
                inFile.Close();
            }

            ApplyChannelOverrides(dataLogger.runData[runIdx]);
            return errStr.ToString();
        }

        /// <summary>Adds a point to an IMU channel, creating the channel on first use.</summary>
        private static void AddIMUPoint(RunData run, string runName, string name, string description, float time, float value)
        {
            if (!run.channels.ContainsKey(name))
            {
                run.AddChannel(name, description, "IMU", runName, 1.0F);
            }
            run.channels[name].AddPoint(time, value);
        }

        /// <summary>Adds a point to an engine (RPM node) channel, creating the channel on first use.</summary>
        private static void AddEnginePoint(RunData run, string runName, string name, string description, float time, float value)
        {
            if (!run.channels.ContainsKey(name))
            {
                run.AddChannel(name, description, "Engine", runName, 1.0F);
            }
            run.channels[name].AddPoint(time, value);
        }

        /// <summary>Adds a point to a GPS quality channel, creating the channel on first use.</summary>
        private static void AddGPSQualityPoint(RunData run, string runName, string name, string description, float time, float value)
        {
            if (!run.channels.ContainsKey(name))
            {
                run.AddChannel(name, description, "GPS", runName, 1.0F);
            }
            run.channels[name].AddPoint(time, value);
        }

        /// <summary>Adds a point to a channel in <paramref name="group"/>, creating the channel on first use.</summary>
        private static void AddGroupPoint(RunData run, string runName, string group, string name, string description, float time, float value)
        {
            if (!run.channels.ContainsKey(name))
            {
                run.AddChannel(name, description, group, runName, 1.0F);
            }
            run.channels[name].AddPoint(time, value);
        }

        /// <summary>
        /// Reads the 8 bytes after the timestamp of an OBD-II reading - 0xA0 (hardwired node) and 0xB0
        /// (Bluetooth node) share the layout: mode, PID, byte count, raw reply bytes A-D, and a last
        /// byte (responding ECU on 0xA0, reserved on 0xB0) - and adds the decoded value to its OBD channel.
        /// </summary>
        private static void ReadObdReading(BinaryReader inFile, RunData run, string runName, float absTime)
        {
            byte mode = inFile.ReadByte();
            byte pid = inFile.ReadByte();
            byte byteCount = inFile.ReadByte();
            byte[] data = inFile.ReadBytes(4);
            inFile.ReadByte(); // ECU (0xA0) / reserved (0xB0)
            if (data.Length < 4)
            {
                throw new EndOfStreamException();
            }
            if (byteCount > 0)
            {
                var obd = ObdPids.Decode(mode, pid, byteCount, data);
                AddGroupPoint(run, runName, "OBD", obd.Name, obd.Description, absTime, obd.Value);
            }
        }

        /// <summary>
        /// YL5 record type for a length-prefixed record: CAN id, length, payload. Every other record
        /// type has a fixed size known here; this one carries its size, so it can be skipped when its
        /// CAN id isn't decoded. Written by the hub's LogWriteRecord().
        /// </summary>
        public const byte VariableRecordType = 0xE0;

        /// <summary>
        /// The active channel profile's overrides - raw channel id (as the parser names a channel
        /// without metadata: AD0-A6, A2D_3, RPM ...) -> name, units and scaling. Applied to every log
        /// read, winning over a log's own metadata. Empty for none.
        /// </summary>
        public IReadOnlyDictionary<string, ChannelSetup> ChannelOverrides { get; set; } = new Dictionary<string, ChannelSetup>();

        /// <summary>
        /// Renames and rescales the channels of <paramref name="run"/> that have an override - for
        /// channels named as they are created (A2D mask ports, listed in <paramref name="alreadyApplied"/>)
        /// this is skipped. A name already taken gets the raw id added, "Throttle (A2D_3)".
        /// </summary>
        public void ApplyChannelOverrides(RunData run, ICollection<string>? alreadyApplied = null)
        {
            foreach ((string rawId, ChannelSetup setup) in ChannelOverrides)
            {
                if ((alreadyApplied != null && alreadyApplied.Contains(rawId)) ||
                    !run.channels.TryGetValue(rawId, out DataChannel? channel))
                {
                    continue;
                }
                string name = setup.Name.Length > 0 ? setup.Name : rawId;
                if (name != rawId && run.channels.ContainsKey(name))
                {
                    name = $"{setup.Name} ({rawId})";
                }
                run.channels.Remove(rawId);
                run.channelRanges.Remove(rawId);
                string description = (setup.Name.Length > 0 ? setup.Name : rawId) +
                                     (setup.Units.Length > 0 ? $" ({setup.Units})" : "") + $" - {rawId}";
                run.AddChannel(name, description, channel.ChannelSource, run.runName, channel.ChannelScale);
                if (name != rawId)
                {
                    run.RawChannelIds[name] = rawId;
                }
                DataChannel renamed = run.channels[name];
                foreach (KeyValuePair<float, float> point in channel.dataPoints)
                {
                    renamed.AddPoint(point.Key, setup.Apply(point.Value));
                }
            }
        }

        const int AdMaskHeaderSize = 7;
        const int AdPorts = 8;
        /// <summary>CAN id of the hub's own length-prefixed records: metadata text lines.</summary>
        const byte HubMetadataCanId = 0x10;

        /// <summary>
        /// Channel name for an A2D port: its configured name when the log's metadata has one, else the
        /// raw id (AD0-A6). Decided the first time the port is seen; a configured name that is already
        /// taken (by another port or another channel) gets the raw id added, "Throttle (AD1-A4)".
        /// </summary>
        private static string AdChannelName(string rawId, RunData run, ChannelSetup? setup, IDictionary<string, string> names)
        {
            if (names.TryGetValue(rawId, out string? name))
            {
                return name;
            }
            name = rawId;
            if (setup != null && setup.Name.Length > 0)
            {
                name = setup.Name;
                if (run.channels.ContainsKey(name) || names.Values.Contains(name))
                {
                    name = $"{setup.Name} ({rawId})";
                }
            }
            names[rawId] = name;
            if (name != rawId)
            {
                run.RawChannelIds[name] = rawId;
            }
            return name;
        }

        /// <summary>
        /// A2D node mask message: timestamp (4), analog mask, digital mask, digital bits, then 2 bytes
        /// per analog port in port order. Bit n of each mask is port n. Adds a channel per port in use,
        /// named and scaled from the log's metadata when it has the port (see <see cref="ChannelSetup"/>),
        /// otherwise AD&lt;node&gt;-D&lt;port&gt; (0/1) and AD&lt;node&gt;-A&lt;port&gt; (raw ADC counts). Ports
        /// whose values are missing from a short payload are skipped.
        /// </summary>
        private void ReadAdMaskMessage(byte[] payload, int node, RunData run, string runName, float absTime,
                                       IDictionary<string, ChannelSetup> setups, IDictionary<string, string> names)
        {
            // an override from the active channel profile wins over the log's own metadata
            ChannelSetup? SetupFor(string rawId) =>
                ChannelOverrides.TryGetValue(rawId, out ChannelSetup? overrideSetup) ? overrideSetup
                : setups.TryGetValue(rawId, out ChannelSetup? metadataSetup) ? metadataSetup : null;
            byte analogMask = payload[4];
            byte digitalMask = payload[5];
            byte digitalBits = payload[6];
            int offset = AdMaskHeaderSize;
            for (int port = 0; port < AdPorts; port++)
            {
                int bit = 1 << port;
                if ((digitalMask & bit) != 0)
                {
                    string rawId = $"AD{node}-D{port}";
                    ChannelSetup? setup = SetupFor(rawId);
                    string description = setup != null ? setup.Describe(node, port) : $"A2D node {node} port {port}, digital";
                    AddGroupPoint(run, runName, "D", AdChannelName(rawId, run, setup, names), description, absTime, (digitalBits & bit) != 0 ? 1 : 0);
                }
                else if ((analogMask & bit) != 0)
                {
                    if (offset + 2 > payload.Length)
                    {
                        break;
                    }
                    string rawId = $"AD{node}-A{port}";
                    float value = BitConverter.ToUInt16(payload, offset);
                    offset += 2;
                    ChannelSetup? setup = SetupFor(rawId);
                    string description = setup != null ? setup.Describe(node, port) : $"A2D node {node} port {port}, analog (raw counts)";
                    AddGroupPoint(run, runName, "A2D", AdChannelName(rawId, run, setup, names), description, absTime, setup != null ? setup.Apply(value) : value);
                }
            }
        }

        /// <summary>CAN id of the GPS-RTK node's status record (logged as a length-prefixed record).</summary>
        const byte RtkStatusCanId = 0x51;
        const int RtkStatusSize = 20;
        const ushort RtkAgeNone = 0xFFFF;
        const byte RtkWifiConnected = 2;

        /// <summary>
        /// GPS-RTK node status (YamuraLog_Common RTK_Status_Structure): timestamp, bridge alive, WiFi
        /// state, RSSI, NTRIP state, GGA source, RTCM frames/s, RTCM bytes/s, correction age (ms),
        /// F9P bytes/s, bad frames, hub settings, reserved. The bridge's own fields only mean
        /// something while it is answering, so they are skipped when it isn't.
        /// </summary>
        private static void ReadRtkStatus(byte[] payload, RunData run, string runName, float absTime)
        {
            bool alive = payload[4] != 0;
            byte wifiState = payload[5];
            sbyte rssi = unchecked((sbyte)payload[6]);
            byte ntripState = payload[7];
            byte ggaSource = payload[8];
            ushort rtcmBytesPerSec = BitConverter.ToUInt16(payload, 10);
            ushort correctionAgeMs = BitConverter.ToUInt16(payload, 12);
            ushort badFrames = BitConverter.ToUInt16(payload, 16);
            AddGroupPoint(run, runName, "NTRIP", "NTRIP-Bridge", "NTRIP bridge (ESP32) answering (0 no, 1 yes)", absTime, alive ? 1 : 0);
            AddGroupPoint(run, runName, "NTRIP", "NTRIP-Rate", "Corrections from the caster (bytes/s)", absTime, rtcmBytesPerSec);
            if (!alive)
            {
                return;
            }
            AddGroupPoint(run, runName, "NTRIP", "NTRIP-State", "NTRIP (0 no wifi, 1 no login, 2 waiting for position, 3 logging in, 4 streaming, 5 retrying, 6 refused)", absTime, ntripState);
            AddGroupPoint(run, runName, "NTRIP", "NTRIP-WiFi", "NTRIP bridge WiFi (0 no network, 1 searching, 2 connected)", absTime, wifiState);
            if (wifiState == RtkWifiConnected)
            {
                AddGroupPoint(run, runName, "NTRIP", "NTRIP-RSSI", "NTRIP bridge WiFi signal (dBm)", absTime, rssi);
            }
            if (correctionAgeMs != RtkAgeNone)
            {
                AddGroupPoint(run, runName, "NTRIP", "NTRIP-Age", "Age of the last correction from the caster (s)", absTime, correctionAgeMs / 1000.0F);
            }
            AddGroupPoint(run, runName, "NTRIP", "NTRIP-GGA", "Position sent to the caster (0 none, 1 F9P, 2 fallback)", absTime, ggaSource);
            AddGroupPoint(run, runName, "NTRIP", "NTRIP-BadFrames", "RTCM3 frames with a bad CRC since the bridge started", absTime, badFrames);
        }

        static readonly string[] TpmsWheelNames = { "FL", "FR", "RL", "RR" };
        const byte TpmsFlagAlarm = 0x01;
        const byte TpmsFlagNoTemp = 0x02;
        const byte TpmsFlagNoBattery = 0x04;
        const float KpaToPsi = 0.1450377F;

        /// <summary>
        /// Reads a YamuraLog v7 CAN (YL5) file into <paramref name="dataLogger"/>. Returns any
        /// non-fatal parse warnings collected while reading. (Automatic GPS/time alignment
        /// against the other loaded runs is disabled - see the Align Runs wizard.)
        /// </summary>
        public string ReadYL5File(DataLogger dataLogger, string fileName)
        {
            int runIdx;
            float priorLatVal = 0.0F;
            float priorLongVal = 0.0F;
            bool gpsDistanceValid = false;
            uint absTime_uint;
            float absTime = 0.0F;
            float offsetTime = -1.0F;
            float gpsDist = 0.0F;
            bool hasGPS = false;
            string channelName;
            List<float> timestamps = new List<float> { 0.0F };
            // set twin of timestamps: List.Contains made the read O(n^2) - minutes on an iPad for a long session
            HashSet<float> timestampSet = new HashSet<float> { 0.0F };
            GpsUtcAnchorEstimator utcAnchor = new();
            // length-prefixed records whose CAN id this version doesn't decode: id -> count
            SortedDictionary<byte, int> skippedVariableRecords = new();
            // A2D port names and scaling from the hub's metadata records (raw id "AD0-A6" -> setup),
            // and the channel name each A2D port ended up with
            Dictionary<string, ChannelSetup> channelSetups = new();
            Dictionary<string, string> adChannelNames = new();

            StringBuilder errStr = new StringBuilder();

            string runName = GetFileName(fileName, false);

            dataLogger.runData.Add(new RunData(runName));
            runIdx = dataLogger.runData.Count - 1;
            dataLogger.runData[runIdx].AddChannel("Time", "Timestamp", "Internal", runName, 1.0F);
            dataLogger.runData[runIdx].SetSourceFile(fileName);

            using (BinaryReader inFile = new BinaryReader(File.Open(fileName, FileMode.Open)))
            {
                while (true)
                {
                    try
                    {
                        byte recordType = inFile.ReadByte();
                        // AD node (0x30-0x3F)
                        if ((recordType >= 0x30) && (recordType <= 0x3F))
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);

                            byte digitalVals = inFile.ReadByte();
                            ushort[] a2d = new ushort[8];
                            for (int idx = 0; idx < 8; idx++)
                            {
                                channelName = "D_" + ((recordType - 0x30) + idx).ToString();
                                if (!dataLogger.runData[runIdx].channels.ContainsKey(channelName))
                                {
                                    dataLogger.runData[runIdx].AddChannel(channelName, "Digital channel " + channelName, "D", runName, 1.0F);
                                }
                                dataLogger.runData[runIdx].channels[channelName].AddPoint(absTime, (digitalVals >> idx) & 0x01);
                            }
                            for (int idx = 0; idx < 8; idx++)
                            {
                                a2d[idx] = inFile.ReadUInt16();
                                channelName = "A2D_" + ((recordType - 0x30) + idx).ToString();
                                if (!dataLogger.runData[runIdx].channels.ContainsKey(channelName))
                                {
                                    dataLogger.runData[runIdx].AddChannel(channelName, "Analog to Digital channel " + channelName, "A2D", runName, 1.0F);
                                }
                                dataLogger.runData[runIdx].channels[channelName].AddPoint(absTime, a2d[idx]);
                            }
                        }
                        // IMU/accelerometer node (0x40)
                        else if (recordType == 0x40)
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);

                            float ax = inFile.ReadSingle();
                            float ay = inFile.ReadSingle();
                            float az = inFile.ReadSingle();
                            if (!dataLogger.runData[runIdx].channels.ContainsKey("gX"))
                            {
                                dataLogger.runData[runIdx].AddChannel("gX", "Accelerometer channel gX", "IMU", runName, 1.0F);
                            }
                            if (!dataLogger.runData[runIdx].channels.ContainsKey("gY"))
                            {
                                dataLogger.runData[runIdx].AddChannel("gY", "Accelerometer channel gY", "IMU", runName, 1.0F);
                            }
                            if (!dataLogger.runData[runIdx].channels.ContainsKey("gZ"))
                            {
                                dataLogger.runData[runIdx].AddChannel("gZ", "Accelerometer channel gZ", "IMU", runName, 1.0F);
                            }
                            dataLogger.runData[runIdx].channels["gX"].AddPoint(absTime, ax);
                            dataLogger.runData[runIdx].channels["gY"].AddPoint(absTime, ay);
                            dataLogger.runData[runIdx].channels["gZ"].AddPoint(absTime, az);
                        }
                        // IMU accel + gyro (0x41) - the node sends this on CAN id 0x40 as a longer
                        // message; the hub logs it as record type 0x41 since the log has no length
                        else if (recordType == 0x41)
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);

                            float ax = inFile.ReadSingle();
                            float ay = inFile.ReadSingle();
                            float az = inFile.ReadSingle();
                            float rx = inFile.ReadSingle();
                            float ry = inFile.ReadSingle();
                            float rz = inFile.ReadSingle();
                            AddIMUPoint(dataLogger.runData[runIdx], runName, "gX", "Accelerometer channel gX", absTime, ax);
                            AddIMUPoint(dataLogger.runData[runIdx], runName, "gY", "Accelerometer channel gY", absTime, ay);
                            AddIMUPoint(dataLogger.runData[runIdx], runName, "gZ", "Accelerometer channel gZ", absTime, az);
                            AddIMUPoint(dataLogger.runData[runIdx], runName, "GyroX", "Gyro rate X (deg/s)", absTime, rx);
                            AddIMUPoint(dataLogger.runData[runIdx], runName, "GyroY", "Gyro rate Y (deg/s)", absTime, ry);
                            AddIMUPoint(dataLogger.runData[runIdx], runName, "GyroZ", "Gyro rate Z (deg/s)", absTime, rz);
                        }
                        // GPS node (0x50), and the extended GPS record (0x51) - the node sends that one
                        // on CAN id 0x50 as a longer message, the hub logs it as 0x51 (the log has no
                        // length): the basic fields, then time of week, accuracy, fix type, RTK state
                        else if ((recordType == 0x50) || (recordType == 0x51))
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);

                            ushort gpsYear = inFile.ReadUInt16();
                            byte gpsMonth = inFile.ReadByte();
                            byte gpsDay = inFile.ReadByte();
                            byte gpsHour = inFile.ReadByte();
                            byte gpsMinute = inFile.ReadByte();
                            byte gpsSecond = inFile.ReadByte();
                            float latitude = inFile.ReadInt32() / 10000000.0F;
                            float longitude = inFile.ReadInt32() / 10000000.0F;
                            float course = inFile.ReadInt32() / 100000.0F; // u-blox heading is deg * 1e-5
                            float speed = (inFile.ReadInt32() / 1000.0F) * 2.23694F; // convert GPS meters/sec to MPH
                            byte SIV = inFile.ReadByte();
                            bool extended = recordType == 0x51;
                            float hAccMeters = 0.0F;
                            byte fixType = 0;
                            byte rtkState = 0;
                            uint? timeOfWeekMs = null;
                            if (extended)
                            {
                                // GPS time of week (ms) - not a channel (a float can't hold it to the
                                // ms), but its sub-second part pins the UTC anchor below
                                timeOfWeekMs = inFile.ReadUInt32();
                                hAccMeters = inFile.ReadUInt32() / 1000.0F; // mm -> m
                                fixType = inFile.ReadByte();
                                rtkState = inFile.ReadByte();
                            }
                            if (SIV > 0)
                            {
                                utcAnchor.Add(absTime, gpsYear, gpsMonth, gpsDay, gpsHour, gpsMinute, gpsSecond, timeOfWeekMs);
                                if (extended)
                                {
                                    AddGPSQualityPoint(dataLogger.runData[runIdx], runName, "GPS-HAcc", "GPS horizontal accuracy (m)", absTime, hAccMeters);
                                    AddGPSQualityPoint(dataLogger.runData[runIdx], runName, "GPS-Fix", "GPS fix type (0 none, 2 2D, 3 3D, 4 GNSS+DR)", absTime, fixType);
                                    AddGPSQualityPoint(dataLogger.runData[runIdx], runName, "GPS-RTK", "GPS RTK solution (0 none, 1 float, 2 fixed)", absTime, rtkState);
                                }
                                if (gpsDistanceValid)
                                {
                                    float gpsStepDist = GPSDistance(priorLatVal, priorLongVal, latitude, longitude);
                                    gpsDist += gpsStepDist;
                                }
                                priorLatVal = latitude;
                                priorLongVal = longitude;
                                gpsDistanceValid = true;
                                if (!dataLogger.runData[runIdx].channels.ContainsKey("Latitude"))
                                {
                                    dataLogger.runData[runIdx].AddChannel("Latitude", "GPS Latitude", "GPS", runName, 1.0F);
                                }
                                if (!dataLogger.runData[runIdx].channels.ContainsKey("Longitude"))
                                {
                                    dataLogger.runData[runIdx].AddChannel("Longitude", "GPS Longitude", "GPS", runName, 1.0F);
                                }
                                if (!dataLogger.runData[runIdx].channels.ContainsKey("Speed-GPS"))
                                {
                                    dataLogger.runData[runIdx].AddChannel("Speed-GPS", "GPS Speed", "GPS", runName, 1.0F);
                                }
                                if (!dataLogger.runData[runIdx].channels.ContainsKey("Heading-GPS"))
                                {
                                    dataLogger.runData[runIdx].AddChannel("Heading-GPS", "GPS Heading", "GPS", runName, 1.0F);
                                }
                                if (!dataLogger.runData[runIdx].channels.ContainsKey("Distance-GPS"))
                                {
                                    dataLogger.runData[runIdx].AddChannel("Distance-GPS", "GPS Distance", "GPS", runName, 1.0F);
                                }
                                if (!dataLogger.runData[runIdx].channels.ContainsKey("xDistance"))
                                {
                                    dataLogger.runData[runIdx].AddChannel("xDistance", "Distance-Time", "Calculated", runName, 1.0F);
                                }
                                if (!dataLogger.runData[runIdx].channels.ContainsKey("Distance"))
                                {
                                    dataLogger.runData[runIdx].AddChannel("Distance", "Time-Distance", "Calculated", runName, 1.0F);
                                }
                                dataLogger.runData[runIdx].channels["Latitude"].AddPoint(absTime, latitude);
                                dataLogger.runData[runIdx].channels["Longitude"].AddPoint(absTime, longitude);
                                dataLogger.runData[runIdx].channels["Speed-GPS"].AddPoint(absTime, speed);
                                dataLogger.runData[runIdx].channels["Heading-GPS"].AddPoint(absTime, course);
                                dataLogger.runData[runIdx].channels["Distance-GPS"].AddPoint(absTime, gpsDist);
                                hasGPS = true;
                            }
                        }
                        // IR Tire temp node (0x60-0x6F)
                        else if ((recordType >= 0x60) && (recordType <= 0x6F))
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);
                        }
                        // Shock travel (0x70-0x7F)
                        else if ((recordType >= 0x70) && (recordType <= 0x7F))
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);
                        }
                        // Wheel Speed node (4 groups - 0x80-0x83; 0x84-0x87; 0x88-0x8B; 0x8C-0x8F)
                        else if ((recordType >= 0x80) && (recordType <= 0x8F))
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            // conversion for 205/50R15 tires (874.18 revs/mile) with 4 magnets
                            float interval = inFile.ReadUInt32();
                            interval = (4118.139976F / 4.0F) / interval;
                            if (!float.IsInfinity(interval) && !float.IsNaN(interval))
                            {
                                channelName = "SPD_" + (recordType - 0x80).ToString();
                                if (!dataLogger.runData[runIdx].channels.ContainsKey(channelName))
                                {
                                    dataLogger.runData[runIdx].AddChannel(channelName, "Wheelspeed channel " + channelName, "SPD", runName, 1.0F);
                                }
                                dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);
                                dataLogger.runData[runIdx].channels[channelName].AddPoint(absTime, interval);
                            }
                        }
                        // Engine RPM (0x90): timestamp, averaged tach pulse period (us, 0 when
                        // stopped), rpm, shift light state (0 off, 1 shift, 2 redline), reserved
                        else if (recordType == 0x90)
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);

                            inFile.ReadUInt32(); // tach pulse period (us) - rpm already derived from it
                            ushort rpm = inFile.ReadUInt16();
                            byte shiftState = inFile.ReadByte();
                            inFile.ReadByte(); // reserved
                            AddEnginePoint(dataLogger.runData[runIdx], runName, "RPM", "Engine RPM", absTime, rpm);
                            AddEnginePoint(dataLogger.runData[runIdx], runName, "Shift", "Shift light (0 off, 1 shift, 2 redline)", absTime, shiftState);
                        }
                        // hardwired OBD-II node (YamuraNode_OBDII) - two 12-byte records starting with the
                        // timestamp: 0xA0 OBD-II reading (same layout as the Bluetooth node's 0xB0, the last
                        // byte is the responding ECU instead of reserved), 0xA1 status
                        else if ((recordType == 0xA0) || (recordType == 0xA1))
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);
                            RunData run = dataLogger.runData[runIdx];
                            if (recordType == 0xA0)
                            {
                                ReadObdReading(inFile, run, runName, absTime);
                            }
                            else
                            {
                                // state, supported PIDs, requests and replies in the last second, send failures, reserved
                                byte state = inFile.ReadByte();
                                inFile.ReadByte(); // configured PIDs the car supports - fixed for the session
                                inFile.ReadUInt16(); // requests - replies is the useful rate
                                ushort replies = inFile.ReadUInt16();
                                byte sendFailures = inFile.ReadByte();
                                inFile.ReadByte(); // reserved
                                AddGroupPoint(run, runName, "OBD", "OBD-State", "OBD-II link (0 starting, 1 polling, 2 car not answering)", absTime, state);
                                AddGroupPoint(run, runName, "OBD", "OBD-Rate", "OBD-II replies per second", absTime, replies);
                                AddGroupPoint(run, runName, "OBD", "OBD-SendFail", "OBD-II requests not sent in the last second (no ACK on the car bus)", absTime, sendFailures);
                            }
                        }
                        // Bluetooth node (YamuraNode_BT) - three 12-byte records, all starting with the timestamp:
                        // 0xB0 OBD-II reading, 0xB1 TPMS reading, 0xB2 link status
                        else if ((recordType >= 0xB0) && (recordType <= 0xB2))
                        {
                            absTime_uint = inFile.ReadUInt32();
                            absTime = absTime_uint / 1000.0F;
                            offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                            absTime -= offsetTime;
                            dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);
                            RunData run = dataLogger.runData[runIdx];
                            if (recordType == 0xB0)
                            {
                                ReadObdReading(inFile, run, runName, absTime);
                            }
                            else if (recordType == 0xB1)
                            {
                                // wheel, flags, pressure (0.1 kPa), temperature (0.1 C), battery %, RSSI
                                byte wheel = inFile.ReadByte();
                                byte flags = inFile.ReadByte();
                                ushort pressure = inFile.ReadUInt16();
                                short temperature = inFile.ReadInt16();
                                byte battery = inFile.ReadByte();
                                inFile.ReadSByte(); // RSSI - not a channel
                                if (wheel < TpmsWheelNames.Length)
                                {
                                    string prefix = "TPMS-" + TpmsWheelNames[wheel];
                                    string where = TpmsWheelNames[wheel] + " tire";
                                    AddGroupPoint(run, runName, "TPMS", prefix + "-Pressure", where + " pressure (psi)", absTime, pressure / 10.0F * KpaToPsi);
                                    if ((flags & TpmsFlagNoTemp) == 0)
                                    {
                                        AddGroupPoint(run, runName, "TPMS", prefix + "-Temp", where + " sensor temperature (F)", absTime, temperature / 10.0F * 9.0F / 5.0F + 32.0F);
                                    }
                                    if ((flags & TpmsFlagNoBattery) == 0)
                                    {
                                        AddGroupPoint(run, runName, "TPMS", prefix + "-Battery", where + " sensor battery (%)", absTime, battery);
                                    }
                                    AddGroupPoint(run, runName, "TPMS", prefix + "-Alarm", where + " sensor alarm (0 none, 1 alarm)", absTime, (flags & TpmsFlagAlarm) != 0 ? 1 : 0);
                                }
                            }
                            else
                            {
                                // OBD state, OBD RSSI, wheels heard (bit per wheel), ESP32 alive,
                                // OBD requests and replies in the last second
                                byte obdState = inFile.ReadByte();
                                inFile.ReadSByte(); // OBD RSSI - not a channel
                                byte tpmsSeen = inFile.ReadByte();
                                byte espAlive = inFile.ReadByte();
                                inFile.ReadUInt16(); // OBD requests - replies is the useful rate
                                ushort obdReplies = inFile.ReadUInt16();
                                AddGroupPoint(run, runName, "BT", "BT-OBD-State", "OBD link (0 off, 1 searching, 2 init, 3 polling, 4 car not answering)", absTime, obdState);
                                AddGroupPoint(run, runName, "BT", "BT-OBD-Rate", "OBD replies per second", absTime, obdReplies);
                                AddGroupPoint(run, runName, "BT", "BT-TPMS-Seen", "TPMS wheels heard in the last minute (bits: 1 FL, 2 FR, 4 RL, 8 RR)", absTime, tpmsSeen);
                                AddGroupPoint(run, runName, "BT", "BT-Alive", "Bluetooth co-processor running (0 no, 1 yes)", absTime, espAlive);
                            }
                        }
                        // length-prefixed record (0xE0): CAN id, length, payload. Its size is in the record, so
                        // a CAN id this version doesn't decode is skipped without losing the place in the file
                        else if (recordType == VariableRecordType)
                        {
                            byte canId = inFile.ReadByte();
                            byte length = inFile.ReadByte();
                            byte[] payload = inFile.ReadBytes(length);
                            if (payload.Length < length)
                            {
                                throw new EndOfStreamException();
                            }
                            switch (canId)
                            {
                                // A2D node mask message (CAN 0x30-0x3F, low nibble = node number)
                                case >= 0x30 and <= 0x3F when payload.Length >= AdMaskHeaderSize:
                                    absTime_uint = BitConverter.ToUInt32(payload, 0);
                                    absTime = absTime_uint / 1000.0F;
                                    offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                                    absTime -= offsetTime;
                                    dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);
                                    ReadAdMaskMessage(payload, canId - 0x30, dataLogger.runData[runIdx], runName, absTime, channelSetups, adChannelNames);
                                    break;
                                // GPS-RTK node status: its ESP32 NTRIP bridge, once a second
                                case RtkStatusCanId when payload.Length >= RtkStatusSize:
                                    absTime_uint = BitConverter.ToUInt32(payload, 0);
                                    absTime = absTime_uint / 1000.0F;
                                    offsetTime = offsetTime < 0.0F ? absTime : offsetTime;
                                    absTime -= offsetTime;
                                    dataLogger.runData[runIdx].channels["Time"].AddPoint(absTime, absTime);
                                    ReadRtkStatus(payload, dataLogger.runData[runIdx], runName, absTime);
                                    break;
                                // hub metadata - text lines, written when logging starts (ahead of the data)
                                case HubMetadataCanId:
                                    ChannelSetup.ParseMetadataLine(Encoding.UTF8.GetString(payload), channelSetups);
                                    break;
                                default:
                                    skippedVariableRecords.TryGetValue(canId, out int skipped);
                                    skippedVariableRecords[canId] = skipped + 1;
                                    break;
                            }
                        }
                        // unknown message - ignored
                        if (timestampSet.Add(absTime))
                        {
                            timestamps.Add(absTime);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (ex is EndOfStreamException)
                        {
                            Log?.Invoke($"ReadYL5File: read log file {fileName}");
                        }
                        else
                        {
                            Log?.Invoke($"ReadYL5File: error reading record from {fileName}: {ex.Message}");
                        }
                        break;
                    }
                }
            }

            dataLogger.runData[runIdx].GpsUtcOffsetSeconds = utcAnchor.Estimate();

            foreach (var skipped in skippedVariableRecords)
            {
                AppendParseError(errStr, $"ReadYL5File: {fileName}: skipped {skipped.Value} record(s) from CAN id 0x{skipped.Key:X2} - not supported by this version of YamuraView");
            }

            // interpolate for all times between GPS distance points - actual GPS distance points at
            // 10Hz are sparse compared to sensor data
            if (hasGPS && (timestamps.Count > 1))
            {
                // O(1)-indexed views of the GPS distance points - ElementAt on the
                // SortedList itself walks its enumerator O(index) deep on every call,
                // which made this whole block O(n^2) per file
                IList<float> gpsTimes = dataLogger.runData[runIdx].channels["Distance-GPS"].dataPoints.Keys;
                IList<float> gpsDists = dataLogger.runData[runIdx].channels["Distance-GPS"].dataPoints.Values;
                int[] gpsDistIdx = new int[2] { -1, 0 };
                float[] distRange = new float[3] { 0.0F, 0.0F, 0.0F };
                float[] timeRange = new float[3] { 0.0F, 0.0F, 0.0F };
                float interpolateDist;
                timeRange[0] = 0.0F;
                timeRange[1] = gpsTimes[0];
                timeRange[2] = timeRange[1] - timeRange[0];
                distRange[0] = 0.0F;
                distRange[1] = gpsDists[0];
                distRange[2] = distRange[1] - distRange[0];
                // first distance/time point is 0, 0
                dataLogger.runData[runIdx].channels["xDistance"].AddPoint(0.0F, 0.0F);
                dataLogger.runData[runIdx].channels["Distance"].AddPoint(0.0F, 0.0F);
                for (int timestampIdx = 0; timestampIdx < timestamps.Count; timestampIdx++)
                {
                    // data before first GPS point
                    if (timestamps[timestampIdx] < gpsTimes[0])
                    {
                        if (!dataLogger.runData[runIdx].channels["xDistance"].dataPoints.ContainsKey(0.0F))
                        {
                            dataLogger.runData[runIdx].channels["xDistance"].AddPoint(0.0F, timestamps[timestampIdx]);
                        }
                        dataLogger.runData[runIdx].channels["Distance"].AddPoint(timestamps[timestampIdx], 0.0F);
                        continue;
                    }
                    // add known GPS point, no interpolation required - update data range for interpolation
                    else if (dataLogger.runData[runIdx].channels["Distance-GPS"].dataPoints.ContainsKey(timestamps[timestampIdx]))
                    {
                        if (!dataLogger.runData[runIdx].channels["xDistance"].dataPoints.ContainsKey(dataLogger.runData[runIdx].channels["Distance-GPS"].dataPoints[timestamps[timestampIdx]]))
                        {
                            dataLogger.runData[runIdx].channels["xDistance"].AddPoint(
                                                                 dataLogger.runData[runIdx].channels["Distance-GPS"].dataPoints[timestamps[timestampIdx]],
                                                                 timestamps[timestampIdx]);
                        }
                        dataLogger.runData[runIdx].channels["Distance"].AddPoint(
                                                             timestamps[timestampIdx],
                                                             dataLogger.runData[runIdx].channels["Distance-GPS"].dataPoints[timestamps[timestampIdx]]);
                        // reset gps point range for interpolation
                        gpsDistIdx[0]++;
                        if (gpsDistIdx[1] < gpsTimes.Count - 1)
                        {
                            gpsDistIdx[1]++;
                        }
                        timeRange[0] = gpsTimes[gpsDistIdx[0]];
                        timeRange[1] = gpsTimes[gpsDistIdx[1]];
                        timeRange[2] = timeRange[1] - timeRange[0];
                        distRange[0] = gpsDists[gpsDistIdx[0]];
                        distRange[1] = gpsDists[gpsDistIdx[1]];
                        distRange[2] = distRange[1] - distRange[0];
                        continue;
                    }
                    // data after end of GPS data, add last known distance
                    else if (gpsDistIdx[0] == gpsDistIdx[1])
                    {
                        if (!dataLogger.runData[runIdx].channels["xDistance"].dataPoints.ContainsKey(gpsDists[gpsDistIdx[0]]))
                        {
                            dataLogger.runData[runIdx].channels["xDistance"].AddPoint(
                                 gpsDists[gpsDistIdx[0]],
                                 gpsTimes[gpsDistIdx[0]]);
                        }
                        dataLogger.runData[runIdx].channels["Distance"].AddPoint(
                             gpsTimes[gpsDistIdx[0]],
                             gpsDists[gpsDistIdx[0]]);
                        continue;
                    }
                    // time between 2 known distances - interpolate to get distance at time
                    interpolateDist = distRange[0] + (distRange[2] * ((timestamps[timestampIdx] - timeRange[0]) / timeRange[2]));
                    if (!dataLogger.runData[runIdx].channels["xDistance"].dataPoints.ContainsKey(interpolateDist))
                    {
                        dataLogger.runData[runIdx].channels["xDistance"].AddPoint(interpolateDist, timestamps[timestampIdx]);
                    }
                    dataLogger.runData[runIdx].channels["Distance"].AddPoint(timestamps[timestampIdx], interpolateDist);
                }
            }

            AddTotalGChannel(dataLogger.runData[runIdx]);
            dataLogger.runData[runIdx].AddChannel("DeltaTime", "DeltaTime", "Calculated", dataLogger.runData[runIdx].runName, 1.0F);

            // automatic alignment disabled - runs are aligned through the Align Runs wizard
            // after each load (see MainPage.AlignNewRunsAsync). AlignGPS/AlignTime kept for now.
            //AlignGPS(dataLogger);
            //AlignTime(dataLogger);

            // A2D mask ports took their overrides as they were created
            ApplyChannelOverrides(dataLogger.runData[runIdx], adChannelNames.Keys);
            return errStr.ToString();
        }

        /// <summary>
        /// very specific NMEA parser for the output from Sparkfun QWIIC GPS breakout - see the
        /// Titan datasheet for more info. Handles GGA/RMC/VTG; GSA/GSV are recognized and skipped.
        /// </summary>
        public bool ParseGPS_NMEA(BinaryReader inFile, out string date, out int hr, out int min, out float sec, out float lat, out string ns, out float lng, out string ew, out float hd, out float speed, out int sat, ref StringBuilder errStr)
        {
            bool rVal;
            int utcHour = -1;
            int utcMin = -1;
            int utcSec = -1;
            int utcmSec = -1;
            int latDeg = -1;
            int latMin = -1;
            int latMinDecimal = -1;
            int longDeg = -1;
            int longMin = -1;
            int longMinDecimal = -1;
            int satellites = -1;
            float speedKnotsPH = 0.0F;
            float speedKmPH = 0.0F;
            float heading = 0.0F;
            string dateStr = "";
            string nsIndication = "";
            string ewIndication = "";
            lat = 0.0F;
            ns = "X";
            lng = 0.0F;
            ew = "X";
            hd = 0.0F;
            speed = 0.0F;
            sat = 0;
            date = "xx/xx/xxxx";
            hr = 0;
            min = 0;
            sec = 0F;

            char c;
            string dataSentence;
            // sentence always begins with '$', ends with 0x0D - except when it doesn't, since
            // sometimes the '$' gets dropped
            while ((inFile.PeekChar() == '$') || (inFile.PeekChar() == 'G'))
            {
                dataSentence = "";
                c = inFile.ReadChar();
                while (c != 0x0D)
                {
                    dataSentence += c;
                    c = (char)inFile.ReadByte();
                }
                // malformed, no '*'
                if (dataSentence.IndexOf('*') < 0)
                {
                    AppendParseError(errStr, $"malformed NMEA sentance - missing '*' {dataSentence}");
                    continue;
                }
                int receivedChecksum;
                // check for malformed, illegal char in hex value
                try
                {
                    receivedChecksum = Convert.ToInt32(dataSentence.Substring(dataSentence.IndexOf('*') + 1), 16);
                }
                catch (Exception ex)
                {
                    AppendParseError(errStr, $"error reading checksum from NMEA sentance {dataSentence}: {ex.Message}");
                    continue;
                }
                // calculate checksum for characters between $ and *
                int calculatedChecksum = 0;
                int charIdx = 1;
                while (dataSentence[charIdx] != '*')
                {
                    calculatedChecksum ^= Convert.ToByte(dataSentence[charIdx]);
                    charIdx++;
                }
                // bad checksum - skip this sentence
                if (calculatedChecksum != receivedChecksum)
                {
                    AppendParseError(errStr, $"checksum mismatch read 0x{receivedChecksum:X} calculated 0x{calculatedChecksum:X} for NMEA sentance {dataSentence}");
                    continue;
                }

                string[] words = dataSentence.Split(new char[] { ',' });
                try
                {
                    // GGA - Time, position and fix type data.
                    if (dataSentence.StartsWith("$GPGGA") || dataSentence.StartsWith("$GNGGA"))
                    {
                        utcHour = Convert.ToInt32(words[1].Substring(0, 2));
                        utcMin = Convert.ToInt32(words[1].Substring(2, 2));
                        utcSec = Convert.ToInt32(words[1].Substring(4, 2));
                        utcmSec = Convert.ToInt32(words[1].Substring(7, 3));

                        latDeg = Convert.ToInt32(words[2].Substring(0, 2));
                        latMin = Convert.ToInt32(words[2].Substring(2, 2));
                        latMinDecimal = Convert.ToInt32(words[2].Substring(5, 4));

                        nsIndication = words[3];

                        longDeg = Convert.ToInt32(words[4].Substring(0, 3));
                        longMin = Convert.ToInt32(words[4].Substring(3, 2));
                        longMinDecimal = Convert.ToInt32(words[4].Substring(6, 4));

                        ewIndication = words[5];

                        satellites = Convert.ToInt32(words[7]);
                    }
                    // RMC - Time, date, position, course and speed data.
                    else if (dataSentence.StartsWith("$GPRMC") || dataSentence.StartsWith("$GNRMC"))
                    {
                        utcHour = Convert.ToInt32(words[1].Substring(0, 2));
                        utcMin = Convert.ToInt32(words[1].Substring(2, 2));
                        utcSec = Convert.ToInt32(words[1].Substring(4, 2));
                        utcmSec = Convert.ToInt32(words[1].Substring(7, 3));

                        latDeg = Convert.ToInt32(words[3].Substring(0, 2));
                        latMin = Convert.ToInt32(words[3].Substring(2, 2));
                        latMinDecimal = Convert.ToInt32(words[3].Substring(5, 4));

                        nsIndication = words[4];

                        longDeg = Convert.ToInt32(words[5].Substring(0, 3));
                        longMin = Convert.ToInt32(words[5].Substring(3, 2));
                        longMinDecimal = Convert.ToInt32(words[5].Substring(6, 4));

                        ewIndication = words[6];

                        speedKnotsPH = Convert.ToSingle(words[7]);
                        heading = Convert.ToSingle(words[8]);
                        dateStr = words[9];
                    }
                    // VTG - Course and speed information relative to the ground.
                    else if (dataSentence.StartsWith("$GPVTG") || dataSentence.StartsWith("$GNVTG"))
                    {
                        heading = Convert.ToSingle(words[1]);
                        speedKnotsPH = Convert.ToSingle(words[5]);
                        speedKmPH = Convert.ToSingle(words[7]);
                    }
                    // GSA/GSV - recognized, intentionally skipped
                    else if (dataSentence.StartsWith("$GPGSA") || dataSentence.StartsWith("$GLGSA") ||
                             dataSentence.StartsWith("$GPGSV") || dataSentence.StartsWith("$GLGSV"))
                    {
                    }
                    else
                    {
                        AppendParseError(errStr, "ignored unknown/deformed NMEA sentance");
                    }
                }
                catch (Exception e)
                {
                    AppendParseError(errStr, $"ParseNMEA error reading sentence from {dataSentence} error: {e.Message}");
                }
            }
            if (latDeg == -1)
            {
                rVal = false;
            }
            else
            {
                rVal = true;
                if (dateStr.Length < 6)
                {
                    AppendParseError(errStr, $"ParseNMEA bad date string {dateStr}");
                    date = "xx/xx/xxxx";
                }
                else
                {
                    date = dateStr.Substring(2, 2) + "/" + dateStr.Substring(0, 2) + "/20" + dateStr.Substring(4, 2);
                }
                hr = utcHour;
                min = utcMin;
                sec = utcSec + utcmSec / 1000.0F;

                lat = latDeg + (latMin + (latMinDecimal / 10000.0F)) / 60.0F;
                ns = nsIndication;
                lng = longDeg + (longMin + (longMinDecimal / 10000.0F)) / 60.0F;
                ew = ewIndication;
                hd = heading;
                if ((speedKmPH == -1.0F) && (speedKnotsPH != -1.0F))
                {
                    speedKmPH = speedKnotsPH * 1.852F;
                }
                speed = speedKmPH;
                sat = satellites;
            }
            return rVal;
        }

        public string GetFileName(string filePath, bool includeExtension)
        {
            string fileName = Path.GetFileName(filePath);
            if (!includeExtension)
            {
                fileName = Path.GetFileNameWithoutExtension(filePath);
            }
            return fileName;
        }

        /// <summary>
        /// Aligns the most recently added run's distance offset to the first run using GPS data:
        /// finds the closest-matching lat/long point between the two runs and offsets distance
        /// so both runs read the same distance at that point.
        /// </summary>
        public void AlignGPS(DataLogger dataLogger)
        {
            if ((dataLogger.runData.Count() <= 1) || !DistanceAlign)
            {
                return;
            }
            float minDistanceBetweenPositions = float.MaxValue;
            float distanceOffset = 0.0F;
            float alignDistance = 0.0F;
            float distance1;
            float distance2 = 0.0F;
            int lastRunIdx = dataLogger.runData.Count - 1;
            bool distanceOffsetSet = false;
            int gpsIndexErrorCount = 0;
            // GPS points from first data set
            for (int gps1Idx = 0; gps1Idx < dataLogger.runData[0].channels["Latitude"].DataPoints.Count; gps1Idx++)
            {
                float gpsLat1 = dataLogger.runData[0].channels["Latitude"].DataPoints.ElementAt(gps1Idx).Value;
                float gpsLong1 = dataLogger.runData[0].channels["Longitude"].DataPoints.ElementAt(gps1Idx).Value;
                distance1 = dataLogger.runData[0].channels["Distance-GPS"].DataPoints.ElementAt(gps1Idx).Value;
                // GPS points from last added data set
                for (int gps2Idx = 0; gps2Idx < dataLogger.runData[lastRunIdx].channels["Latitude"].DataPoints.Count; gps2Idx++)
                {
                    float gpsLat2, gpsLong2;
                    try
                    {
                        gpsLat2 = dataLogger.runData[lastRunIdx].channels["Latitude"].DataPoints.ElementAt(gps2Idx).Value;
                        gpsLong2 = dataLogger.runData[lastRunIdx].channels["Longitude"].DataPoints.ElementAt(gps2Idx).Value;
                        distance2 = dataLogger.runData[lastRunIdx].channels["Distance-GPS"].DataPoints.ElementAt(gps2Idx).Value;
                    }
                    catch
                    {
                        // logged once, in aggregate, below the loop - this runs in a tight O(n^2) loop
                        gpsIndexErrorCount++;
                        continue;
                    }
                    float distanceBetweenPositions = GPSDistance(gpsLat1, gpsLong1, gpsLat2, gpsLong2);
                    if (distanceBetweenPositions < minDistanceBetweenPositions)
                    {
                        minDistanceBetweenPositions = distanceBetweenPositions;
                        if (minDistanceBetweenPositions == 0.0F)
                        {
                            if (!distanceOffsetSet)
                            {
                                distanceOffset = distance1 - distance2;
                                alignDistance = distance1;
                                distanceOffsetSet = true;
                            }
                            break;
                        }
                    }
                }
                if (distanceOffsetSet)
                {
                    break;
                }
            }
            dataLogger.runData[lastRunIdx].DistanceOffset = distanceOffset;
            if (distanceOffsetSet)
            {
                // remember where (in aligned distance space) the runs were matched up -
                // Delta-T only computes from this point on
                dataLogger.DistanceAlignPoint = alignDistance + dataLogger.runData[0].DistanceOffset;
            }
            if (gpsIndexErrorCount > 0)
            {
                Log?.Invoke($"AlignGPS: skipped {gpsIndexErrorCount} mismatched GPS data point index(es).");
            }
        }

        /// <summary>
        /// Aligns the most recently added run's time offset to the first run: the first
        /// threshold-crossing on <see cref="TimeAlignChannel"/> is assumed to be the start of the run.
        /// GPS data can't align time since there may be holds after the first matching location point.
        /// </summary>
        public void AlignTime(DataLogger dataLogger)
        {
            if (!TimeAlign || dataLogger.runData.Count == 0)
            {
                return;
            }

            // find threshold-crossing time for each run
            List<float> crossingTimes = new List<float>();
            foreach (RunData dataSet in dataLogger.runData)
            {
                float crossing = float.NaN;
                if (!dataSet.channels.ContainsKey(TimeAlignChannel))
                {
                    crossingTimes.Add(float.NaN);
                    continue;
                }
                float prev = float.NaN;
                foreach (KeyValuePair<float, float> pt in dataSet.channels[TimeAlignChannel].DataPoints)
                {
                    float val = pt.Value;
                    if (!float.IsNaN(prev))
                    {
                        bool crossed = TimeAlignRisingEdge
                            ? (prev < TimeAlignThreshold && val >= TimeAlignThreshold)
                            : (prev > TimeAlignThreshold && val <= TimeAlignThreshold);
                        if (crossed)
                        {
                            crossing = pt.Key;
                            break;
                        }
                    }
                    prev = val;
                }
                crossingTimes.Add(crossing);
            }

            // use run 0's crossing as reference; skip runs where channel is missing or never crossed
            float reference = crossingTimes[0];
            if (float.IsNaN(reference))
            {
                return;
            }

            for (int i = 0; i < dataLogger.runData.Count; i++)
            {
                if (!float.IsNaN(crossingTimes[i]))
                {
                    dataLogger.runData[i].TimeOffset = reference - crossingTimes[i];
                }
            }
        }

        /// <summary>
        /// great circle (haversine) distance between 2 lat/long points, in feet.
        /// </summary>
        public float GPSDistance(float lat1Deg, float long1Deg, float lat2Deg, float long2Deg)
        {
            double R = 6371e3F; // meters
            R *= 3.28084; // feet
            double phi1 = DegreesToRadians(lat1Deg);
            double phi2 = DegreesToRadians(lat2Deg);
            double long1 = DegreesToRadians(long1Deg);
            double long2 = DegreesToRadians(long2Deg);
            double delta_phi = phi2 - phi1;
            double delta_lambda = long2 - long1;

            double a = Math.Pow(Math.Sin(delta_phi / 2), 2) +
                       Math.Cos(phi1) * Math.Cos(phi2) *
                       Math.Pow(Math.Sin(delta_lambda / 2), 2);
            double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));

            double d = R * c;
            return (float)d;
        }

        private float DegreesToRadians(double deg)
        {
            double rad = (deg * Math.PI) / 180.0;
            return (float)rad;
        }
    }
}

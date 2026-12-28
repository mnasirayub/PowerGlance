// Models and pure logic (no device I/O, no UI). Everything here is covered by SelfTest.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace PowerGlance
{
    public enum Kind { Other, Mouse, Keyboard, Headphones, Gamepad, Pen, Phone }

    /// <summary>What a provider reports about one device during one scan.</summary>
    public sealed class Reading
    {
        public string Id;
        public string Name;
        public Kind Kind;
        public int? Percent;      // exact level, when the device gives one
        public string Coarse;     // "Low", "Medium"... for devices that only report steps
        public bool Charging;
        public string Source;     // shown to the user: "Bluetooth", "USB receiver"
        public bool MayStick;     // this firmware is known to freeze its level

        public bool HasLevel { get { return Percent.HasValue || Coarse != null; } }

        /// <summary>How full to draw the gauge, 0..1.</summary>
        public double Fill { get { return Percent.HasValue ? Percent.Value / 100.0 : Levels.CoarseFill(Coarse); } }
    }

    public static class Levels
    {
        public static readonly string[] CoarseNames = { "Empty", "Low", "Medium", "Full" };

        public static double CoarseFill(string name)
        {
            switch (name) { case "Empty": return 0.05; case "Low": return 0.2; case "Medium": return 0.6; case "Full": return 1; default: return 0; }
        }

        /// <summary>0 = fine, 1 = low, 2 = critical.</summary>
        public static int Severity(double fill, int alertAt)
        {
            double percent = Math.Round(fill * 100);
            if (percent <= alertAt / 2) return 2;
            return percent <= alertAt ? 1 : 0;
        }
    }

    public struct HistoryPoint
    {
        public DateTime Time;
        public int Percent;
        public HistoryPoint(DateTime time, int percent) { Time = time; Percent = percent; }
    }

    public static class Forecast
    {
        /// <summary>Points since the battery was last charged or replaced.</summary>
        public static List<HistoryPoint> CurrentRun(IList<HistoryPoint> points)
        {
            int start = 0;
            for (int i = 1; i < points.Count; i++)
                if (points[i].Percent > points[i - 1].Percent + 4) start = i;
            return points.Skip(start).ToList();
        }

        /// <summary>Time left at the observed rate, or null while there is too little evidence.</summary>
        public static TimeSpan? TimeLeft(IList<HistoryPoint> points, DateTime now)
        {
            List<HistoryPoint> run = CurrentRun(points);
            if (run.Count < 2) return null;
            int drop = run[0].Percent - run[run.Count - 1].Percent;
            double hours = (now - run[0].Time).TotalHours;
            if (drop < 3 || hours < 2) return null;
            double left = run[run.Count - 1].Percent / (drop / hours);
            return TimeSpan.FromHours(Math.Min(left, 24 * 730));
        }

        public static string Describe(TimeSpan left)
        {
            if (left.TotalHours < 1) return "Less than an hour left";
            if (left.TotalHours < 36) return Count(left.TotalHours, "hour");
            if (left.TotalDays < 60) return Count(left.TotalDays, "day");
            return Count(left.TotalDays / 30, "month");
        }

        private static string Count(double value, string unit)
        {
            int n = (int)Math.Round(value);
            return "About " + n + " " + unit + (n == 1 ? "" : "s") + " left";
        }
    }

    /// <summary>Decides when a low-battery notification is due: once per threshold, re-armed by charging.</summary>
    public sealed class AlertTracker
    {
        private int lastAlerted = int.MaxValue;

        public bool Update(int percent, bool charging, int alertAt)
        {
            if (charging || percent > alertAt + 5) { lastAlerted = int.MaxValue; return false; }
            int crossed = int.MaxValue;
            foreach (int t in new[] { alertAt, alertAt / 2, 5 })
                if (percent <= t && t < crossed) crossed = t;
            if (crossed >= lastAlerted) return false;
            lastAlerted = crossed;
            return true;
        }
    }

    /// <summary>A device as the app remembers it between scans and restarts.</summary>
    public sealed class DeviceRecord
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string CustomName { get; set; }
        public Kind Kind { get; set; }
        public int? Percent { get; set; }
        public string Coarse { get; set; }
        public bool Charging { get; set; }
        public string Source { get; set; }
        public bool MayStick { get; set; }
        public DateTime LastSeen { get; set; }

        [ScriptIgnore] public bool Online;
        [ScriptIgnore] public List<HistoryPoint> History = new List<HistoryPoint>();
        [ScriptIgnore] public readonly AlertTracker Alerts = new AlertTracker();

        [ScriptIgnore] public string DisplayName { get { return string.IsNullOrWhiteSpace(CustomName) ? Name : CustomName; } }
        [ScriptIgnore] public double Fill { get { return Percent.HasValue ? Percent.Value / 100.0 : Levels.CoarseFill(Coarse); } }
        [ScriptIgnore] public string LevelText { get { return Percent.HasValue ? Percent.Value + "%" : Coarse; } }

        public string Describe(DateTime now)
        {
            if (!Online) return "Asleep or off, last read " + When(LastSeen, now);
            if (Charging) return "Charging";
            TimeSpan? left = Percent.HasValue ? Forecast.TimeLeft(History, now) : null;
            return left.HasValue ? Forecast.Describe(left.Value) : Source;
        }

        /// <summary>One sentence on how the level has moved, for the expanded view.</summary>
        public string Trend(DateTime now)
        {
            if (!Percent.HasValue) return "This device only reports empty, low, medium or full.";
            List<HistoryPoint> run = Forecast.CurrentRun(History);
            if (run.Count == 0) return "";
            HistoryPoint first = run[0], last = run[run.Count - 1];
            if (MayStick && (now - last.Time).TotalDays > 14)
                return "Level hasn't changed since " + When(last.Time, now) + ". This receiver can get stuck on one value, so check it with a fresh battery.";
            if (first.Percent > last.Percent) return "Down from " + first.Percent + "% since " + When(first.Time, now) + ".";
            return "Tracking since " + When(first.Time, now) + ". Time left appears once the level drops by 3%.";
        }

        public static string When(DateTime time, DateTime now)
        {
            return time.Date == now.Date ? time.ToString("HH:mm", CultureInfo.InvariantCulture) : time.ToString("d MMM", CultureInfo.InvariantCulture);
        }
    }

    public sealed class SavedState
    {
        public int AlertAt { get; set; }
        public List<DeviceRecord> Devices { get; set; }
        public SavedState() { AlertAt = 20; Devices = new List<DeviceRecord>(); }
    }

    /// <summary>Known devices, settings and history, kept in one folder on this computer.</summary>
    public sealed class Store
    {
        private const int ForgetAfterDays = 30;
        private readonly string folder;
        public SavedState State = new SavedState();
        public DateTime? LastScan;
        public List<Reading> Silent = new List<Reading>(); // connected, but no battery level available

        public Store(string folder) { this.folder = folder; Load(); }

        public string HistoryFile { get { return Path.Combine(folder, "history.csv"); } }
        private string StateFile { get { return Path.Combine(folder, "state.json"); } }

        /// <summary>Lowest battery first; devices that are off go last.</summary>
        public List<DeviceRecord> Sorted()
        {
            return State.Devices.OrderByDescending(d => d.Online).ThenBy(d => d.Fill).ThenBy(d => d.DisplayName).ToList();
        }

        /// <summary>Merges a scan into the records and returns the devices that need a low-battery alert.</summary>
        public List<DeviceRecord> Apply(IList<Reading> readings, DateTime now)
        {
            var due = new List<DeviceRecord>();
            foreach (DeviceRecord d in State.Devices) d.Online = false;
            foreach (Reading r in readings.Where(x => x.HasLevel))
            {
                DeviceRecord d = State.Devices.FirstOrDefault(x => x.Id == r.Id);
                if (d == null) { d = new DeviceRecord { Id = r.Id }; State.Devices.Add(d); }
                d.Name = r.Name ?? d.Name ?? "Wireless device"; d.Kind = r.Kind; d.Percent = r.Percent; d.Coarse = r.Coarse; d.Charging = r.Charging;
                d.Source = r.Source; d.MayStick = r.MayStick; d.LastSeen = now; d.Online = true;
                if (r.Percent.HasValue && (d.History.Count == 0 || d.History[d.History.Count - 1].Percent != r.Percent.Value))
                {
                    d.History.Add(new HistoryPoint(now, r.Percent.Value));
                    AppendHistory(d.Id, now, r.Percent.Value);
                }
                if (d.Alerts.Update((int)Math.Round(d.Fill * 100), d.Charging, State.AlertAt)) due.Add(d);
            }
            // A sleeping device that is already on the list does not need a second "no level" line.
            Silent = readings.Where(x => !x.HasLevel && !State.Devices.Any(d => SameReceiver(d.Id, x.Id))).ToList();
            State.Devices.RemoveAll(d => (now - d.LastSeen).TotalDays > ForgetAfterDays);
            LastScan = now;
            Save();
            return due;
        }

        /// <summary>True when a silent receiver belongs to a device that is already listed.</summary>
        internal static bool SameReceiver(string deviceId, string silentId)
        {
            const string logitech = "usb-046D:";
            return deviceId == silentId || (silentId.StartsWith(logitech) && deviceId.StartsWith("logi-" + silentId.Substring(logitech.Length) + "-"));
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(folder);
                string temp = StateFile + ".tmp";
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(State), Encoding.UTF8);
                if (File.Exists(StateFile)) File.Replace(temp, StateFile, null); else File.Move(temp, StateFile);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void Load()
        {
            try
            {
                if (File.Exists(StateFile))
                    State = new JavaScriptSerializer().Deserialize<SavedState>(File.ReadAllText(StateFile)) ?? new SavedState();
            }
            catch (Exception ex) { if (!(ex is IOException || ex is ArgumentException || ex is InvalidOperationException)) throw; State = new SavedState(); }
            if (State.Devices == null) State.Devices = new List<DeviceRecord>();
            State.Devices.RemoveAll(d => d == null || d.Id == null || (!d.Percent.HasValue && d.Coarse == null)); // incomplete entries
            if (State.AlertAt < 5 || State.AlertAt > 50) State.AlertAt = 20;
            foreach (DeviceRecord d in State.Devices) d.LastSeen = d.LastSeen.ToLocalTime(); // the serializer returns UTC

            try
            {
                if (!File.Exists(HistoryFile)) return;
                foreach (string line in File.ReadAllLines(HistoryFile))
                {
                    string id; HistoryPoint point;
                    if (!TryParseHistory(line, out id, out point)) continue;
                    DeviceRecord d = State.Devices.FirstOrDefault(x => x.Id == id);
                    if (d != null) d.History.Add(point);
                }
            }
            catch (IOException) { }
        }

        public static bool TryParseHistory(string line, out string id, out HistoryPoint point)
        {
            id = null; point = new HistoryPoint();
            string[] parts = line.Split(',');
            DateTime time; int percent;
            if (parts.Length != 3) return false;
            if (!DateTime.TryParseExact(parts[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) return false;
            if (!int.TryParse(parts[2], out percent) || percent < 0 || percent > 100) return false;
            id = parts[1]; point = new HistoryPoint(time, percent);
            return true;
        }

        private void AppendHistory(string id, DateTime now, int percent)
        {
            try
            {
                Directory.CreateDirectory(folder);
                bool isNew = !File.Exists(HistoryFile);
                using (var w = new StreamWriter(HistoryFile, true, Encoding.UTF8))
                {
                    if (isNew) w.WriteLine("time,device,percent");
                    w.WriteLine(now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "," + id + "," + percent);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Byte formats of the vendor protocols. All requests here only read.</summary>
    public static class Wire
    {
        // ---- 2.4G receivers with usage page FFB5 / report B5 (A4Tech, Inphic) ----
        public static byte[] FfB5Query() { return new byte[] { 0xB5, 0x01, 0, 0, 0, 0, 0, 0 }; }

        public static int? ParseFfB5(byte[] r, int length)
        {
            if (r == null || length < 4 || r[0] != 0xB5 || r[1] != 0x01 || r[2] != 0x01 || r[3] > 100) return null;
            return r[3];
        }

        // ---- Razer: 90-byte feature report, sent with a leading report ID of 0 ----
        public const int RazerLength = 91;

        public static byte[] RazerRequest(byte transaction, byte command)
        {
            var b = new byte[RazerLength];
            b[2] = transaction; b[6] = 2; b[7] = 0x07; b[8] = command;
            b[89] = RazerChecksum(b);
            return b;
        }

        public static byte RazerChecksum(byte[] b)
        {
            byte crc = 0;
            for (int i = 3; i <= 88; i++) crc ^= b[i];
            return crc;
        }

        public static bool RazerOk(byte[] b, byte command)
        {
            return b[1] == 0x02 && b[7] == 0x07 && b[8] == command && b[89] == RazerChecksum(b);
        }

        public static int RazerPercent(byte raw) { return (int)Math.Round(raw * 100.0 / 255); }

        // ---- Logitech HID++ 2.0 ----
        public const byte LogiSoftwareId = 0x0B;

        public static byte[] LogiRequest(bool longReport, byte device, byte feature, byte function, params byte[] args)
        {
            var b = new byte[longReport ? 20 : 7];
            b[0] = (byte)(longReport ? 0x11 : 0x10); b[1] = device; b[2] = feature; b[3] = (byte)((function << 4) | LogiSoftwareId);
            Array.Copy(args, 0, b, 4, args.Length);
            return b;
        }

        /// <summary>1 = the answer to this request, -1 = an error for it, 0 = unrelated traffic.</summary>
        public static int LogiMatch(byte[] r, int length, byte[] request)
        {
            if (length < 7 || (r[0] != 0x10 && r[0] != 0x11) || r[1] != request[1]) return 0;
            if (r[2] == request[2] && r[3] == request[3]) return 1;
            if ((r[2] == 0x8F || r[2] == 0xFF) && r[3] == request[2] && r[4] == request[3]) return -1;
            return 0;
        }

        public static bool LogiCharging(byte status) { return status >= 1 && status <= 4; }

        private static readonly int[,] LogiVoltage = {
            { 4186, 100 }, { 4067, 90 }, { 3989, 80 }, { 3922, 70 }, { 3859, 60 }, { 3811, 50 }, { 3778, 40 },
            { 3751, 30 }, { 3717, 20 }, { 3671, 10 }, { 3646, 5 }, { 3579, 2 }, { 3500, 0 } };

        public static int VoltagePercent(int millivolts)
        {
            int last = LogiVoltage.GetLength(0) - 1;
            if (millivolts >= LogiVoltage[0, 0]) return 100;
            if (millivolts <= LogiVoltage[last, 0]) return 0;
            int i = 0;
            while (millivolts < LogiVoltage[i + 1, 0]) i++;
            double part = (double)(millivolts - LogiVoltage[i + 1, 0]) / (LogiVoltage[i, 0] - LogiVoltage[i + 1, 0]);
            return (int)Math.Round(LogiVoltage[i + 1, 1] + part * (LogiVoltage[i, 1] - LogiVoltage[i + 1, 1]));
        }

        // ---- Bluetooth class of device ----
        public static Kind KindFromBluetoothClass(uint cod)
        {
            uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
            if (major == 2) return Kind.Phone;
            if (major == 4) return Kind.Headphones;
            if (major != 5) return Kind.Other;
            if ((minor & 0x20) != 0) return Kind.Mouse;
            if ((minor & 0x10) != 0) return Kind.Keyboard;
            uint sub = minor & 0x0F;
            return sub == 1 || sub == 2 ? Kind.Gamepad : sub == 5 || sub == 7 ? Kind.Pen : Kind.Other;
        }
    }
}
